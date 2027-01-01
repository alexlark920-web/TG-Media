using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

internal sealed record TelegramForumTopic(long ChatId, int ForumTopicId, string Name, int IconColor);

/// <summary>
/// Forum topic requests and responses in the TDLib 1.8.71 schema, where topics are addressed by
/// <c>forum_topic_id</c> / <c>MessageTopic</c>. TDLib silently ignores unknown JSON fields, so a stale
/// name here does not fail: it returns no topics, or searches the whole chat instead of one topic.
/// </summary>
internal static class TdlibTopicApi
{
    public static JsonObject BuildGetForumTopics(long chatId) => new()
    {
        ["chat_id"] = chatId,
        ["query"] = string.Empty,
        ["offset_date"] = 0,
        ["offset_message_id"] = 0,
        ["offset_forum_topic_id"] = 0,
        ["limit"] = 100
    };

    /// <summary>A <c>MessageTopic</c>, or null for 0: the chat as a whole.</summary>
    public static JsonObject? BuildTopic(int forumTopicId) => forumTopicId == 0
        ? null
        : new JsonObject
        {
            ["@type"] = "messageTopicForum",
            ["forum_topic_id"] = forumTopicId
        };

    /// <param name="forumTopicId">Topic to search in, or 0 for the whole chat.</param>
    public static JsonObject BuildSearchChatMessages(
        long chatId,
        int forumTopicId,
        long fromMessageId,
        string? query,
        JsonObject filter) => new()
    {
        ["chat_id"] = chatId,
        ["topic_id"] = BuildTopic(forumTopicId),
        ["query"] = query ?? string.Empty,
        ["sender_id"] = null,
        ["from_message_id"] = fromMessageId,
        ["offset"] = 0,
        ["limit"] = 100,
        ["filter"] = filter
    };

    /// <summary>A search in all chats: no list means the archive too.</summary>
    public static JsonObject BuildSearchMessages(string? query, string? offset, JsonObject filter) => new()
    {
        ["chat_list"] = null,
        ["query"] = query ?? string.Empty,
        ["offset"] = offset ?? string.Empty,
        ["limit"] = 100,
        ["filter"] = filter,
        ["min_date"] = 0,
        ["max_date"] = 0
    };

    /// <summary>
    /// Telegram sometimes answers the first request for a word with an empty list and finds messages by the same word a moment later.
    /// An empty first page is therefore asked for once more before it is believed.
    /// </summary>
    public static async Task<string> FirstPageTwiceIfEmptyAsync(string? offset, Func<Task<string>> ask, TimeSpan pause, CancellationToken ct)
    {
        var answer = await ask().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(offset) || !IsEmptyPage(answer))
            return answer;
        await Task.Delay(pause, ct).ConfigureAwait(false);
        return await ask().ConfigureAwait(false);
    }

    private static bool IsEmptyPage(string answer)
    {
        using var page = JsonDocument.Parse(answer);
        return page.RootElement.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array && messages.GetArrayLength() == 0 &&
            !(page.RootElement.TryGetProperty("next_offset", out var next) && next.ValueKind == JsonValueKind.String && next.GetString()!.Length > 0);
    }

    public static IReadOnlyList<TelegramForumTopic> ParseForumTopics(long chatId, JsonElement root)
    {
        if (!root.TryGetProperty("topics", out var topicsEl) || topicsEl.ValueKind != JsonValueKind.Array)
            return [];

        var topics = new List<TelegramForumTopic>();
        foreach (var topicEl in topicsEl.EnumerateArray())
        {
            if (!topicEl.TryGetProperty("info", out var infoEl))
                continue;
            if (!infoEl.TryGetProperty("forum_topic_id", out var topicIdEl) || !topicIdEl.TryGetInt32(out var topicId))
                continue;
            var name = infoEl.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString() ?? Tr($"Топик #{topicId}")
                : Tr($"Топик #{topicId}");
            var color = infoEl.TryGetProperty("icon", out var iconEl) && iconEl.TryGetProperty("color", out var colorEl) && colorEl.TryGetInt32(out var c)
                ? c
                : 0;
            topics.Add(new TelegramForumTopic(chatId, topicId, name, color));
        }

        return topics;
    }

    /// <summary>Returns the forum topic of a message, or 0 when it does not belong to one.</summary>
    public static int ReadForumTopicId(JsonElement message) =>
        message.TryGetProperty("topic_id", out var topicEl) &&
        topicEl.ValueKind == JsonValueKind.Object &&
        topicEl.TryGetProperty("forum_topic_id", out var idEl) &&
        idEl.TryGetInt32(out var id)
            ? id
            : 0;
}
