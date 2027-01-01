using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace TExplorer.Tests;

public class NewsfeedTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Theory]
    [InlineData(false, false, true, false)] // Telegram has not opened it, Premium does not help.
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, false, true)] // Opened to everybody.
    public void TheNewsAreShownOnlyWhereTelegramOpensThem(bool isAvailable, bool needsPremium, bool isPremium, bool isOpen) =>
        Assert.Equal(isOpen, Newsfeed.IsOpen(isAvailable, needsPremium, isPremium));

    [Fact]
    public void AdvertisementsKeepTheDistancesOfTelegram()
    {
        double[] tall = [.. Enumerable.Repeat(500.0, 30)];
        Assert.Equal([10, 17, 24], Newsfeed.AdPlaces(tall, ads: 3, first: 10, between: 7, screen: 1000, isEnd: false));
        // Seven low posts are less than two screens, so the next one waits.
        double[] low = [.. Enumerable.Repeat(100.0, 40)];
        Assert.Equal([10, 30], Newsfeed.AdPlaces(low, ads: 3, first: 10, between: 7, screen: 1000, isEnd: false));
    }

    [Fact]
    public void PlacesStayWhenPostsAreAdded()
    {
        double[] some = [.. Enumerable.Range(0, 25).Select(i => 80.0 + i * 37 % 400)];
        double[] more = [.. some, .. Enumerable.Repeat(300.0, 50)];
        var before = Newsfeed.AdPlaces(some, 5, 4, 3, 700, isEnd: false);
        Assert.NotEmpty(before);
        Assert.Equal(before, Newsfeed.AdPlaces(more, 5, 4, 3, 700, isEnd: false).Take(before.Count));
    }

    [Fact]
    public void AShortFeedEndsWithAnAdvertisement()
    {
        double[] posts = [300, 300, 300];
        Assert.Empty(Newsfeed.AdPlaces(posts, 2, first: 10, between: 7, screen: 1000, isEnd: false));
        Assert.Equal([3], Newsfeed.AdPlaces(posts, 2, first: 10, between: 7, screen: 1000, isEnd: true));
        Assert.Empty(Newsfeed.AdPlaces([], 2, first: 10, between: 7, screen: 1000, isEnd: true));
        Assert.Empty(Newsfeed.AdPlaces(posts, 0, first: 0, between: 7, screen: 1000, isEnd: true));
    }

    [Fact]
    public void TheLineStandsBetweenNewAndReadPosts()
    {
        NewsPosition[] posts = [new(30, -1, 5), new(20, -2, 9), new(20, -3, 1), new(10, -1, 4)];
        Assert.Equal(2, Newsfeed.ReadFrom(posts, new(20, -3, 1)));
        Assert.Equal(3, Newsfeed.ReadFrom(posts, new(15, -9, 9))); // That post is gone.
        Assert.Equal(-1, Newsfeed.ReadFrom(posts, new(40, -1, 6))); // Nothing new.
        Assert.Equal(-1, Newsfeed.ReadFrom(posts, new(1, -1, 1))); // Not loaded yet.
        Assert.Equal(-1, Newsfeed.ReadFrom(posts, null));
    }

    [Fact]
    public void RecommendationsAreReadWithTheirAlbums()
    {
        var (messages, hasCategories) = Newsfeed.ReadRecommended(Json("""
            {"items":[{"@type":"newsfeedItemInterestCategories"},{"@type":"newsfeedItemMessage","message":{"id":7}},
                      {"@type":"newsfeedItemMessageAlbum","messages":[{"id":1},{"id":2}]},{"@type":"newsfeedItemOfTomorrow"}]}
            """));
        Assert.True(hasCategories);
        Assert.Equal([7, 2, 1], messages.Select(m => m.GetProperty("id").GetInt32()));
    }

    [Theory]
    [InlineData(null, false, false, false)]
    [InlineData("Аудио", true, false, false)]
    [InlineData("Голосовое", false, false, false)]
    [InlineData("Видео", false, false, true)]
    [InlineData("Изображение", false, false, true)]
    [InlineData("Документ", false, true, false)]
    public void AFilterTakesItsOwnKinds(string? kind, bool music, bool files, bool pictures)
    {
        Assert.True(Newsfeed.Suits(kind, NewsFilter.All));
        Assert.Equal((music, files, pictures), (Newsfeed.Suits(kind, NewsFilter.Music), Newsfeed.Suits(kind, NewsFilter.Files), Newsfeed.Suits(kind, NewsFilter.Pictures)));
    }

    [Fact]
    public void AJoinIsDoneOnlyWhenTelegramSaysSo()
    {
        Assert.Equal(NewsJoin.Done, Newsfeed.ReadJoin(Json("""{"@type":"chatJoinResultSuccess"}""")));
        Assert.Equal(NewsJoin.Requested, Newsfeed.ReadJoin(Json("""{"@type":"chatJoinResultRequestSent"}""")));
        Assert.Equal(NewsJoin.Refused, Newsfeed.ReadJoin(Json("""{"@type":"chatJoinResultDeclined"}""")));
    }

    [Fact]
    public void ReactionsOfAPostAreRead()
    {
        var post = Json("""
            {"interaction_info":{"reactions":{"are_tags":false,"reactions":[
              {"type":{"@type":"reactionTypePaid"},"total_count":25},{"type":{"@type":"reactionTypeEmoji","emoji":"👍"},"total_count":12,"is_chosen":true}]}}}
            """);
        Assert.Equal([new(null, 25, false), new(new("👍"), 12, true)], Reactions.ReadOf(post));
        Assert.Empty(Reactions.ReadOf(Json("""{"interaction_info":{"reactions":{"are_tags":true,"reactions":[{"type":{"emoji":"👍"},"total_count":1}]}}}""")));
        Assert.Empty(Reactions.ReadOf(Json("""{"interaction_info":null}""")));
    }

    [Fact]
    public void AClickChangesTheCountAtOnce()
    {
        IReadOnlyList<PostReaction> before = [new(new("👍"), 12, false), new(new("🔥"), 1, true)];
        Assert.Equal(new(new("👍"), 13, true), Reactions.With(before, new("👍"), true)[0]);
        Assert.Single(Reactions.With(before, new("🔥"), false)); // The last one is gone.
        Assert.Equal(new(new("🎉"), 1, true), Reactions.With(before, new("🎉"), true)[2]);
        Assert.Same(before, Reactions.With(before, new("🔥"), true)); // The update came first.
    }

    [Theory]
    [InlineData("""{"has_sponsored_messages_enabled":true}""", true)]
    [InlineData("""{"has_sponsored_messages_enabled":false}""", false)]
    [InlineData("{}", true)] // Ads are never taken for switched off without a word of Telegram.
    public void TheAdSettingIsReadFromTheAccount(string info, bool isAllowed) => Assert.Equal(isAllowed, Ads.ReadAllowed(Json(info)));

    [Fact]
    public void WhyThereAreNoReactionsIsTold()
    {
        const string lists = """ "top_reactions":[{"type":{"emoji":"👍"},"needs_premium":false},{"type":{"emoji":"🦄"},"needs_premium":true}] """;
        Assert.Single(Reactions.ReadAvailable(Json("{" + lists + "}"), isPremium: false).Tags);
        Assert.Equal(2, Reactions.ReadAvailable(Json("{" + lists + "}"), isPremium: true).Tags.Count);
        var (tags, reason) = Reactions.ReadAvailable(Json("{" + lists + ""","unavailability_reason":{"@type":"reactionUnavailabilityReasonGuest"}}"""), isPremium: true);
        Assert.Empty(tags);
        Assert.NotEmpty(reason);
        Assert.NotEmpty(Reactions.ReadAvailable(Json("{}"), isPremium: true).Reason);
    }

    [Fact]
    public void AnEmptyListWithoutAReasonIsNotCalledARestriction()
    {
        // TDLib answers so also while the channel's reactions are not loaded yet.
        var restricted = Reactions.ReadAvailable(Json("""{"unavailability_reason":{"@type":"reactionUnavailabilityReasonRestricted"}}"""), isPremium: true).Reason;
        Assert.NotEqual(restricted, Reactions.ReadAvailable(Json("{}"), isPremium: true).Reason);
    }

    [Theory]
    [InlineData("""{"@type":"chatAvailableReactionsAll","max_reaction_count":11}""", false, "On")]
    [InlineData("""{"@type":"chatAvailableReactionsSome","reactions":[{"@type":"reactionTypeEmoji","emoji":"👍"}],"max_reaction_count":11}""", false, "On")]
    [InlineData("""{"@type":"chatAvailableReactionsSome","reactions":[],"max_reaction_count":11}""", false, "Unknown")]
    [InlineData("""{"@type":"chatAvailableReactionsSome","reactions":[],"max_reaction_count":11}""", true, "Off")]
    public void ReactionsOfAChatAreOffOnlyWhenItsInfoIsLoaded(string available, bool isLoaded, string expected) =>
        Assert.Equal(Enum.Parse<ReactionsInChat>(expected), Reactions.StateOf(Json(available), isLoaded));

    [Fact]
    public void TheFullInfoIsAskedForGroupsAndChannelsOnly()
    {
        Assert.Equal("getSupergroupFullInfo", Reactions.BuildGetFullInfo(Json("""{"type":{"@type":"chatTypeSupergroup","supergroup_id":7,"is_channel":true}}"""))?.Method);
        Assert.Equal(7, (long)Reactions.BuildGetFullInfo(Json("""{"type":{"@type":"chatTypeSupergroup","supergroup_id":7,"is_channel":true}}"""))!.Value.Request["supergroup_id"]!);
        Assert.Equal("getBasicGroupFullInfo", Reactions.BuildGetFullInfo(Json("""{"type":{"@type":"chatTypeBasicGroup","basic_group_id":5}}"""))?.Method);
        Assert.Null(Reactions.BuildGetFullInfo(Json("""{"type":{"@type":"chatTypePrivate","user_id":1}}""")));
    }

    /// <summary>The real tdjson.dll must know every method and field, see <see cref="TdlibTopicApiTests"/>.</summary>
    [Fact]
    public async Task TheBundledTdlibKnowsTheNewsfeed()
    {
        await using var client = new TdJsonClient();
        client.Start();
        var ad = new Ad(AdSource.News, 0, 7, false, true, "", [], "", "", "", "");
        foreach (var (method, request) in new (string, JsonObject)[]
        {
            ("getNewsfeed", Newsfeed.BuildGet(new(1, -100, 2), 50)),
            ("readNewsfeed", Newsfeed.BuildRead(new(1, -100, 2))),
            ("getRecommendedNewsfeed", Newsfeed.BuildRecommended(30, false)),
            ("searchRecommendedNewsfeed", Newsfeed.BuildSearch("a", 10)),
            ("setNewsfeedInterestCategories", Newsfeed.BuildSetCategories([1])),
            ("setNewsfeedMessageInterest", Newsfeed.BuildInterest(-100, 1, true)),
            ("setNewsfeedChatIsHidden", Newsfeed.BuildHide(-100, true)),
            ("getNewsfeedHiddenChats", Newsfeed.BuildGetHidden("")),
            ("toggleChatIsHiddenFromChatLists", Newsfeed.BuildJoin(-100)),
            ("setNewsfeedRecommendedTabSelected", Newsfeed.BuildSelectTab(true)),
            ("getNewsfeedSponsoredMessages", Newsfeed.BuildGetAds(true)),
            ("viewMessages", Newsfeed.BuildView(-100, [1])),
            ("getMessageAvailableReactions", Reactions.BuildGetAvailable(-100, 1)),
            ("getMessages", Reactions.BuildGetMessages(-100, [1, 2])),
            ("getSupergroupFullInfo", new JsonObject { ["supergroup_id"] = 7 }),
            ("getBasicGroupFullInfo", new JsonObject { ["basic_group_id"] = 5 }),
            Reactions.BuildSet(-100, 1, new("👍"), isOn: true),
            ("toggleHasSponsoredMessagesEnabled", Ads.BuildAllow(false)),
            Ads.BuildView(ad),
            Ads.BuildClick(ad, isMedia: false, isFullscreen: false),
            Ads.BuildReport(ad, "")
        })
            await TdlibTopicApiTests.AssertFieldsKnown(client, method, request);
        Assert.DoesNotContain("Unknown class", await TdlibTopicApiTests.ErrorOf(client, "getNewsfeedInterestCategories", []));
    }
}
