using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public sealed class MusicBotsTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, BotRecord> Nothing = [];

    private static BotTrack Track(string title, string source, string format, int seconds) => new(1, title + source + format, title, "", seconds, source, format);

    [Fact]
    public void AnAnswerOfMurglarIsRead()
    {
        var answer = MusicBots.Parse(Json("""
            {"@type":"inlineQueryResults","inline_query_id":"9007199254740993","next_offset":"50","results":[
              {"@type":"inlineQueryResultAudio","id":"sz_1_mp3_320","audio":{"title":"","performer":"","file_name":"placeholder.mp3","duration":0}},
              {"@type":"inlineQueryResultAudio","id":"sz_2_mp3_320","audio":{"title":"Queen - Bohemian Rhapsody","performer":"5:55 - Zvuk - MP3 320","file_name":"placeholder.mp3","duration":355}},
              {"@type":"inlineQueryResultAudio","id":"ytm_3_m4a_256","audio":{"title":"A","performer":"1:05:55 - YouTube Music - AAC 256","duration":3955}},
              {"@type":"inlineQueryResultAudio","id":"ynd_4_mp3_320","audio":{"title":"B","performer":"5:55 - Yandex Music - MP3 320 kbps","duration":355}},
              {"@type":"inlineQueryResultAudio","id":"vk_5","audio":{"title":"C","performer":"5:55 - Vkontakte - MP3","duration":355}},
              {"@type":"inlineQueryResultPhoto","id":"p","title":"Реклама"},
              {"@type":"inlineQueryResultAudio","id":"zvuk_6","audio":{"title":"","performer":"","file_name":"Three.mp3","duration":5}}]}
            """));

        Assert.Equal(["Звук MP3 320", "YouTube Music AAC 256", "Яндекс Музыка MP3 320", "VK Музыка MP3", "Звук"], answer.Tracks.Select(t => t.Kind));
        Assert.Equal(new BotTrack(9007199254740993, "sz_2_mp3_320", "Queen - Bohemian Rhapsody", "", 355, "Звук", "MP3 320"), answer.Tracks[0]);
        Assert.Equal("Three", answer.Tracks[^1].Title);
        Assert.Equal("50", answer.Offset);
        Assert.Null(answer.Wish);
    }

    // What the bot really found on 31.12.2026.
    private static readonly BotTrack[] Rhapsody =
    [
        Track("Queen - Bohemian Rhapsody (Mannheim 1986 (HQ 2025 Remastered))", "VK Музыка", "MP3", 331),
        Track("Queen - Bohemian Rhapsody (A Night At The Opera)", "YouTube Music", "AAC 256", 355),
        Track("Queen - Bohemian Rhapsody", "YouTube Music", "AAC 128", 360),
        Track("Queen - Bohemian Rhapsody (1975)", "VK Музыка", "MP3", 351),
        Track("Unrisen Queen - Bohemian Rhapsody (Unrisen Queen)", "Яндекс Музыка", "MP3 320", 308),
        Track("Queen - Bohemian Rhapsody (Remastered 2011) (The Platinum Collection)", "Звук", "MP3 320", 355),
        Track("Queen - Bohemian Rhapsody (Live Aid)", "Звук", "MP3 320", 147),
        Track("Queen - Bohemian Rhapsody (Remastered 2011)", "Яндекс Музыка", "MP3 320", 355)
    ];

    private static List<string> Kinds(IReadOnlyDictionary<string, BotRecord> records, DateTimeOffset now) =>
        MusicBots.Order(Rhapsody, "queen bohemian rhapsody", records, now).Select(t => $"{t.Kind} {t.DurationSeconds}").ToList();

    [Fact]
    public void ZvukIsFirstUntilItStopsWorking()
    {
        Assert.Equal(["Звук MP3 320 355", "VK Музыка MP3 351", "YouTube Music AAC 128 360"], Kinds(Nothing, Now).Take(3));

        var records = new Dictionary<string, BotRecord>();
        records["Звук MP3 320"] = MusicBots.Note(null, isLoaded: false, Now);
        Assert.Equal(["VK Музыка MP3 351", "YouTube Music AAC 128 360", "Звук MP3 320 355"], Kinds(records, Now).Take(3));

        // After some days without trying it gets another chance, and success brings it back at once.
        Assert.Equal("Звук MP3 320 355", Kinds(records, Now.AddDays(6))[0]);
        for (var i = 0; i < 3; i++)
            records["Звук MP3 320"] = MusicBots.Note(records["Звук MP3 320"], isLoaded: true, Now.AddDays(2));
        Assert.Equal("Звук MP3 320 355", Kinds(records, Now.AddDays(2))[0]);
    }

    [Fact]
    public void OtherVersionsStayBelowTheSongEvenFromAGoodService()
    {
        var kinds = Kinds(Nothing, Now);
        Assert.Equal(["Звук MP3 320 147", "Яндекс Музыка MP3 320 308"], kinds.TakeLast(2)); // A concert and another band.
        Assert.Equal("VK Музыка MP3 331", kinds[^3]); // The title says nothing, but the length is not the usual one.

        var live = MusicBots.Order(Rhapsody, "Queen Bohemian Rhapsody live", Nothing, Now);
        Assert.Equal(147, live[0].DurationSeconds);

        BotTrack[] kino = [Track("Галантный - КИНО - Группа крови (минус)", "YouTube Music", "AAC 128", 244), Track("Кино - Группа крови (Группа крови)", "Звук", "MP3 320", 284)];
        var down = new Dictionary<string, BotRecord> { ["Звук MP3 320"] = new(0, 5, Now) };
        Assert.Equal(284, MusicBots.Order(kino, "кино группа крови", down, Now)[0].DurationSeconds);
        Assert.True(MusicBots.IsDoubtful(MusicBots.Chance(kino[1], down, Now)));
    }

    [Fact]
    public void WithOnlyAPerformerTheChanceDecides() =>
        Assert.Equal("Звук", MusicBots.Order(Rhapsody, "queen", Nothing, Now)[0].Source);

    [Theory]
    [InlineData("""{"@type":"messageAudio","audio":{"file_name":"placeholder.mp3"},"caption":{"text":""}}""", "")]
    [InlineData("""{"@type":"messageAudio","audio":{"file_name":"Queen - Bohemian Rhapsody.mp3"},"caption":{"text":"https://vk.ru/audio1"}}""", null)]
    [InlineData("""{"@type":"messageAudio","audio":{"file_name":"placeholder.mp3"},"caption":{"text":"Сорри, произошла ошибка: YouTube Premium required!"}}""", "у бота нет платной подписки на этот сервис")]
    [InlineData("""{"@type":"messageDocument","document":{}}""", null)]
    public void TheReasonOfAStubIsRead(string content, string? expected) => Assert.Equal(expected, MusicBots.StubProblem(Json(content)));

    [Theory]
    [InlineData("Сорри, произошла ошибка: Socket timeout has expired [url=https://cdn.example/x?X-Amz-Signature=secret, socket_timeout=5000] ms", "сервис не ответил боту вовремя")]
    [InlineData("Сорри, произошла ошибка: Трек удалён https://example.com/a?sign=1", "бот пишет: Трек удалён")]
    [InlineData("Сорри, произошла ошибка: ", "бот не назвал причину")]
    public void TechnicalPartsAreNotShown(string text, string expected) => Assert.Equal(expected, MusicBots.DescribeProblem(text));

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
    [InlineData("YouTube Music", "YouTube Music")]
    [InlineData("youtu.be/1", "YouTube")]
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
    [InlineData("""{"content":{"@type":"messageAudio","audio":{"file_name":"placeholder.mp3"}}}""", false)]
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
