using System.Collections.Concurrent;
using System.Text.Json;

namespace TExplorer;

// Posts of a chat, with their texts.
internal sealed partial class TelegramService
{
    private readonly ConcurrentDictionary<long, string> _userNames = new();

    /// <returns>Messages from the newest to the oldest and the cursor of the next page.</returns>
    public async Task<(IReadOnlyList<FeedMessage<TelegramMediaItem>> Messages, long Next, bool HasMore)> GetFeedAsync(
        long chatId, int forumTopicId, long fromMessageId, string query, CancellationToken cancellationToken, SavedTag? tag = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        var chatTitle = await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);
        var messages = new List<FeedMessage<TelegramMediaItem>>();
        var cursor = fromMessageId;

        // A page may hold nothing but service messages.
        for (var sweep = 0; sweep < 4 && messages.Count < 10; sweep++)
        {
            using var page = JsonDocument.Parse(await SendTdlibAsync(
                tag is null ? "searchChatMessages" : "searchSavedMessages",
                tag is null ? TdlibTopicApi.BuildSearchChatMessages(chatId, forumTopicId, cursor, query, BuildSearchFilter(MediaFilterKind.All)) : SavedTags.BuildSearch(tag, query, cursor),
                ct).ConfigureAwait(false));
            if (IsError(page.RootElement, out _))
                throw new InvalidOperationException(ReadInt(page.RootElement, "code") == 403 ? Tr("Нет доступа к сообщениям этого чата.") : Tr("Не удалось загрузить ленту."));

            var before = cursor;
            foreach (var message in page.RootElement.TryGetProperty("messages", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : default)
            {
                if (!message.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id) || id == before)
                    continue;
                cursor = cursor == 0 ? id : Math.Min(cursor, id);
                if (!message.TryGetProperty("content", out var content))
                    continue;
                NoteTags(chatId, id, message);
                var file = TryParseMediaItem(chatId, chatTitle, message, content, out var item) ? item : null;
                var text = file is { IsPlayable: false } ? [] : Feed.TextOf(content); // The bot's error is already in the item.
                var note = file is null && text.Count == 0 ? Feed.NoteOf(content) : string.Empty;
                if (file is null && text.Count == 0 && note.Length == 0)
                    continue;
                messages.Add(new FeedMessage<TelegramMediaItem>(id, ReadAlbum(message), DateTimeOffset.FromUnixTimeSeconds(ReadInt(message, "date")),
                    await AuthorAsync(message, ct).ConfigureAwait(false), await ForwardedFromAsync(message, ct).ConfigureAwait(false), text, note, file));
            }
            if (cursor == before)
                return (messages, cursor, false);
        }
        return (messages, cursor, true);
    }

    // TDLib writes 64-bit numbers as strings.
    private static long ReadAlbum(JsonElement message) =>
        message.TryGetProperty("media_album_id", out var album) && long.TryParse(album.ToString(), out var id) ? id : 0;

    private async Task<string> AuthorAsync(JsonElement message, CancellationToken ct)
    {
        if (message.TryGetProperty("is_channel_post", out var post) && post.ValueKind == JsonValueKind.True)
            return ReadString(message, "author_signature") ?? string.Empty;
        if (message.TryGetProperty("is_outgoing", out var own) && own.ValueKind == JsonValueKind.True)
            return Tr("Вы");
        return message.TryGetProperty("sender_id", out var sender) ? await NameAsync(sender, ct).ConfigureAwait(false) : string.Empty;
    }

    private async Task<string> ForwardedFromAsync(JsonElement message, CancellationToken ct) =>
        message.TryGetProperty("forward_info", out var info) && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("origin", out var origin)
            ? await NameAsync(origin, ct).ConfigureAwait(false)
            : string.Empty;

    /// <param name="who">A MessageSender or a MessageOrigin.</param>
    private async Task<string> NameAsync(JsonElement who, CancellationToken ct)
    {
        if (who.ValueKind != JsonValueKind.Object)
            return string.Empty;
        foreach (var field in new[] { "user_id", "sender_user_id" })
        {
            if (who.TryGetProperty(field, out var user) && user.TryGetInt64(out var userId))
                return await UserNameAsync(userId, ct).ConfigureAwait(false);
        }
        foreach (var field in new[] { "chat_id", "sender_chat_id" })
        {
            if (who.TryGetProperty(field, out var chat) && chat.TryGetInt64(out var chatId))
                return await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);
        }
        return ReadString(who, "sender_name") ?? string.Empty;
    }

    private async Task<string> UserNameAsync(long userId, CancellationToken ct)
    {
        if (_userNames.TryGetValue(userId, out var known))
            return known;
        using var user = JsonDocument.Parse(await SendTdlibAsync("getUser", TdlibChatApi.BuildGetUser(userId), ct).ConfigureAwait(false));
        if (IsError(user.RootElement, out _))
            return string.Empty;
        var name = $"{ReadString(user.RootElement, "first_name")} {ReadString(user.RootElement, "last_name")}".Trim();
        return _userNames[userId] = name;
    }
}
