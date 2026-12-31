using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TExplorer;

/// <summary>One track a bot has found.</summary>
/// <param name="Details">The performer, or what the bot says about the track.</param>
/// <param name="Source">The music service, or empty when the bot does not name it.</param>
/// <param name="Format">For example "MP3 320", or empty.</param>
internal sealed record BotTrack(long QueryId, string ResultId, string Title, string Details, int DurationSeconds, string Source, string Format = "")
{
    /// <summary>What a bot can or cannot load depends on both: YouTube Music gives AAC 128 to everyone and AAC 256 only to subscribers.</summary>
    public string Kind => $"{Source} {Format}".Trim();
}

/// <summary>How a service has done lately. Old results fade: a service that is down today may work tomorrow.</summary>
internal sealed record BotRecord(double Loaded, double Failed, DateTimeOffset At)
{
    public BotRecord Fade(DateTimeOffset now)
    {
        var part = Math.Pow(0.5, Math.Max(0, (now - At).TotalDays));
        return new(Loaded * part, Failed * part, now);
    }
}

/// <param name="Problem">Why there is no track, in words for the user, or empty.</param>
/// <param name="MessageId">The message that has been sent for it.</param>
internal sealed record BotDelivery(string Problem, long MessageId);

/// <param name="Offset">Where the next part begins, or empty after the last one.</param>
/// <param name="Wish">What the bot wants before it answers, for example to be started, and the parameter for the start.</param>
internal sealed record BotAnswer(IReadOnlyList<BotTrack> Tracks, string Offset, (string Text, string Start)? Wish);

/// <summary>Searching for music through inline bots, in the TDLib 1.8.71 schema. The found track is sent to the chat by Telegram itself.</summary>
internal static partial class MusicBots
{
    public const string Murglar = "murglar_bot";

    /// <summary>The chance of getting the track before anything is known: Zvuk is preferred, paid qualities usually do not load.</summary>
    private static double Expected(BotTrack track) => track.Source switch
    {
        "Звук" => 0.85,
        "VK Музыка" => 0.8,
        "YouTube Music" => track.Format.Contains("256") ? 0.1 : 0.75,
        "Яндекс Музыка" => track.Format.Contains("320") || track.Format.Contains("FLAC") ? 0.1 : 0.5,
        _ => 0.5
    };

    private static readonly (string Name, Regex Sign)[] Sources =
    [
        ("Звук", ZvukSign()),
        ("Яндекс Музыка", YandexSign()),
        ("VK Музыка", VkSign()),
        ("Deezer", DeezerSign()),
        ("SoundCloud", SoundCloudSign()),
        ("Spotify", SpotifySign()),
        ("YouTube Music", YouTubeMusicSign()),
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
        return new BotAnswer(tracks, Text(answer, "next_offset"), wish);
    }

    /// <summary>From 0 to 1: how likely the bot is to deliver this track.</summary>
    public static double Chance(BotTrack track, IReadOnlyDictionary<string, BotRecord> records, DateTimeOffset now)
    {
        const double weight = 2; // The expectation counts as two attempts.
        var record = records.TryGetValue(track.Kind, out var known) ? known.Fade(now) : new BotRecord(0, 0, now);
        return (Expected(track) * weight + record.Loaded) / (weight + record.Loaded + record.Failed);
    }

    public static bool IsDoubtful(double chance) => chance < 0.4;

    public static BotRecord Note(BotRecord? record, bool isLoaded, DateTimeOffset now)
    {
        var faded = record?.Fade(now) ?? new BotRecord(0, 0, now);
        return isLoaded ? faded with { Loaded = faded.Loaded + 1 } : faded with { Failed = faded.Failed + 1 };
    }

    /// <summary>
    /// First the tracks that are what was asked for, among them those that are likely to load. A live version, a cover or a karaoke
    /// from a good service must not get above the song itself.
    /// </summary>
    public static IReadOnlyList<BotTrack> Order(IReadOnlyList<BotTrack> tracks, string query, IReadOnlyDictionary<string, BotRecord> records, DateTimeOffset now)
    {
        var asked = Words(query).ToHashSet();
        bool IsExact(BotTrack track)
        {
            var bracket = track.Title.IndexOf('(', 1);
            var name = bracket > 0 ? track.Title[..bracket] : track.Title;
            return asked.Count > 0 && Words(name + " " + track.Details).All(asked.Contains) && asked.IsSubsetOf(Words(track.Title + " " + track.Details)) &&
                   !Words(track.Title).Any(w => OtherVersions.Contains(w) && !asked.Contains(w));
        }

        // The usual length: the same recording comes from several services, a concert only from one.
        const int near = 5;
        var exact = tracks.Where(IsExact).ToList();
        var usual = exact.Where(t => t.DurationSeconds > 0)
            .Select(t => (t.DurationSeconds, Count: exact.Count(o => Math.Abs(o.DurationSeconds - t.DurationSeconds) <= near)))
            .OrderByDescending(d => d.Count).FirstOrDefault();
        int Group(BotTrack track) => !exact.Contains(track) ? 2 : usual.Count > 1 && Math.Abs(track.DurationSeconds - usual.DurationSeconds) > near ? 1 : 0;

        return tracks.OrderBy(Group).ThenByDescending(t => Math.Round(Chance(t, records, now), 2)).ToList();
    }

    private static readonly HashSet<string> OtherVersions =
        ["live", "cover", "remix", "karaoke", "instrumental", "reprise", "mix", "минус", "минусовка", "караоке", "кавер", "ремикс", "концерт", "живой", "живая", "инструментал"];

    private static IEnumerable<string> Words(string text) => WordPattern().Matches(text.ToLowerInvariant().Replace('ё', 'е')).Select(m => m.Value);

    private static BotTrack? ParseTrack(JsonElement result, long query)
    {
        var id = Text(result, "id");
        switch (Text(result, "@type"))
        {
            case "inlineQueryResultAudio" when result.TryGetProperty("audio", out var audio):
                var (name, performer) = (Text(audio, "title"), Text(audio, "performer"));
                var duration = audio.TryGetProperty("duration", out var seconds) && seconds.TryGetInt32(out var s) ? s : 0;
                if (name.Length == 0 && Text(audio, "file_name") == Placeholder)
                    return null; // The bot has lost the names of this one.
                if (LinePattern().Match(performer) is { Success: true } line) // "5:55 - Zvuk - MP3 320"
                    return new BotTrack(query, id, name, "", duration, SourceOf(line.Groups[1].Value) is { Length: > 0 } known ? known : line.Groups[1].Value, line.Groups[2].Value.Replace(" kbps", ""));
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

    // The bot first sends a short silent file under this name and replaces it when the track is ready. If that fails, the file stays
    // and the reason is written under it.
    private const string Placeholder = "placeholder.mp3";

    /// <summary>What the message holds instead of a track.</summary>
    /// <returns>Null for a track or anything else that does not come from a bot; empty while the bot is still loading.</returns>
    public static string? StubProblem(JsonElement content)
    {
        if (Text(content, "@type") != "messageAudio" || !content.TryGetProperty("audio", out var audio) || Text(audio, "file_name") != Placeholder)
            return null;
        return content.TryGetProperty("caption", out var caption) && Text(caption, "text") is { Length: > 0 } reason ? DescribeProblem(reason) : "";
    }

    public static bool IsTrack(JsonElement message) =>
        message.TryGetProperty("content", out var content) && Text(content, "@type") is "messageAudio" or "messageDocument" && StubProblem(content) is null;

    /// <summary>The text of the bot, without its long technical part.</summary>
    public static string DescribeProblem(string text)
    {
        if (text.Contains("required", StringComparison.OrdinalIgnoreCase))
            return Tr("у бота нет платной подписки на этот сервис");
        if (text.Contains("timeout", StringComparison.OrdinalIgnoreCase) || text.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return Tr("сервис не ответил боту вовремя");
        var own = text[(text.IndexOf("ошибка:", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? at + 7 : 0)..];
        own = TechnicalPattern().Replace(own, "").ReplaceLineEndings(" ").Trim();
        return own.Length == 0 ? Tr("бот не назвал причину") : Tr($"бот пишет: {(own.Length > 90 ? own[..90] + "…" : own)}");
    }

    public static string DescribeSearchError(string? message) =>
        message?.Contains("BOT_RESPONSE_TIMEOUT", StringComparison.OrdinalIgnoreCase) == true || message?.Contains("timeout", StringComparison.OrdinalIgnoreCase) == true
            ? Tr("Бот не ответил вовремя. Попробуйте ещё раз.")
            : Tr("Бот не принял запрос. Попробуйте позже.");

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
    [GeneratedRegex(@"(?<!\p{L})(youtube music|music\.youtube)", RegexOptions.IgnoreCase)] private static partial Regex YouTubeMusicSign();
    [GeneratedRegex(@"^\d+:\d\d(?::\d\d)? - (.+?) - (.+)$")] private static partial Regex LinePattern();
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex WordPattern();
    [GeneratedRegex(@"\[url=.*|https?://\S+", RegexOptions.Singleline)] private static partial Regex TechnicalPattern();
    [GeneratedRegex(@"(?<!\p{L})(youtube|youtu\.be)", RegexOptions.IgnoreCase)] private static partial Regex YouTubeSign();
}
