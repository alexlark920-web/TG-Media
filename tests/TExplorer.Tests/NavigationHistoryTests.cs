using Xunit;

namespace TExplorer.Tests;

public class NavigationHistoryTests
{
    private static readonly NavLocation Folder = new(NavKind.Folder, FolderId: 2);
    private static readonly NavLocation ChatInFolder = new(NavKind.Chat, FolderId: 2, ChatId: 10);
    private static readonly NavLocation Search = new(NavKind.GlobalSearch);

    private static NavigationHistory Visited(params NavLocation[] locations)
    {
        var history = new NavigationHistory(NavLocation.Home);
        foreach (var location in locations)
            history.Push(location);
        return history;
    }

    private static bool Any(NavLocation _) => true;

    [Fact]
    public void BackAndForwardFollowTheVisitedOrder()
    {
        var history = Visited(Folder, ChatInFolder);

        Assert.Equal(Folder, history.Back(Any));
        Assert.Equal(NavLocation.Home, history.Back(Any));
        Assert.False(history.CanGoBack);
        Assert.Null(history.Back(Any));
        Assert.Equal(Folder, history.Forward(Any));
        Assert.Equal(ChatInFolder, history.Forward(Any));
        Assert.False(history.CanGoForward);
        Assert.Null(history.Forward(Any));
        Assert.Equal(ChatInFolder, history.Current);
    }

    [Fact]
    public void OpeningAPlaceAfterBackDropsForward()
    {
        var history = Visited(Folder, ChatInFolder);
        history.Back(Any);
        history.Push(Search);

        Assert.False(history.CanGoForward);
        Assert.Equal(Folder, history.Back(Any));
    }

    [Fact]
    public void OpeningTheSamePlaceAgainKeepsForward()
    {
        var history = Visited(Folder, ChatInFolder);
        history.Back(Any);
        history.Push(Folder with { });

        Assert.True(history.CanGoForward);
    }

    [Fact]
    public void ReplaceDoesNotAddAnEntry()
    {
        var history = Visited(Folder);
        history.Replace(Search);

        Assert.Equal(Search, history.Current);
        Assert.Equal(NavLocation.Home, history.Back(Any));
    }

    [Fact]
    public void MissingPlacesAreSkipped()
    {
        var history = Visited(Folder, ChatInFolder);

        Assert.Equal(NavLocation.Home, history.Back(l => l.Kind != NavKind.Folder));
        Assert.Null(history.Forward(_ => false));
        Assert.Equal(NavLocation.Home, history.Current);
    }

    [Fact]
    public void ResetForgetsEverything()
    {
        var history = Visited(Folder, ChatInFolder);
        history.Reset(new NavLocation(NavKind.Settings));

        Assert.False(history.CanGoBack || history.CanGoForward);
        Assert.Equal(NavKind.Settings, history.Current.Kind);
    }

    [Fact]
    public void OldEntriesAreDroppedAtTheLimit()
    {
        var history = new NavigationHistory(NavLocation.Home);
        for (var i = 1; i <= NavigationHistory.Limit + 5; i++)
            history.Push(new NavLocation(NavKind.Chat, ChatId: i));

        var steps = 0;
        while (history.Back(Any) is not null)
            steps++;
        Assert.Equal(NavigationHistory.Limit - 1, steps);
        Assert.Equal(6, history.Current.ChatId);
    }

    [Fact]
    public void UpLeadsToWhereTheChatWasOpenedFrom()
    {
        var topic = ChatInFolder with { Kind = NavKind.Topic, TopicId = 3 };

        Assert.Equal(new[] { NavLocation.Home, Folder, ChatInFolder, topic }, topic.Path);
        Assert.Equal(NavKind.Archive, new NavLocation(NavKind.Chat, ChatId: 10, FromArchive: true).Parent!.Kind);
        Assert.Equal(NavLocation.Home, new NavLocation(NavKind.Chat, ChatId: 10).Parent);
        Assert.Equal(NavLocation.Home, Search.Parent);
        Assert.Equal(NavLocation.Home, new NavLocation(NavKind.Settings).Parent);
        Assert.Null(NavLocation.Home.Parent);
    }

    [Fact]
    public void ANewRequestCancelsThePreviousOne()
    {
        var requests = new LatestRequest(CancellationToken.None);
        var first = requests.Begin();
        var second = requests.Begin();

        Assert.True(first.IsCancellationRequested);
        Assert.False(second.IsCancellationRequested);
    }

    [Fact]
    public void LeavingThePageCancelsItsRequest()
    {
        using var page = new CancellationTokenSource();
        var request = new LatestRequest(page.Token).Begin();
        page.Cancel();

        Assert.True(request.IsCancellationRequested);
    }

    [Fact]
    public void EveryVisitRemembersItsOwnView()
    {
        var chat = new NavLocation(NavKind.Chat, ChatId: 5);
        var history = new NavigationHistory(NavLocation.Home) { State = new PageState("дом") };
        history.Push(chat);
        Assert.Null(history.State);
        history.State = new PageState("песня", WasSearched: true, Count: 120);
        history.Push(NavLocation.Home);
        history.State = new PageState("второй раз");

        Assert.Equal(chat, history.Back(_ => true));
        Assert.Equal("песня", history.State!.Query);
        history.Back(_ => true);
        Assert.Equal("дом", history.State!.Query);
        history.Forward(_ => true);
        history.Push(new NavLocation(NavKind.Archive));
        Assert.False(history.CanGoForward);
        Assert.Null(history.State);
        for (var i = 0; i < NavigationHistory.Limit + 5; i++)
            history.Push(new NavLocation(NavKind.Chat, ChatId: 100 + i));
        Assert.Null(history.State);
    }
}
