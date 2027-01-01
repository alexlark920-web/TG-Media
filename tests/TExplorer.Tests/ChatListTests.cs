using TExplorer;
using Xunit;

public class ChatListTests
{
    private static readonly TelegramChat Saved = new(1, "Saved", ChatCategory.SavedMessages, IsSavedMessages: true), News = new(2, "News", ChatCategory.Channel),
        Bot = new(3, "Bot", ChatCategory.PrivateOrBot, IsBot: true), Anna = new(4, "Anna", ChatCategory.PrivateOrBot), Old = new(5, "Old news", ChatCategory.Channel);

    private static readonly TelegramSourceTree Tree = new([Saved, News, Bot, Anna], [Old], [new TelegramChatFolder(7, "Work", "", [4, 1, 2, 4, 99])],
        new[] { Saved, News, Bot, Anna, Old }.ToDictionary(c => c.Id));

    private static long[] Ids(string id) => ChatLists.Pick(Tree, id, 1).Select(c => c.Id).ToArray();

    [Fact]
    public void EveryChatStandsOnceAndSavedMessagesNever()
    {
        Assert.Equal([2, 3, 4], Ids(ChatLists.All));
        Assert.Equal([2], Ids(ChatLists.Channels));
        Assert.Equal([4, 3], Ids(ChatLists.Private)); // People before bots.
        Assert.Equal([4, 2], Ids(ChatLists.OfFolder(7)));
    }

    [Fact]
    public void KindsWithoutChatsAreNotOffered() =>
        Assert.Equal(["all", "channels", "private", "folder:7"], ChatLists.Available(Tree, 1));

    [Fact]
    public void TheOverviewHasTheSameListsAndTheArchive()
    {
        var (lists, beforeFolders) = ChatLists.Overview(Tree, 1, showsArchive: true);
        Assert.Equal(["all", "channels", "private", "archive", "folder:7"], lists);
        Assert.Equal(4, beforeFolders);
        Assert.Equal([5], Ids(ChatLists.Archive));

        Assert.Equal(ChatLists.Available(Tree, 1), ChatLists.Overview(Tree, 1, showsArchive: false).Lists);
        Assert.Equal(ChatLists.Available(Tree with { ArchiveChats = [] }, 1), ChatLists.Overview(Tree with { ArchiveChats = [] }, 1, showsArchive: true).Lists);
    }

    [Theory]
    [InlineData("folder:7", "folder:7")]
    [InlineData("folder:8", "all")]
    [InlineData("groups", "all")]
    [InlineData(null, "all")]
    public void AListThatIsGoneBecomesAllChats(string? remembered, string shown) =>
        Assert.Equal(shown, ChatLists.Choose(Tree, remembered, 1));

    [Fact]
    public void SearchLooksEverywhereAndPutsTheArchiveLast() =>
        Assert.Equal([2, 5], ChatLists.Find(Tree, "NEWS", 1).Select(c => c.Id));
}
