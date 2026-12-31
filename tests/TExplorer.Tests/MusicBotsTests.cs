using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public sealed class MusicBotsTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void TracksFromZvukComeFirstAndTheRestKeepsItsOrder()
    {
        var answer = MusicBots.Parse(Json("""
            {"@type":"inlineQueryResults","inline_query_id":"9007199254740993","next_offset":"50","results":[
              {"@type":"inlineQueryResultAudio","id":"dzr_1","audio":{"title":"One","performer":"A","duration":61}},
              {"@type":"inlineQueryResultPhoto","id":"p","title":"Реклама"},
              {"@type":"inlineQueryResultArticle","id":"2","title":"Two","description":"B • Звук"},
              {"@type":"inlineQueryResultAudio","id":"zvuk_3","audio":{"title":"","performer":"","file_name":"Three.mp3","duration":5}}]}
            """));

        Assert.Equal(["Two", "Three", "One"], answer.Tracks.Select(t => t.Title));
        Assert.Equal(["Звук", "Звук", ""], answer.Tracks.Select(t => t.Source));
        Assert.Equal(new BotTrack(9007199254740993, "dzr_1", "One", "A", 61, ""), answer.Tracks[2]);
        Assert.Equal("50", answer.Offset);
        Assert.Null(answer.Wish);
    }

    [Fact]
    public void ASongAboutSoundIsNotFromZvuk()
    {
        var answer = MusicBots.Parse(Json("""{"results":[{"@type":"inlineQueryResultAudio","id":"1","audio":{"title":"Звук","performer":"Звуки Му"}}]}"""));
        Assert.Equal("", Assert.Single(answer.Tracks).Source);
    }

    [Theory]
    [InlineData("https://zvuk.com/track/1", "Звук")]
    [InlineData("из Звук", "Звук")]
    [InlineData("Звуки природы", "")]
    [InlineData("music.yandex.ru", "Яндекс Музыка")]
    [InlineData("VK", "VK Музыка")]
    [InlineData("vkus", "")]
    public void TheServiceIsRecognised(string text, string expected) => Assert.Equal(expected, MusicBots.SourceOf(text));

    [Fact]
    public void TheBotMayAskToBeStarted()
    {
        var answer = MusicBots.Parse(Json("""{"results":[],"button":{"text":"Войдите","type":{"@type":"inlineQueryResultsButtonTypeStartBot","parameter":"login"}}}"""));
        Assert.Empty(answer.Tracks);
        Assert.Equal(("Войдите", "login"), answer.Wish);
        Assert.Empty(MusicBots.Parse(Json("{}")).Tracks);
    }

    [Theory]
    [InlineData("""{"content":{"@type":"messageAudio"}}""", true)]
    [InlineData("""{"content":{"@type":"messageDocument"}}""", true)]
    [InlineData("""{"content":{"@type":"messageText"}}""", false)]
    [InlineData("""{}""", false)]
    public void AStubIsNotATrack(string message, bool expected) => Assert.Equal(expected, MusicBots.IsTrack(Json(message)));

    [Fact]
    public void OnlyAnInlineBotCanSearch()
    {
        Assert.Equal(7, MusicBots.ReadBotId(Json("""{"type":{"@type":"chatTypePrivate","user_id":7}}""")));
        Assert.Equal(0, MusicBots.ReadBotId(Json("""{"@type":"error","code":400}""")));
        Assert.True(MusicBots.IsInline(Json("""{"type":{"@type":"userTypeBot","is_inline":true}}""")));
        Assert.False(MusicBots.IsInline(Json("""{"type":{"@type":"userTypeBot","is_inline":false}}""")));
        Assert.False(MusicBots.IsInline(Json("""{"type":{"@type":"userTypeRegular"}}""")));
    }
}
