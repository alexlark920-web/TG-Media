using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>A place in the chronological newsfeed.</summary>
internal sealed record NewsPosition(long Date, long ChatId, long MessageId) : IComparable<NewsPosition>
{
    public int CompareTo(NewsPosition? other) => other is null ? 1 : (Date, ChatId, MessageId).CompareTo((other.Date, other.ChatId, other.MessageId));
}

internal enum NewsFilter
{
    All,
    Music,
    Files,
    Pictures
}

internal enum NewsJoin
{
    Done,
    Requested,
    Refused
}

/// <summary>Requests and rules of the newsfeed of Telegram, TDLib 1.8.73: https://core.telegram.org/tdlib.</summary>
internal static class Newsfeed
{
    /// <summary>Whether the page may be shown: Telegram has opened the newsfeed, and the account has Premium if it is needed.</summary>
    public static bool IsOpen(bool isAvailable, bool needsPremium, bool isPremium) => isAvailable && (!needsPremium || isPremium);

    /// <param name="from">The oldest known post, null for the newest ones.</param>
    public static JsonObject BuildGet(NewsPosition? from, int limit) => new()
    {
        ["from_position"] = from is null ? null : BuildPosition(from),
        ["from_read_position"] = false,
        ["offset"] = 0,
        ["limit"] = limit
    };

    public static JsonObject BuildRead(NewsPosition position) => new() { ["position"] = BuildPosition(position) };

    private static JsonObject BuildPosition(NewsPosition position) => new()
    {
        ["@type"] = "newsfeedPosition",
        ["date"] = position.Date,
        ["chat_id"] = position.ChatId,
        ["message_id"] = position.MessageId
    };

    /// <param name="refresh">Only when the user has asked for it. Otherwise every request gives the next portion.</param>
    public static JsonObject BuildRecommended(int limit, bool refresh) => new() { ["limit"] = limit, ["refresh"] = refresh };

    public static JsonObject BuildSearch(string query, int limit) => new() { ["query"] = query, ["limit"] = limit };

    public static JsonObject BuildSetCategories(IEnumerable<int> ids) => new() { ["category_ids"] = new JsonArray(ids.Select(id => (JsonNode)id).ToArray()) };

    public static JsonObject BuildInterest(long chatId, long messageId, bool isInteresting) => new() { ["chat_id"] = chatId, ["message_id"] = messageId, ["is_interesting"] = isInteresting };

    public static JsonObject BuildHide(long chatId, bool isHidden) => new() { ["chat_id"] = chatId, ["is_hidden"] = isHidden };

    public static JsonObject BuildGetHidden(string offset) => new() { ["query"] = "", ["offset"] = offset, ["limit"] = 100 };

    public static JsonObject BuildJoin(long chatId) => new() { ["chat_id"] = chatId, ["is_hidden_from_chat_lists"] = true };

    public static JsonObject BuildSelectTab(bool isRecommended) => new() { ["is_selected"] = isRecommended };

    public static JsonObject BuildGetAds(bool isRecommended) => new() { ["for_recommendations"] = isRecommended };

    /// <summary>Counts as a view of the post; the channel stays unread.</summary>
    public static JsonObject BuildView(long chatId, IEnumerable<long> messageIds) => new()
    {
        ["chat_id"] = chatId,
        ["message_ids"] = new JsonArray(messageIds.Select(id => (JsonNode)id).ToArray()),
        ["source"] = new JsonObject { ["@type"] = "messageSourceNewsfeed" },
        ["force_read"] = false
    };

    public static NewsPosition? ReadPosition(JsonElement position) => position.ValueKind == JsonValueKind.Object
        ? new(position.GetProperty("date").GetInt64(), position.GetProperty("chat_id").GetInt64(), position.GetProperty("message_id").GetInt64())
        : null;

    /// <summary>Messages of a page of recommendations. Albums are turned to begin with the newest message, as in every other list.</summary>
    public static (List<JsonElement> Messages, bool HasCategories) ReadRecommended(JsonElement answer)
    {
        var messages = new List<JsonElement>();
        var hasCategories = false;
        foreach (var item in answer.GetProperty("items").EnumerateArray())
        {
            switch (item.GetProperty("@type").GetString())
            {
                case "newsfeedItemMessage":
                    messages.Add(item.GetProperty("message"));
                    break;
                case "newsfeedItemMessageAlbum":
                    messages.AddRange(item.GetProperty("messages").EnumerateArray().OrderByDescending(m => m.GetProperty("id").GetInt64()));
                    break;
                case "newsfeedItemInterestCategories":
                    hasCategories = true;
                    break;
            }
        }
        return (messages, hasCategories);
    }

    public static NewsJoin ReadJoin(JsonElement answer) => answer.GetProperty("@type").GetString() switch
    {
        "chatJoinResultSuccess" => NewsJoin.Done,
        "chatJoinResultRequestSent" => NewsJoin.Requested,
        _ => NewsJoin.Refused
    };

    /// <param name="kind">Of a file, null for a post without one.</param>
    public static bool Suits(string? kind, NewsFilter filter) => filter switch
    {
        NewsFilter.Music => kind == "Аудио",
        NewsFilter.Pictures => kind is "Изображение" or "Видео",
        NewsFilter.Files => kind is not (null or "Аудио" or "Изображение" or "Видео" or "Голосовое" or "Видеокружок" or "Анимация"),
        _ => true
    };

    /// <summary>The first post that had been read before, when newer ones stand above it; otherwise -1.</summary>
    /// <param name="posts">From the newest to the oldest.</param>
    public static int ReadFrom(IReadOnlyList<NewsPosition> posts, NewsPosition? read)
    {
        for (var i = 0; read is not null && i < posts.Count; i++)
        {
            if (posts[i].CompareTo(read) <= 0)
                return i > 0 ? i : -1;
        }
        return -1;
    }

    /// <summary>A card of the feed is at least so high, whatever it looks like in the end.</summary>
    public static double LowestHeight(int letters, int pictures, int files) =>
        62 + Math.Ceiling(letters / 120.0) * 21 + (pictures > 0 ? 80 : 0) + files * 56;

    /// <summary>
    /// Before which posts the advertisements stand, one place for each that has one. The rules of Telegram: not before <paramref name="first"/> posts,
    /// then at least <paramref name="between"/> posts and two screens apart; if the feed ends without any, one stands after the last post.
    /// </summary>
    /// <param name="heights">The lowest heights of the posts. New posts come to the end, so the places never change.</param>
    public static List<int> AdPlaces(IReadOnlyList<double> heights, int ads, int first, int between, double screen, bool isEnd)
    {
        var places = new List<int>();
        var (next, room) = (Math.Max(0, first), double.PositiveInfinity);
        for (var i = 0; i < heights.Count && places.Count < ads; i++)
        {
            if (i >= next && room >= 2 * screen)
            {
                places.Add(i);
                (next, room) = (i + Math.Max(1, between), 0);
            }
            room += heights[i];
        }
        if (places.Count == 0 && ads > 0 && isEnd && heights.Count > 0)
            places.Add(heights.Count);
        return places;
    }
}
