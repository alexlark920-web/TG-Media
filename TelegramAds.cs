using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

internal sealed partial class TelegramService
{
    /// <summary>Sponsored messages of a channel or a bot. TDLib keeps the answer for five minutes itself.</summary>
    public async Task<(List<(Ad Ad, TelegramMediaItem? Media, TelegramMediaItem? Photo)> Ads, int Between)> GetAdsAsync(long chatId, CancellationToken cancellationToken)
    {
        using var answer = await AskForAdsAsync("getChatSponsoredMessages", Ads.BuildGet(chatId), cancellationToken).ConfigureAwait(false);
        return (ReadAds(answer.RootElement, chatId, AdSource.Chat), ReadInt(answer.RootElement, "messages_between"));
    }

    private static List<(Ad Ad, TelegramMediaItem? Media, TelegramMediaItem? Photo)> ReadAds(JsonElement answer, long chatId, AdSource source)
    {
        var ads = new List<(Ad, TelegramMediaItem?, TelegramMediaItem?)>();
        foreach (var message in ListOf(answer, "messages"))
        {
            var ad = Ads.Read(message, chatId, source);
            using var owner = JsonDocument.Parse($$"""{ "id": {{ad.Id}} }""");
            var media = message.TryGetProperty("content", out var content) && TryParseMediaItem(chatId, ad.Title, owner.RootElement, content, out var item) ? item : null;
            ads.Add((ad, media, SponsorPhoto(chatId, ad, message)));
        }
        return ads;
    }

    /// <summary>Null: Telegram does not offer them for this video.</summary>
    public async Task<AdSchedule?> GetVideoAdsAsync(long chatId, long messageId, CancellationToken cancellationToken)
    {
        using var properties = await AskForAdsAsync("getMessageProperties", TdlibMessageApi.BuildGetMessageProperties(chatId, messageId), cancellationToken).ConfigureAwait(false);
        if (!properties.RootElement.TryGetProperty("can_get_video_advertisements", out var isOffered) || isOffered.ValueKind != JsonValueKind.True)
            return null;
        using var answer = await AskForAdsAsync("getVideoMessageAdvertisements", Ads.BuildGetForVideo(chatId, messageId), cancellationToken).ConfigureAwait(false);
        return new AdSchedule(ListOf(answer.RootElement, "advertisements").Select(Ads.ReadForVideo).ToList(), ReadInt(answer.RootElement, "start_delay"), ReadInt(answer.RootElement, "between_delay"));
    }

    public async Task<List<(Ad Ad, TelegramChat Chat)>> FindSponsoredChatsAsync(string query, CancellationToken cancellationToken)
    {
        using var answer = await AskForAdsAsync("getSearchSponsoredChats", Ads.BuildFind(query), cancellationToken).ConfigureAwait(false);
        var found = new List<(Ad, TelegramChat)>();
        foreach (var ad in ListOf(answer.RootElement, "chats").Select(Ads.ReadFound).ToList())
        {
            if (await ResolveChatAsync(ad.FoundChatId, SavedMessagesChatId ?? 0, isArchive: false, cancellationToken).ConfigureAwait(false) is { } chat)
                found.Add((ad with { Title = chat.Title, Url = await PublicLinkAsync(chat, cancellationToken).ConfigureAwait(false) }, chat));
        }
        return found;
    }

    /// <summary>Whether the account gets sponsored messages at all: a setting of Telegram, the same in all its apps.</summary>
    public async Task<bool> AreAdsAllowedAsync(CancellationToken cancellationToken)
    {
        using var me = await AskForAdsAsync("getMe", [], cancellationToken).ConfigureAwait(false);
        using var info = await AskForAdsAsync("getUserFullInfo", new JsonObject { ["user_id"] = me.RootElement.GetProperty("id").GetInt64() }, cancellationToken).ConfigureAwait(false);
        return Ads.ReadAllowed(info.RootElement);
    }

    public async Task AllowAdsAsync(bool isAllowed) =>
        await SendTdlibAsync("toggleHasSponsoredMessagesEnabled", Ads.BuildAllow(isAllowed), _lifetime.Token).ConfigureAwait(false);

    public async Task ViewAdAsync(Ad ad)
    {
        if (LeavesNoTraces)
            return;
        var (method, request) = Ads.BuildView(ad);
        await SendTdlibAsync(method, request, _lifetime.Token).ConfigureAwait(false);
    }

    public async Task ClickAdAsync(Ad ad, bool isMedia, bool isFullscreen)
    {
        var (method, request) = Ads.BuildClick(ad, isMedia, isFullscreen);
        await SendTdlibAsync(method, request, _lifetime.Token).ConfigureAwait(false);
    }

    public async Task<(AdReport Result, string Title, List<(string Id, string Text)> Options)> ReportAdAsync(Ad ad, string option)
    {
        var (method, request) = Ads.BuildReport(ad, option);
        using var answer = JsonDocument.Parse(await SendTdlibAsync(method, request, _lifetime.Token).ConfigureAwait(false));
        return Ads.ReadReport(answer.RootElement);
    }

    private async Task<JsonDocument> AskForAdsAsync(string method, JsonObject request, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        return JsonDocument.Parse(await SendTdlibAsync(method, request, linked.Token).ConfigureAwait(false));
    }

    private static IEnumerable<JsonElement> ListOf(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static TelegramMediaItem? SponsorPhoto(long chatId, Ad ad, JsonElement message)
    {
        if (!message.TryGetProperty("sponsor", out var sponsor) || sponsor.ValueKind != JsonValueKind.Object || !sponsor.TryGetProperty("photo", out var photo) || photo.ValueKind != JsonValueKind.Object)
            return null;
        using var wrapped = JsonDocument.Parse($$"""{ "id": {{ad.Id}}, "content": { "@type": "messagePhoto", "photo": {{photo.GetRawText()}} } }""");
        return TryParseMediaItem(chatId, ad.Title, wrapped.RootElement, wrapped.RootElement.GetProperty("content"), out var item) ? item : null;
    }

    private async Task<string> PublicLinkAsync(TelegramChat chat, CancellationToken ct)
    {
        var (method, request) = chat.SupergroupId != 0
            ? ("getSupergroup", new JsonObject { ["supergroup_id"] = chat.SupergroupId })
            : ("getUser", TdlibChatApi.BuildGetUser(chat.Id)); // A private chat has the id of the user.
        using var answer = JsonDocument.Parse(await SendTdlibAsync(method, request, ct).ConfigureAwait(false));
        return answer.RootElement.TryGetProperty("usernames", out var names) && names.ValueKind == JsonValueKind.Object &&
            names.TryGetProperty("active_usernames", out var active) && active.ValueKind == JsonValueKind.Array && active.GetArrayLength() > 0
            ? "https://t.me/" + active[0].GetString() : "";
    }
}
