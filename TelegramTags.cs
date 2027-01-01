using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

// Tags of Saved Messages.
internal sealed partial class TelegramService
{
    private readonly ConcurrentDictionary<long, IReadOnlyList<SavedTag>> _tagsOf = new(); // By message of Saved Messages, for those that were loaded.
    private readonly ConcurrentDictionary<string, Task<(string Emoji, int FileId)>> _tagPictures = new();

    /// <summary>The tags of this message in Saved Messages have changed, here or on another device.</summary>
    public event Action<long>? TagsChanged;
    public event Action<IReadOnlyList<SavedTagUse>>? UsedTagsChanged;

    /// <summary>Tags belong to Telegram Premium.</summary>
    public bool IsPremium { get; private set; }

    public IReadOnlyList<SavedTag> TagsOf(long messageId) => _tagsOf.GetValueOrDefault(messageId) ?? [];

    private void NoteTags(long chatId, long messageId, JsonElement owner)
    {
        if (chatId != SavedMessagesChatId)
            return;
        var tags = SavedTags.ReadOf(owner);
        var before = TagsOf(messageId);
        _tagsOf[messageId] = tags;
        if (!tags.SequenceEqual(before))
            TagsChanged?.Invoke(messageId);
    }

    private bool HandleTagUpdate(string? type, JsonElement root)
    {
        switch (type)
        {
            case "updateOption" when root.GetProperty("name").GetString() == "is_premium":
                IsPremium = root.TryGetProperty("value", out var option) && option.TryGetProperty("value", out var isOn) && isOn.ValueKind == JsonValueKind.True;
                return true;
            case "updateMessageInteractionInfo":
                NoteTags(root.GetProperty("chat_id").GetInt64(), root.GetProperty("message_id").GetInt64(), root);
                NoteReactions(root.GetProperty("chat_id").GetInt64(), root.GetProperty("message_id").GetInt64(), root, isNews: true);
                return true;
            case "updateSavedMessagesTags" when root.GetProperty("saved_messages_topic_id").GetInt64() == 0 && root.TryGetProperty("tags", out var tags):
                UsedTagsChanged?.Invoke(SavedTags.ReadUsed(tags));
                return true;
            default:
                return false;
        }
    }

    /// <summary>Tells the tags the user has through <see cref="UsedTagsChanged"/>.</summary>
    public async Task LoadUsedTagsAsync(CancellationToken cancellationToken)
    {
        using var answer = await AskForTagsAsync("getSavedMessagesTags", new JsonObject { ["saved_messages_topic_id"] = 0 }, cancellationToken).ConfigureAwait(false);
        UsedTagsChanged?.Invoke(SavedTags.ReadUsed(answer.RootElement));
    }

    /// <summary>Tags this message can get. Empty without Premium.</summary>
    public async Task<IReadOnlyList<SavedTag>> GetAvailableTagsAsync(long messageId, CancellationToken cancellationToken)
    {
        if (SavedMessagesChatId is not long chatId)
            return [];
        using var answer = await AskForTagsAsync("getMessageAvailableReactions", new JsonObject { ["chat_id"] = chatId, ["message_id"] = messageId, ["row_size"] = 8 }, cancellationToken).ConfigureAwait(false);
        return SavedTags.ReadAvailable(answer.RootElement);
    }

    /// <summary>Works in Saved Messages only: in any other chat this would be a reaction that others see.</summary>
    public async Task SetTagAsync(long messageId, SavedTag tag, bool isOn, CancellationToken cancellationToken)
    {
        if (SavedMessagesChatId is not long chatId)
            return;
        var (method, request) = SavedTags.BuildSet(chatId, messageId, tag, isOn);
        using (await AskForTagsAsync(method, request, cancellationToken).ConfigureAwait(false))
        {
        }
        // The update says the same, but it may come later or not at all for a message TDLib has let go.
        var tags = TagsOf(messageId);
        if (tags.Contains(tag) == isOn)
            return;
        _tagsOf[messageId] = isOn ? [.. tags, tag] : tags.Where(t => t != tag).ToList();
        TagsChanged?.Invoke(messageId);
    }

    /// <summary>A usual emoji that stands for the custom one, and the file of its picture, or 0.</summary>
    public Task<(string Emoji, int FileId)> GetTagPictureAsync(string customId)
    {
        return _tagPictures.GetOrAdd(customId, LoadAsync);

        async Task<(string, int)> LoadAsync(string id)
        {
            try
            {
                using var answer = await AskForTagsAsync("getCustomEmojiStickers", new JsonObject { ["custom_emoji_ids"] = new JsonArray(id) }, CancellationToken.None).ConfigureAwait(false);
                foreach (var sticker in ListOf(answer.RootElement, "stickers"))
                {
                    // A picture that has to be painted in the color of the text would be a white spot.
                    var isPlain = sticker.TryGetProperty("full_type", out var full) && full.TryGetProperty("needs_repainting", out var repaint) && repaint.ValueKind == JsonValueKind.True;
                    return (ReadString(sticker, "emoji") ?? "", isPlain ? 0 : ReadThumbnailFileId(sticker));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException or JsonException)
            {
                _tagPictures.TryRemove(id, out _); // Asked again the next time.
            }
            return ("", 0);
        }
    }

    /// <summary>The usual emoji of a custom one, when it is known already.</summary>
    public string KnownEmoji(string customId) => _tagPictures.TryGetValue(customId, out var picture) && picture.IsCompletedSuccessfully ? picture.Result.Emoji : "";

    private async Task<JsonDocument> AskForTagsAsync(string method, JsonObject request, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var answer = JsonDocument.Parse(await SendTdlibAsync(method, request, linked.Token).ConfigureAwait(false));
        if (!IsError(answer.RootElement, out _))
            return answer;
        answer.Dispose();
        throw new InvalidOperationException(Tr("Telegram не принял запрос о метках."));
    }

    /// <summary>A search by tag takes no kind of file, so the kinds are told apart here.</summary>
    public static bool Suits(string kind, MediaFilterKind filter) => filter switch
    {
        MediaFilterKind.Audio => kind == "Аудио",
        MediaFilterKind.PhotosAndVideos => kind is "Изображение" or "Видео",
        MediaFilterKind.Documents => kind is not ("Аудио" or "Изображение" or "Видео" or "Голосовое" or "Видеокружок" or "Анимация"),
        _ => true
    };
}
