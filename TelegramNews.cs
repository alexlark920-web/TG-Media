using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

internal sealed record NewsCategory(int Id, string Title, string Emoji, bool IsSelected);

/// <param name="Count">New messages of the page, also those the app does not show.</param>
internal sealed record NewsPage(IReadOnlyList<FeedMessage<TelegramMediaItem>> Messages, int Count, NewsPosition? Last, bool HasCategories);

// The newsfeed of Telegram. Nothing here is asked for while it is closed to the account.
internal sealed partial class TelegramService
{
#if DEBUG
    // TEXPLORER_READONLY=1: a look at the real account leaves no views and no read marks.
    private static readonly bool LeavesNoTraces = Environment.GetEnvironmentVariable("TEXPLORER_READONLY") == "1";
#else
    private const bool LeavesNoTraces = false;
#endif
    private bool _isNewsAvailable, _newsNeedsPremium;

    public bool IsNewsOpen => Newsfeed.IsOpen(_isNewsAvailable, _newsNeedsPremium, IsPremium);

    /// <summary>The tab chosen last, here or on another device.</summary>
    public bool IsRecommendedNewsSelected { get; private set; } = true;

    public NewsPosition? NewsReadPosition { get; private set; }

    public event Action? NewsAccessChanged;

    private void HandleNewsUpdate(string? type, JsonElement root)
    {
        switch (type)
        {
            case "updateOption":
                var isOn = root.TryGetProperty("value", out var option) && option.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.True;
                switch (root.GetProperty("name").GetString())
                {
                    case "is_newsfeed_available":
                        _isNewsAvailable = isOn;
                        break;
                    case "need_premium_for_newsfeed":
                        _newsNeedsPremium = isOn;
                        break;
                    case "is_premium":
                        break;
                    default:
                        return;
                }
                NewsAccessChanged?.Invoke();
                break;
            case "updateNewsfeedSettings" when root.TryGetProperty("settings", out var settings):
                IsRecommendedNewsSelected = settings.TryGetProperty("is_recommended_newsfeed_selected", out var isSelected) && isSelected.ValueKind == JsonValueKind.True;
                break;
            case "updateNewsfeedReadPosition" when root.TryGetProperty("read_position", out var position):
                NewsReadPosition = Newsfeed.ReadPosition(position);
                break;
        }
    }

    /// <summary>Posts of the user's channels, from the newest to the oldest.</summary>
    public async Task<NewsPage> GetNewsAsync(NewsPosition? from, CancellationToken cancellationToken)
    {
        using var answer = await AskForNewsAsync("getNewsfeed", Newsfeed.BuildGet(from, 50), cancellationToken).ConfigureAwait(false);
        var messages = ListOf(answer.RootElement, "messages").Where(m => m.ValueKind == JsonValueKind.Object).ToList();
        var last = messages.Select(m => new NewsPosition(m.GetProperty("date").GetInt64(), m.GetProperty("chat_id").GetInt64(), m.GetProperty("id").GetInt64())).Min();
        return new(await ReadNewsAsync(messages, cancellationToken).ConfigureAwait(false), messages.Count(m => from is null || m.GetProperty("id").GetInt64() != from.MessageId || m.GetProperty("chat_id").GetInt64() != from.ChatId), last, false);
    }

    /// <summary>The next portion of recommended posts.</summary>
    public async Task<NewsPage> GetRecommendedNewsAsync(bool refresh, CancellationToken cancellationToken)
    {
        using var answer = await AskForNewsAsync("getRecommendedNewsfeed", Newsfeed.BuildRecommended(30, refresh), cancellationToken).ConfigureAwait(false);
        var (messages, hasCategories) = Newsfeed.ReadRecommended(answer.RootElement);
        return new(await ReadNewsAsync(messages, cancellationToken).ConfigureAwait(false), messages.Count, null, hasCategories);
    }

    public async Task<NewsPage> SearchNewsAsync(string query, CancellationToken cancellationToken)
    {
        using var answer = await AskForNewsAsync("searchRecommendedNewsfeed", Newsfeed.BuildSearch(query, 100), cancellationToken).ConfigureAwait(false);
        var (messages, _) = Newsfeed.ReadRecommended(answer.RootElement);
        return new(await ReadNewsAsync(messages, cancellationToken).ConfigureAwait(false), messages.Count, null, false);
    }

    private async Task<List<FeedMessage<TelegramMediaItem>>> ReadNewsAsync(IEnumerable<JsonElement> messages, CancellationToken ct)
    {
        var posts = new List<FeedMessage<TelegramMediaItem>>();
        foreach (var message in messages)
        {
            var (chatId, id) = (message.GetProperty("chat_id").GetInt64(), message.GetProperty("id").GetInt64());
            var chatTitle = await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);
            if (await ReadPostAsync(chatId, chatTitle, id, message, ct).ConfigureAwait(false) is { } post)
                posts.Add(post with { ChatTitle = chatTitle });
        }
        return posts;
    }

    public async Task<(List<(Ad Ad, TelegramMediaItem? Media, TelegramMediaItem? Photo)> Ads, int First, int Between)> GetNewsAdsAsync(bool isRecommended, CancellationToken cancellationToken)
    {
        using var answer = await AskForNewsAsync("getNewsfeedSponsoredMessages", Newsfeed.BuildGetAds(isRecommended), cancellationToken).ConfigureAwait(false);
        return (ReadAds(answer.RootElement, 0, AdSource.News), ReadInt(answer.RootElement, "messages_before_first"), ReadInt(answer.RootElement, "messages_between"));
    }

    public async Task<List<NewsCategory>> GetNewsCategoriesAsync(CancellationToken cancellationToken)
    {
        using var answer = await AskForNewsAsync("getNewsfeedInterestCategories", [], cancellationToken).ConfigureAwait(false);
        var selected = ListOf(answer.RootElement, "selected_category_ids").Select(id => id.GetInt32()).ToHashSet();
        return ListOf(answer.RootElement, "categories")
            .Select(c => new NewsCategory(c.GetProperty("id").GetInt32(), ReadString(c, "title") ?? "", ReadString(c, "emoji") ?? "", selected.Contains(c.GetProperty("id").GetInt32()))).ToList();
    }

    public Task SetNewsCategoriesAsync(IEnumerable<int> ids) => TellNewsAsync("setNewsfeedInterestCategories", Newsfeed.BuildSetCategories(ids));

    public Task SetNewsInterestAsync(long chatId, long messageId, bool isInteresting) => TellNewsAsync("setNewsfeedMessageInterest", Newsfeed.BuildInterest(chatId, messageId, isInteresting));

    public Task HideFromNewsAsync(long chatId, bool isHidden) => TellNewsAsync("setNewsfeedChatIsHidden", Newsfeed.BuildHide(chatId, isHidden));

    public async Task<List<(long Id, string Title)>> GetHiddenNewsChatsAsync(CancellationToken cancellationToken)
    {
        var hidden = new List<(long, string)>();
        for (var offset = ""; ;)
        {
            using var answer = await AskForNewsAsync("getNewsfeedHiddenChats", Newsfeed.BuildGetHidden(offset), cancellationToken).ConfigureAwait(false);
            foreach (var chat in ListOf(answer.RootElement, "chats").ToList())
            {
                var id = chat.GetProperty("chat_id").GetInt64();
                hidden.Add((id, await ResolveChatTitleAsync(id, cancellationToken).ConfigureAwait(false)));
            }
            offset = ReadString(answer.RootElement, "next_offset") ?? "";
            if (offset.Length == 0 || hidden.Count >= 1000)
                return hidden;
        }
    }

    public async Task SelectNewsTabAsync(bool isRecommended)
    {
        IsRecommendedNewsSelected = isRecommended;
        if (!LeavesNoTraces)
            await TellNewsAsync("setNewsfeedRecommendedTabSelected", Newsfeed.BuildSelectTab(isRecommended)).ConfigureAwait(false);
    }

    public async Task MarkNewsReadAsync(NewsPosition newest)
    {
        if (!LeavesNoTraces)
            await TellNewsAsync("readNewsfeed", Newsfeed.BuildRead(newest)).ConfigureAwait(false);
    }

    public async Task ViewNewsAsync(long chatId, IEnumerable<long> messageIds)
    {
        if (!LeavesNoTraces)
            await TellNewsAsync("viewMessages", Newsfeed.BuildView(chatId, messageIds)).ConfigureAwait(false);
    }

    /// <summary>Whether the user is in the channel already, perhaps with the channel kept out of the lists.</summary>
    public async Task<bool> IsMemberAsync(long chatId, CancellationToken cancellationToken)
    {
        using var chat = await AskForNewsAsync("getChat", new JsonObject { ["chat_id"] = chatId }, cancellationToken).ConfigureAwait(false);
        if (!chat.RootElement.TryGetProperty("type", out var type) || !type.TryGetProperty("supergroup_id", out var id))
            return true;
        using var group = await AskForNewsAsync("getSupergroup", new JsonObject { ["supergroup_id"] = id.GetInt64() }, cancellationToken).ConfigureAwait(false);
        return group.RootElement.TryGetProperty("status", out var status) && ReadString(status, "@type") is "chatMemberStatusMember" or "chatMemberStatusCreator" or "chatMemberStatusAdministrator" or "chatMemberStatusRestricted";
    }

    /// <summary>Joins the channel, but keeps it out of the lists of chats. Only after the user has agreed.</summary>
    public async Task<NewsJoin> JoinForNewsAsync(long chatId)
    {
        using var answer = await AskForNewsAsync("toggleChatIsHiddenFromChatLists", Newsfeed.BuildJoin(chatId), CancellationToken.None).ConfigureAwait(false);
        return Newsfeed.ReadJoin(answer.RootElement);
    }

    private async Task TellNewsAsync(string method, JsonObject request)
    {
        using (await AskForNewsAsync(method, request, CancellationToken.None).ConfigureAwait(false))
        {
        }
    }

    private async Task<JsonDocument> AskForNewsAsync(string method, JsonObject request, CancellationToken cancellationToken)
    {
        if (!IsNewsOpen)
            throw new InvalidOperationException(Tr("Telegram закрыл новости для этого аккаунта."));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var answer = JsonDocument.Parse(await SendTdlibAsync(method, request, linked.Token).ConfigureAwait(false));
        if (!IsError(answer.RootElement, out _))
            return answer;
        answer.Dispose();
        throw new InvalidOperationException(Tr("Не удалось загрузить новости."));
    }
}
