using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>Links to messages. Telegram gives them only for channels and large groups.</summary>
internal static class MessageLinks
{
    public static JsonObject BuildGet(long chatId, long messageId) => new() { ["chat_id"] = chatId, ["message_id"] = messageId, ["in_message_thread"] = false };

    /// <summary>Whether an id outside the user's own list belongs to a channel or a large group.</summary>
    public static bool IsSupergroupId(long chatId) => chatId is < -1_000_000_000_000 and > -1_997_852_516_353;

    /// <summary>Turns https://t.me/c/123/45 or https://t.me/name/45 into a link that opens the Telegram app without a browser.</summary>
    /// <returns>Null for a link of an unknown kind.</returns>
    public static Uri? ForApp(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host is not ("t.me" or "telegram.me"))
            return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var isPrivate = parts is ["c", _, ..];
        if (isPrivate)
            parts = parts[1..];
        if (parts.Length is not (2 or 3) || parts[1..].Any(p => !p.All(char.IsAsciiDigit)) ||
            !parts[0].All(c => isPrivate ? char.IsAsciiDigit(c) : char.IsAsciiLetterOrDigit(c) || c == '_'))
            return null;
        // Between the chat and the message there may be a topic.
        var thread = parts.Length == 3 ? $"&thread={parts[1]}" : "";
        return new Uri(isPrivate ? $"tg://privatepost?channel={parts[0]}&post={parts[^1]}{thread}" : $"tg://resolve?domain={parts[0]}&post={parts[^1]}{thread}");
    }
}
