using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TExplorer;

/// <summary>One track a bot has found.</summary>
/// <param name="Details">The performer, or what the bot says about the track.</param>
/// <param name="Source">The music service, or empty when the bot does not name it.</param>
internal sealed record BotTrack(long QueryId, string ResultId, string Title, string Details, int DurationSeconds, string Source);

/// <param name="Offset">Where the next part begins, or empty after the last one.</param>
/// <param name="Wish">What the bot wants before it answers, for example to be started, and the parameter for the start.</param>
internal sealed record BotAnswer(IReadOnlyList<BotTrack> Tracks, string Offset, (string Text, string Start)? Wish);

/// <summary>Searching for music through inline bots, in the TDLib 1.8.71 schema. The found track is sent to the chat by Telegram itself.</summary>
internal static partial class MusicBots
{
    public const string Murglar = "murglar_bot";

    // The first ones go up in the list.
    private static readonly (string Name, Regex Sign)[] Sources =
    [
        ("Звук", ZvukSign()),
        ("Яндекс Музыка", YandexSign()),
        ("VK Музыка", VkSign()),
        ("Deezer", DeezerSign()),
        ("SoundCloud", SoundCloudSign()),
        ("Spotify", SpotifySign()),
        ("YouTube", YouTubeSign())
    ];

    public static JsonObject BuildFind(string bot) => new() { ["username"] = bot };

    public static JsonObject BuildSearch(long botUserId, long chatId, string query, string offset) => new()
    {
        ["bot_user_id"] = botUserId,
        ["chat_id"] = chatId,
        ["user_location"] = null,
        ["query"] = query,
        ["offset"] = offset
    };

    public static JsonObject BuildSend(long chatId, int forumTopicId, BotTrack track) => new()
    {
        ["chat_id"] = chatId,
        ["topic_id"] = TdlibTopicApi.BuildTopic(forumTopicId),
        ["query_id"] = track.QueryId,
        ["result_id"] = track.ResultId,
        ["hide_via_bot"] = false
    };

    public static long ReadBotId(JsonElement chat) =>
        chat.TryGetProperty("type", out var type) && Text(type, "@type") == "chatTypePrivate" && type.TryGetProperty("user_id", out var id) ? Number(id) : 0;

    public static bool IsInline(JsonElement user) =>
        TdlibChatApi.IsBot(user) && user.GetProperty("type").TryGetProperty("is_inline", out var inline) && inline.ValueKind == JsonValueKind.True;

    /// <summary>Keeps the order of the bot, except that tracks from the preferred service come first.</summary>
    public static BotAnswer Parse(JsonElement answer)
    {
        var query = answer.TryGetProperty("inline_query_id", out var id) ? Number(id) : 0;
        var tracks = new List<BotTrack>();
        if (answer.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var result in results.EnumerateArray())
            {
                if (ParseTrack(result, query) is { } track)
                    tracks.Add(track);
            }
        }

        (string, string)? wish = null;
        if (answer.TryGetProperty("button", out var button) && button.ValueKind == JsonValueKind.Object)
            wish = (Text(button, "text"), button.TryGetProperty("type", out var type) ? Text(type, "parameter") : "");
        return new BotAnswer(Order(tracks), Text(answer, "next_offset"), wish);
    }

    public static IReadOnlyList<BotTrack> Order(IEnumerable<BotTrack> tracks) => tracks.OrderBy(t => t.Source == Sources[0].Name ? 0 : 1).ToList();

    private static BotTrack? ParseTrack(JsonElement result, long query)
    {
        var id = Text(result, "id");
        switch (Text(result, "@type"))
        {
            case "inlineQueryResultAudio" when result.TryGetProperty("audio", out var audio):
                var (name, performer) = (Text(audio, "title"), Text(audio, "performer"));
                var duration = audio.TryGetProperty("duration", out var seconds) && seconds.TryGetInt32(out var s) ? s : 0;
                // The title and the performer say nothing about the service: a song may well be called "Звук".
                return new BotTrack(query, id, name.Length > 0 ? name : Path.GetFileNameWithoutExtension(Text(audio, "file_name")), performer, duration, SourceOf(id));
            case "inlineQueryResultArticle":
                return new BotTrack(query, id, Text(result, "title"), Text(result, "description"), 0, SourceOf($"{id} {Text(result, "url")} {Text(result, "description")}"));
            case "inlineQueryResultDocument":
                return new BotTrack(query, id, Text(result, "title"), Text(result, "description"), 0, SourceOf($"{id} {Text(result, "description")}"));
            default:
                return null; // Pictures, stickers and the like are not music.
        }
    }

    public static string SourceOf(string text) => Sources.FirstOrDefault(s => s.Sign.IsMatch(text)).Name ?? "";

    /// <summary>Bots often send a stub first and replace it with the track when it is ready.</summary>
    public static bool IsTrack(JsonElement message) =>
        message.TryGetProperty("content", out var content) && Text(content, "@type") is "messageAudio" or "messageDocument";

    public static string DescribeSearchError(string? message) =>
        message?.Contains("BOT_RESPONSE_TIMEOUT", StringComparison.OrdinalIgnoreCase) == true || message?.Contains("timeout", StringComparison.OrdinalIgnoreCase) == true
            ? "Бот не ответил вовремя. Попробуйте ещё раз."
            : "Бот не принял запрос. Попробуйте позже.";

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    // TDLib writes int64 as a string and int53 as a number.
    private static long Number(JsonElement e) =>
        e.ValueKind == JsonValueKind.String ? long.TryParse(e.GetString(), out var parsed) ? parsed : 0 : e.TryGetInt64(out var number) ? number : 0;

    [GeneratedRegex(@"(?<!\p{L})(zvuk|sberzvuk|звук(?!\p{L}))", RegexOptions.IgnoreCase)] private static partial Regex ZvukSign();
    [GeneratedRegex(@"(?<!\p{L})(yandex|яндекс)", RegexOptions.IgnoreCase)] private static partial Regex YandexSign();
    [GeneratedRegex(@"(?<!\p{L})(vk|вк|vkontakte|вконтакте)(?!\p{L})", RegexOptions.IgnoreCase)] private static partial Regex VkSign();
    [GeneratedRegex(@"(?<!\p{L})deezer", RegexOptions.IgnoreCase)] private static partial Regex DeezerSign();
    [GeneratedRegex(@"(?<!\p{L})soundcloud", RegexOptions.IgnoreCase)] private static partial Regex SoundCloudSign();
    [GeneratedRegex(@"(?<!\p{L})spotify", RegexOptions.IgnoreCase)] private static partial Regex SpotifySign();
    [GeneratedRegex(@"(?<!\p{L})(youtube|youtu\.be)", RegexOptions.IgnoreCase)] private static partial Regex YouTubeSign();
}
