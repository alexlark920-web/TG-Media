using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

internal enum AdSource
{
    Chat,
    Video,
    Search,
    News
}

/// <summary>An official sponsored message of Telegram. Every client that shows channels must show them.</summary>
/// <param name="Id">Of the message, the advertisement in a video or the found chat, see <paramref name="Source"/>.</param>
/// <param name="ColorId">Accent color chosen by the sponsor, -1 without one.</param>
/// <param name="FoundChatId">The advertised chat of a search.</param>
internal sealed record Ad(
    AdSource Source,
    long ChatId,
    long Id,
    bool IsRecommended,
    bool CanBeReported,
    string Title,
    IReadOnlyList<FeedRun> Text,
    string ButtonText,
    string Url,
    string SponsorInfo,
    string AdditionalInfo,
    int ColorId = -1,
    int MinSeconds = 0,
    int MaxSeconds = 0,
    long FoundChatId = 0)
{
    public string Label => IsRecommended ? Tr("Рекомендация") : Tr("Реклама");

    public string About => string.Join("\n\n", new[] { SponsorInfo, AdditionalInfo }.Where(t => t.Length > 0));
}

internal enum AdReport
{
    Done,
    Failed,
    Choose,
    Hidden,
    NeedsPremium
}

/// <summary>Requests and rules of sponsored messages: https://core.telegram.org/api/sponsored-messages.</summary>
internal static class Ads
{
    // These open without a question; about every other address the user is asked first.
    private static readonly HashSet<string> OwnHosts = ["telegram.org", "telegram.me", "t.me", "telegra.ph", "graph.org", "fragment.com", "telesco.pe"];

    /// <summary>The setting of the account. Telegram lets only Premium users switch sponsored messages off.</summary>
    public static JsonObject BuildAllow(bool isAllowed) => new() { ["has_sponsored_messages_enabled"] = isAllowed };

    public static bool ReadAllowed(JsonElement userFullInfo) =>
        !userFullInfo.TryGetProperty("has_sponsored_messages_enabled", out var isOn) || isOn.ValueKind != JsonValueKind.False;

    public static JsonObject BuildGet(long chatId) => new() { ["chat_id"] = chatId };

    public static JsonObject BuildGetForVideo(long chatId, long messageId) => new() { ["chat_id"] = chatId, ["message_id"] = messageId };

    public static JsonObject BuildFind(string query) => new() { ["query"] = query };

    /// <remarks>Without the source TDLib takes the view for one from elsewhere, because the app never opens chats, and does not count it.</remarks>
    public static (string Method, JsonObject Request) BuildView(Ad ad) => ad.Source switch
    {
        AdSource.Video => ("viewVideoMessageAdvertisement", new() { ["advertisement_unique_id"] = ad.Id }),
        AdSource.Search => ("viewSponsoredChat", new() { ["sponsored_chat_unique_id"] = ad.Id }),
        AdSource.News => ("viewNewsfeedSponsoredMessage", new() { ["message_id"] = ad.Id }),
        _ => ("viewMessages", new()
        {
            ["chat_id"] = ad.ChatId,
            ["message_ids"] = new JsonArray(ad.Id),
            ["source"] = new JsonObject { ["@type"] = "messageSourceChatHistory" },
            ["force_read"] = false
        })
    };

    public static (string Method, JsonObject Request) BuildClick(Ad ad, bool isMedia, bool isFullscreen) => ad.Source switch
    {
        AdSource.Video => ("clickVideoMessageAdvertisement", new() { ["advertisement_unique_id"] = ad.Id }),
        AdSource.Search => ("openSponsoredChat", new() { ["sponsored_chat_unique_id"] = ad.Id }),
        AdSource.News => ("clickNewsfeedSponsoredMessage", new() { ["message_id"] = ad.Id, ["is_media_click"] = isMedia, ["from_fullscreen"] = isFullscreen }),
        _ => ("clickChatSponsoredMessage", new() { ["chat_id"] = ad.ChatId, ["message_id"] = ad.Id, ["is_media_click"] = isMedia, ["from_fullscreen"] = isFullscreen })
    };

    /// <param name="option">Empty at first, then what the user has chosen.</param>
    public static (string Method, JsonObject Request) BuildReport(Ad ad, string option) => ad.Source switch
    {
        AdSource.Video => ("reportVideoMessageAdvertisement", new() { ["advertisement_unique_id"] = ad.Id, ["option_id"] = option }),
        AdSource.Search => ("reportSponsoredChat", new() { ["sponsored_chat_unique_id"] = ad.Id, ["option_id"] = option }),
        AdSource.News => ("reportNewsfeedSponsoredMessage", new() { ["message_id"] = ad.Id, ["option_id"] = option }),
        _ => ("reportChatSponsoredMessage", new() { ["chat_id"] = ad.ChatId, ["message_id"] = ad.Id, ["option_id"] = option })
    };

    public static Ad Read(JsonElement message, long chatId, AdSource source = AdSource.Chat)
    {
        var sponsor = Part(message, "sponsor");
        return new Ad(source, chatId, Number(message, "message_id"), Flag(message, "is_recommended"), Flag(message, "can_be_reported"),
            Text(message, "title"), Part(message, "content") is { ValueKind: JsonValueKind.Object } content ? Feed.TextOf(content) : [], Text(message, "button_text"), Text(sponsor, "url"), Text(sponsor, "info"),
            Text(message, "additional_info"), message.TryGetProperty("accent_color_id", out _) ? (int)Number(message, "accent_color_id") : -1);
    }

    public static Ad ReadForVideo(JsonElement ad)
    {
        var sponsor = Part(ad, "sponsor");
        var text = Text(ad, "text");
        return new Ad(AdSource.Video, 0, Number(ad, "unique_id"), false, Flag(ad, "can_be_reported"), Text(ad, "title"),
            text.Length > 0 ? [new FeedRun(text, FeedStyle.None, null)] : [], "", Text(sponsor, "url"), Text(sponsor, "info"), Text(ad, "additional_info"),
            MinSeconds: (int)Number(ad, "min_display_duration"), MaxSeconds: (int)Number(ad, "max_display_duration"));
    }

    public static Ad ReadFound(JsonElement chat) => new(AdSource.Search, 0, Number(chat, "unique_id"), false, true, "", [], "", "",
        Text(chat, "sponsor_info"), Text(chat, "additional_info"), FoundChatId: Number(chat, "chat_id"));

    public static (AdReport Result, string Title, List<(string Id, string Text)> Options) ReadReport(JsonElement answer) => Text(answer, "@type") switch
    {
        "reportSponsoredResultOk" => (AdReport.Done, "", []),
        "reportSponsoredResultAdsHidden" => (AdReport.Hidden, "", []),
        "reportSponsoredResultPremiumRequired" => (AdReport.NeedsPremium, "", []),
        "reportSponsoredResultOptionRequired" => (AdReport.Choose, Text(answer, "title"),
            Part(answer, "options") is { ValueKind: JsonValueKind.Array } options ? options.EnumerateArray().Select(o => (Text(o, "id"), Text(o, "text"))).ToList() : []),
        _ => (AdReport.Failed, "", [])
    };

    /// <summary>What a click opens, or null for an address that could start another program.</summary>
    public static Uri? LinkOf(string url)
    {
        if (url.StartsWith("tg://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(url, UriKind.Absolute, out var app) ? app : null;
        return url.Length > 0 && Feed.WebAddress(url) is { } web ? new Uri(web) : null;
    }

    public static bool NeedsQuestion(Uri link) => link.Scheme != "tg" && !OwnHosts.Contains(link.Host.ToLowerInvariant());

    /// <summary>Before which posts the advertisements stand. The newest post is the first here, so what Telegram puts after it goes before it.</summary>
    /// <param name="between">At least so many messages between two of them; 0 when only one may be shown.</param>
    public static List<int> Places(int posts, int ads, int between)
    {
        var places = new List<int>();
        for (var i = 0; i < ads && (i == 0 || between > 0) && i * (long)between < posts; i++)
            places.Add(i * between);
        return places;
    }

    private static JsonElement Part(JsonElement owner, string name) => owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var part) ? part : default;

    private static string Text(JsonElement owner, string name) => Part(owner, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() ?? "" : "";

    private static bool Flag(JsonElement owner, string name) => Part(owner, name).ValueKind == JsonValueKind.True;

    private static long Number(JsonElement owner, string name) => Part(owner, name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out var value) ? value : 0;
}

/// <summary>When advertisements appear over a video. Only the time while it plays counts.</summary>
internal sealed class AdSchedule(IReadOnlyList<Ad> ads, int startDelay, int betweenDelay)
{
    private int _next;
    private double _wait = startDelay, _shown;

    public Ad? Current { get; private set; }

    /// <summary>Whether the user may already hide it.</summary>
    public bool CanHide => Current is { } ad && _shown >= ad.MinSeconds;

    public int SecondsToHide => Current is { } ad ? (int)Math.Ceiling(Math.Max(0, ad.MinSeconds - _shown)) : 0;

    public bool IsOver => Current is null && _next >= ads.Count;

    public void Tick(double seconds)
    {
        if (Current is { } ad)
        {
            _shown += seconds;
            if (ad.MaxSeconds > 0 && _shown >= ad.MaxSeconds)
                Hide();
            return;
        }
        _wait -= seconds;
        if (_wait > 0 || _next >= ads.Count)
            return;
        Current = ads[_next++];
        _shown = 0;
    }

    public void Hide()
    {
        Current = null;
        _wait = betweenDelay;
    }

    /// <summary>After a report that hides them all.</summary>
    public void End()
    {
        Current = null;
        _next = ads.Count;
    }
}
