using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>What the lists need to know about a chat, read from TDLib 1.8.71 objects.</summary>
internal static class TdlibChatApi
{
    /// <summary>The small chat photo: its file and a tiny preview that comes with the chat itself.</summary>
    /// <returns>File 0 when the chat has no photo.</returns>
    public static (int FileId, string? MiniPhoto) ReadPhoto(JsonElement chat)
    {
        if (!chat.TryGetProperty("photo", out var photo) || photo.ValueKind != JsonValueKind.Object)
            return (0, null);
        var fileId = photo.TryGetProperty("small", out var small) && small.ValueKind == JsonValueKind.Object &&
                     small.TryGetProperty("id", out var id) && id.TryGetInt32(out var parsed) ? parsed : 0;
        var mini = photo.TryGetProperty("minithumbnail", out var preview) && preview.ValueKind == JsonValueKind.Object &&
                   preview.TryGetProperty("data", out var data) ? data.GetString() : null;
        return (fileId, mini);
    }

    public static JsonObject BuildGetUser(long userId) => new() { ["user_id"] = userId };

    public static bool IsBot(JsonElement user) =>
        user.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Object &&
        type.TryGetProperty("@type", out var kind) && kind.GetString() == "userTypeBot";

    /// <summary>
    /// Whether it makes sense to offer the chat as a recipient. In channels only the owner and some administrators post.
    /// Finer limits of groups are left to Telegram, which answers with an error.
    /// </summary>
    public static bool CanPost(JsonElement supergroup)
    {
        var isChannel = supergroup.TryGetProperty("is_channel", out var channel) && channel.ValueKind == JsonValueKind.True;
        if (!supergroup.TryGetProperty("status", out var status) || !status.TryGetProperty("@type", out var type))
            return !isChannel;
        return type.GetString() switch
        {
            "chatMemberStatusCreator" => true,
            "chatMemberStatusAdministrator" => !isChannel ||
                status.TryGetProperty("rights", out var rights) &&
                rights.TryGetProperty("can_post_messages", out var post) && post.ValueKind == JsonValueKind.True,
            "chatMemberStatusLeft" or "chatMemberStatusBanned" => false,
            _ => !isChannel
        };
    }
}

/// <summary>The circle with letters shown for a chat without a photo.</summary>
internal static class AvatarText
{
    // White letters are readable on all of them.
    public static IReadOnlyList<uint> Colors { get; } = [0xC03D33, 0xB35A12, 0x7A52C7, 0x2F7D32, 0x14788F, 0x2A6FB5, 0xB8407A];

    public static uint ColorOf(long chatId) => Colors[(int)((ulong)Math.Abs(chatId % 1_000_003) % (ulong)Colors.Count)];

    /// <summary>First letters of the first and the last word: at most two. Emoji and signs are skipped if there are letters.</summary>
    public static string InitialsOf(string title)
    {
        var words = title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word =>
            {
                var letters = StringInfo.GetTextElementEnumerator(word);
                while (letters.MoveNext())
                {
                    if (char.IsLetterOrDigit(letters.GetTextElement(), 0))
                        return letters.GetTextElement();
                }
                return null;
            })
            .OfType<string>()
            .ToList();
        if (words.Count == 0)
            return title.Trim() is { Length: > 0 } signs ? StringInfo.GetNextTextElement(signs) : "?";
        var initials = words.Count == 1 ? words[0] : words[0] + words[^1];
        return initials.ToUpper(CultureInfo.CurrentCulture);
    }
}

internal static class ChatSearch
{
    /// <summary>Titles that contain the text; those with a word starting with it come first, otherwise the order is kept.</summary>
    public static List<T> Find<T>(IEnumerable<T> chats, Func<T, string> title, string text)
    {
        text = text.Trim();
        bool StartsWord(string name)
        {
            for (var at = 0; (at = name.IndexOf(text, at, StringComparison.CurrentCultureIgnoreCase)) >= 0; at++)
            {
                if (at == 0 || !char.IsLetterOrDigit(name[at - 1]))
                    return true;
                if (at + 1 >= name.Length)
                    break;
            }
            return false;
        }
        return chats.Where(c => title(c).Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(c => text.Length == 0 || StartsWord(title(c)) ? 0 : 1)
            .ToList();
    }
}
