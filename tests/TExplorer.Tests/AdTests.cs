using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public class AdTests
{
    private static Ad Some(long id = 1, int min = 0, int max = 0, AdSource source = AdSource.Chat) => new(source, -100, id, false, true, "", [], "", "", "", "", MinSeconds: min, MaxSeconds: max);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void ASponsoredMessageIsReadWhole()
    {
        var ad = Ads.Read(Json("""
            {"message_id":77,"is_recommended":false,"can_be_reported":true,"title":"Shop","button_text":"Open","accent_color_id":4,"additional_info":"Licence 1",
             "content":{"@type":"messagePhoto","caption":{"text":"Buy now","entities":[{"offset":0,"length":3,"type":{"@type":"textEntityTypeBold"}}]}},
             "sponsor":{"url":"https://example.com/","info":"Shop Ltd"}}
            """), -100);
        Assert.Equal((AdSource.Chat, -100L, 77L, true, "Shop", "Open", "https://example.com/", 4), (ad.Source, ad.ChatId, ad.Id, ad.CanBeReported, ad.Title, ad.ButtonText, ad.Url, ad.ColorId));
        Assert.Equal("Buy now", string.Concat(ad.Text.Select(r => r.Text)));
        Assert.Equal(FeedStyle.Bold, ad.Text[0].Style);
        Assert.Equal("Shop Ltd\n\nLicence 1", ad.About);
        Assert.Equal(-1, Ads.Read(Json("""{"message_id":1}"""), -100).ColorId); // Nothing but the id is certain.
    }

    [Fact]
    public void AViewIsReportedAsSeenInTheChat()
    {
        var (method, request) = Ads.BuildView(Some(77));
        Assert.Equal("viewMessages", method);
        Assert.Equal("messageSourceChatHistory", (string?)request["source"]!["@type"]); // Otherwise TDLib silently ignores it.
    }

    [Theory]
    [InlineData("https://t.me/channel", true, false)]
    [InlineData("tg://resolve?domain=channel", true, false)]
    [InlineData("https://example.com/", true, true)]
    [InlineData("https://t.me.example.com/", true, true)]
    [InlineData("file:///C:/a.exe", false, false)]
    [InlineData("ms-settings://x", false, false)]
    [InlineData("", false, false)]
    public void OnlyKnownAddressesOpenWithoutAQuestion(string url, bool opens, bool asks)
    {
        var link = Ads.LinkOf(url);
        Assert.Equal(opens, link is not null);
        if (link is not null)
            Assert.Equal(asks, Ads.NeedsQuestion(link));
    }

    [Fact]
    public void AdvertisementsKeepTheirDistanceInTheFeed()
    {
        long[] posts = [9, 8, 7, 6, 5];
        Ad[] ads = [Some(1), Some(2), Some(3)];
        Assert.Equal([(9L, 1L)], Ads.Place(posts, ads, 0).Select(p => (p.Key, p.Value.Id)));
        Assert.Equal([(9L, 1L), (6L, 2L)], Ads.Place(posts, ads, 3).Select(p => (p.Key, p.Value.Id)));
        Assert.Empty(Ads.Place([], ads, 0));
    }

    [Fact]
    public void AdvertisementsOverAVideoFollowTheirTimes()
    {
        var schedule = new AdSchedule([Some(1, min: 2, max: 5), Some(2, max: 3)], startDelay: 3, betweenDelay: 4);
        schedule.Tick(2);
        Assert.Null(schedule.Current);
        schedule.Tick(1);
        Assert.Equal(1, schedule.Current!.Id);
        Assert.False(schedule.CanHide);
        Assert.Equal(2, schedule.SecondsToHide);
        schedule.Tick(2);
        Assert.True(schedule.CanHide);
        schedule.Tick(3); // It hides by itself.
        Assert.Null(schedule.Current);
        Assert.False(schedule.IsOver);
        schedule.Tick(4);
        Assert.Equal(2, schedule.Current!.Id);
        schedule.Hide();
        Assert.True(schedule.IsOver);

        var reported = new AdSchedule([Some(1), Some(2)], startDelay: 0, betweenDelay: 0);
        reported.Tick(1);
        reported.End();
        reported.Tick(1);
        Assert.Null(reported.Current);
        Assert.True(reported.IsOver);
    }

    [Fact]
    public void AReportAsksForAReasonFirst()
    {
        var (result, title, options) = Ads.ReadReport(Json("""{"@type":"reportSponsoredResultOptionRequired","title":"Why?","options":[{"id":"YQ==","text":"Spam"}]}"""));
        Assert.Equal((AdReport.Choose, "Why?"), (result, title));
        Assert.Equal([("YQ==", "Spam")], options);
        Assert.Equal(AdReport.Done, Ads.ReadReport(Json("""{"@type":"reportSponsoredResultOk"}""")).Result);
        Assert.Equal(AdReport.Hidden, Ads.ReadReport(Json("""{"@type":"reportSponsoredResultAdsHidden"}""")).Result);
        Assert.Equal(AdReport.NeedsPremium, Ads.ReadReport(Json("""{"@type":"reportSponsoredResultPremiumRequired"}""")).Result);
        Assert.Equal(AdReport.Failed, Ads.ReadReport(Json("""{"@type":"error"}""")).Result);
    }
}
