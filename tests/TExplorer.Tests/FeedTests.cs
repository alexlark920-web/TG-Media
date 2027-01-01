using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public class FeedTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    private static FeedMessage<string> Message(long id, long album = 0, string? file = null, string text = "") =>
        new(id, album, DateTimeOffset.UnixEpoch.AddSeconds(id), "", "", text.Length > 0 ? [new FeedRun(text, FeedStyle.None, null)] : [], "", file);

    [Fact]
    public void AnAlbumIsOnePostInItsOwnOrder()
    {
        var posts = Feed.Posts([Message(9, text: "a"), Message(8, 5, "third"), Message(7, 5, "second"), Message(6, 5, "first", "caption"), Message(5, 4, "x"), Message(4), Message(3)]);

        Assert.Equal([9, 8, 5, 4, 3], posts.Select(p => p.Id));
        Assert.Equal(["first", "second", "third"], posts[1].Files);
        Assert.Equal("caption", posts[1].Text[0].Text);
    }

    [Fact]
    public void PostsOfTwoChatsWithTheSameNumberStayApart()
    {
        var posts = Feed.Posts([Message(9, text: "a") with { ChatId = -1, ChatTitle = "A" }, Message(9, text: "b") with { ChatId = -2, ChatTitle = "B" }]);

        Assert.Equal([(-1, 9), (-2, 9)], posts.Select(p => p.Key));
        Assert.Equal(["A", "B"], posts.Select(p => p.ChatTitle));
    }

    [Fact]
    public void AFoundFileWithoutACaptionIsNotAPost()
    {
        Assert.True(Feed.HasWords(Message(1, text: "a")));
        Assert.True(Feed.HasWords(Message(1, file: "a.pdf", text: "caption")));
        Assert.True(Feed.HasWords(Message(1) with { Note = "Опрос: Да?" }));
        Assert.False(Feed.HasWords(Message(1, file: "a.pdf")));
    }

    [Fact]
    public void AnAlbumCutByAPageKeepsItsId()
    {
        FeedMessage<string>[] page = [Message(8, 5, "b"), Message(7, 5, "a")];
        Assert.Equal(Feed.Posts(page[..1])[0].Id, Feed.Posts(page)[0].Id);
    }

    [Fact]
    public void FormattingMayOverlap()
    {
        var runs = Feed.ReadText(Json("""
            {"text":"Жирный и курсив, сайт","entities":[
              {"offset":0,"length":8,"type":{"@type":"textEntityTypeBold"}},
              {"offset":7,"length":8,"type":{"@type":"textEntityTypeItalic"}},
              {"offset":17,"length":4,"type":{"@type":"textEntityTypeTextUrl","url":"example.com/a"}},
              {"offset":17,"length":4,"type":{"@type":"textEntityTypeBold"}},
              {"offset":19,"length":40,"type":{"@type":"textEntityTypeBold"}}]}
            """));

        Assert.Equal(["Жирный ", "и", " курсив", ", ", "сайт"], runs.Select(r => r.Text));
        Assert.Equal([FeedStyle.Bold, FeedStyle.Bold | FeedStyle.Italic, FeedStyle.Italic, FeedStyle.None, FeedStyle.Bold], runs.Select(r => r.Style));
        Assert.Equal("https://example.com/a", runs[4].Url);
        Assert.Empty(Feed.ReadText(Json("""{"text":""}""")));
    }

    [Theory]
    [InlineData("https://example.com/", "https://example.com/")]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("file:///C:/Windows/System32/calc.exe", null)]
    [InlineData("ms-settings://x", null)]
    [InlineData("tg://resolve?domain=x", null)]
    [InlineData("", null)]
    public void OnlyWebPagesAreOpened(string address, string? expected) => Assert.Equal(expected, Feed.WebAddress(address));

    [Theory]
    [InlineData("""{"@type":"messagePoll","poll":{"question":{"text":"Да?"},"options":[{"text":{"text":"Да"},"vote_percentage":70},{"text":{"text":"Нет"}}]}}""", "Опрос: Да?\n• Да · 70 %\n• Нет")]
    [InlineData("""{"@type":"messageContact","contact":{"first_name":"Анна","last_name":""}}""", "Контакт: Анна")]
    [InlineData("""{"@type":"messageUnsupported"}""", "Это сообщение можно посмотреть только в Telegram.")]
    [InlineData("""{"@type":"messageChatJoinByLink"}""", "")]
    [InlineData("""{"@type":"messagePoll"}""", "Опрос: ")]
    public void OtherMessagesAreDescribed(string content, string expected) => Assert.Equal(expected, Feed.NoteOf(Json(content)));

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    public void RowsOfPicturesFillTheWidth(int count)
    {
        var sizes = Enumerable.Range(0, count).Select(i => i % 3 == 0 ? (800, 1200) : i % 3 == 1 ? (1280, 800) : (0, 0)).ToList();
        var (places, height) = Feed.Arrange(sizes, 600, 4, 560);

        Assert.Equal(count, places.Count);
        foreach (var row in places.GroupBy(p => p.Y))
        {
            Assert.Equal(600, row.Max(p => p.X + p.Width), 3);
            Assert.InRange(row.First().Height, 80, 560);
        }
        Assert.Equal(height, places.Max(p => p.Y + p.Height), 3);
    }

    [Fact]
    public void OnePictureKeepsItsShape()
    {
        var (tall, height) = Feed.Arrange([(1000, 2000)], 600, 4, 560);
        Assert.Equal((280.0, 560.0), (tall[0].Width, height));
        Assert.Equal(320, Feed.Arrange([(100, 100)], 600, 4, 560).Places[0].Width);
        Assert.Equal(600, Feed.Arrange([(1600, 900)], 600, 4, 560).Places[0].Width, 3);
        Assert.Empty(Feed.Arrange([], 600, 4, 560).Places);
    }

    [Fact]
    public void TheSearchOfAllChatsStartsWithPosts()
    {
        Assert.Equal(ChatMode.Feed, ChatModes.OfSearch(null));
        Assert.Equal(ChatMode.Feed, ChatModes.OfSearch(new PageState("word")));
        Assert.Equal(ChatMode.Files, ChatModes.OfSearch(new PageState("word", Mode: ChatMode.Files))); // Back.
    }

    [Fact]
    public void TheFirstModeIsForChatsWithoutAChoice()
    {
        var order = ChatModes.Order(null);
        Assert.Equal([ChatMode.Files, ChatMode.Gallery, ChatMode.Playlist, ChatMode.Feed], order);
        Assert.Equal([ChatMode.Feed, ChatMode.Files, ChatMode.Gallery, ChatMode.Playlist], ChatModes.Order([3, 3, 77, 0]));

        order = ChatModes.Move(order, ChatMode.Feed, 0);
        var chosen = new Dictionary<string, int> { ["1:0"] = 0, ["2:0"] = 99 };
        Assert.Equal(ChatMode.Files, ChatModes.Of(chosen, "1:0", order));
        Assert.Equal(ChatMode.Feed, ChatModes.Of(chosen, "2:0", order));
        Assert.Equal(ChatMode.Feed, ChatModes.Of(chosen, "3:0", order));
        Assert.Equal(ChatMode.Files, ChatModes.Of(chosen, null, order)); // The global search has no modes.
        Assert.Equal([ChatMode.Files, ChatMode.Feed, ChatMode.Gallery, ChatMode.Playlist], ChatModes.Move(order, ChatMode.Files, -1 + 1));
    }
}
