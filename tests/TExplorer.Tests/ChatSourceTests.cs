using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public sealed class ChatSourceTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void ChatPhotoIsRead()
    {
        var chat = Json("""{"photo":{"small":{"@type":"file","id":77},"big":{"id":78},"minithumbnail":{"data":"AAAA"}}}""");
        Assert.Equal((77, "AAAA"), TdlibChatApi.ReadPhoto(chat));
        Assert.Equal((77, null), TdlibChatApi.ReadPhoto(Json("""{"photo":{"small":{"id":77},"minithumbnail":null}}""")));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"photo":null}""")]
    [InlineData("""{"photo":{"small":null}}""")]
    public void ChatWithoutPhotoHasNoFile(string chat) => Assert.Equal((0, null), TdlibChatApi.ReadPhoto(Json(chat)));

    [Theory]
    [InlineData("""{"type":{"@type":"userTypeBot"}}""", true)]
    [InlineData("""{"type":{"@type":"userTypeRegular"}}""", false)]
    [InlineData("""{"@type":"error","code":404}""", false)]
    public void BotsAreToldFromPeople(string user, bool expected) => Assert.Equal(expected, TdlibChatApi.IsBot(Json(user)));

    [Theory]
    [InlineData(true, """{"@type":"chatMemberStatusCreator"}""", true)]
    [InlineData(true, """{"@type":"chatMemberStatusAdministrator","rights":{"can_post_messages":true}}""", true)]
    [InlineData(true, """{"@type":"chatMemberStatusAdministrator","rights":{"can_post_messages":false}}""", false)]
    [InlineData(true, """{"@type":"chatMemberStatusMember"}""", false)]
    [InlineData(false, """{"@type":"chatMemberStatusMember"}""", true)]
    [InlineData(false, """{"@type":"chatMemberStatusLeft"}""", false)]
    [InlineData(false, """{"@type":"chatMemberStatusBanned"}""", false)]
    public void OnlyChatsOneCanPostToAreRecipients(bool channel, string status, bool expected) =>
        Assert.Equal(expected, TdlibChatApi.CanPost(Json($$"""{"is_channel":{{(channel ? "true" : "false")}},"status":{{status}}}""")));

    [Theory]
    [InlineData("Проект «Север»", "ПС")]
    [InlineData("анна", "А")]
    [InlineData("🔥 Новости дня 🔥", "НД")]
    [InlineData("🔥", "🔥")]
    [InlineData("  ", "?")]
    [InlineData("Иван Петрович Сидоров", "ИС")]
    public void InitialsAreLetters(string title, string expected) => Assert.Equal(expected, AvatarText.InitialsOf(title));

    [Fact]
    public void InitialsAreReadableAndColorsStable()
    {
        Assert.All(AvatarText.Colors, c => Assert.True(ColorThemes.Contrast(0xFFFFFF, c) >= 4.5, $"{c:X6}: {ColorThemes.Contrast(0xFFFFFF, c):0.00}"));
        Assert.Equal(AvatarText.ColorOf(-1001234567890), AvatarText.ColorOf(-1001234567890));
        Assert.Contains(AvatarText.ColorOf(long.MinValue), AvatarText.Colors);
    }

    [Fact]
    public void ForwardedMessagesAreReadAndRefusedOnesCounted()
    {
        var answer = Json("""{"messages":[{"id":5,"chat_id":9,"content":{}},null,{"id":7,"chat_id":9,"content":{}}]}""");
        var (messages, refused) = TdlibMessageApi.ParseForwarded(answer);
        Assert.Equal([5L, 7L], messages.Select(m => m.MessageId));
        Assert.Equal(1, refused);
    }

    [Fact]
    public void WordsThatStartWithTheTextComeFirst()
    {
        string[] chats = ["Избранное", "Анна Смирнова", "Проект «Анналы»", "Другой"];
        Assert.Equal(["Анна Смирнова", "Проект «Анналы»", "Избранное"], ChatSearch.Find(chats, c => c, " анн "));
        Assert.Equal(chats, ChatSearch.Find(chats, c => c, ""));
        Assert.Empty(ChatSearch.Find(chats, c => c, "нет"));
    }

    [Fact]
    public void ForwardedIdsAreSortedInPartsOfAHundred()
    {
        var parts = TdlibMessageApi.PartsToForward(Enumerable.Range(1, 150).Select(i => (long)i).Reverse().Append(3)).ToList();
        Assert.Equal([100, 50], parts.Select(p => p.Length));
        Assert.Equal(Enumerable.Range(1, 150).Select(i => (long)i), parts.SelectMany(p => p));
    }

    [Theory]
    [InlineData(true, false, ForwardRights.Forward)]
    [InlineData(false, true, ForwardRights.Copy)]
    [InlineData(false, false, ForwardRights.None)]
    public void ForwardRightsAreRead(bool forward, bool copy, object expected)
    {
        var properties = Json($$"""{"can_be_forwarded":{{(forward ? "true" : "false")}},"can_be_copied":{{(copy ? "true" : "false")}}}""");
        Assert.Equal((ForwardRights)expected, TdlibMessageApi.ParseForwardRights(properties));
    }
}
