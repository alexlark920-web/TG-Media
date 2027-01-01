using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>A mark on a message in Saved Messages: an emoji, or a custom one by its id.</summary>
internal sealed record SavedTag(string Emoji, string CustomId = "");

/// <param name="Label">The name the user gave it, often empty.</param>
/// <param name="Count">Messages with it, those without files too.</param>
internal sealed record SavedTagUse(SavedTag Tag, string Label, int Count);

/// <summary>Requests and answers about tags of Saved Messages in the TDLib 1.8.71 schema. TDLib calls them reactions; in other chats the same requests set reactions, which others see.</summary>
internal static class SavedTags
{
    public static JsonObject BuildType(SavedTag tag) => tag.CustomId.Length > 0
        ? new() { ["@type"] = "reactionTypeCustomEmoji", ["custom_emoji_id"] = tag.CustomId }
        : new() { ["@type"] = "reactionTypeEmoji", ["emoji"] = tag.Emoji };

    public static (string Method, JsonObject Request) BuildSet(long chatId, long messageId, SavedTag tag, bool isOn)
    {
        var request = new JsonObject { ["chat_id"] = chatId, ["message_id"] = messageId, ["reaction_type"] = BuildType(tag) };
        if (!isOn)
            return ("removeMessageReaction", request);
        request["is_big"] = false;
        request["update_recent_reactions"] = false;
        return ("addMessageReaction", request);
    }

    public static JsonObject BuildSearch(SavedTag tag, string? query, long fromMessageId) => new()
    {
        ["saved_messages_topic_id"] = 0,
        ["tag"] = BuildType(tag),
        ["query"] = query ?? string.Empty,
        ["from_message_id"] = fromMessageId,
        ["offset"] = 0,
        ["limit"] = 100
    };

    /// <summary>Null for a paid reaction or one of a later version.</summary>
    public static SavedTag? ReadType(JsonElement owner, string field = "type")
    {
        if (!owner.TryGetProperty(field, out var type) || type.ValueKind != JsonValueKind.Object)
            return null;
        if (type.TryGetProperty("emoji", out var emoji) && emoji.GetString() is { Length: > 0 } text)
            return new(text);
        // TDLib writes 64-bit numbers as strings.
        return type.TryGetProperty("custom_emoji_id", out var id) && id.ToString() is { Length: > 0 } custom and not "0" ? new("", custom) : null;
    }

    /// <summary>Tags of a message.</summary>
    /// <param name="owner">A message, or an update about one: both have <c>interaction_info</c>.</param>
    public static IReadOnlyList<SavedTag> ReadOf(JsonElement owner) =>
        owner.TryGetProperty("interaction_info", out var info) && info.ValueKind == JsonValueKind.Object &&
        info.TryGetProperty("reactions", out var reactions) && reactions.ValueKind == JsonValueKind.Object &&
        reactions.TryGetProperty("are_tags", out var areTags) && areTags.ValueKind == JsonValueKind.True
            ? List(reactions, "reactions").Select(r => ReadType(r)).OfType<SavedTag>().Distinct().ToList()
            : [];

    /// <summary>What can be put on the message, the most fitting first. Empty when these would be reactions, or when only Premium may use them.</summary>
    public static IReadOnlyList<SavedTag> ReadAvailable(JsonElement answer) =>
        answer.TryGetProperty("are_tags", out var areTags) && areTags.ValueKind == JsonValueKind.True
            ? new[] { "top_reactions", "recent_reactions", "popular_reactions" }.SelectMany(name => List(answer, name))
                .Where(r => !r.TryGetProperty("needs_premium", out var premium) || premium.ValueKind != JsonValueKind.True)
                .Select(r => ReadType(r)).OfType<SavedTag>().Distinct().ToList()
            : [];

    /// <param name="owner">An object with a list of <c>savedMessagesTag</c>.</param>
    public static IReadOnlyList<SavedTagUse> ReadUsed(JsonElement owner) => List(owner, "tags")
        .Select(t => (Tag: ReadType(t, "tag"), Label: t.TryGetProperty("label", out var label) ? label.GetString() ?? "" : "", Count: t.TryGetProperty("count", out var count) ? count.GetInt32() : 0))
        .Where(t => t is { Tag: not null, Count: > 0 })
        .Select(t => new SavedTagUse(t.Tag!, t.Label, t.Count)).ToList();

    /// <summary>The few above the menu of a file: those it has, then those the user puts most, then what Telegram offers.</summary>
    public static IReadOnlyList<SavedTag> Row(IReadOnlyList<SavedTag> has, IReadOnlyList<SavedTagUse> used, IReadOnlyList<SavedTag> available, int count) =>
        has.Concat(used.OrderByDescending(u => u.Count).Select(u => u.Tag)).Concat(available).Distinct().Take(count).ToList();

    private static IEnumerable<JsonElement> List(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
}
