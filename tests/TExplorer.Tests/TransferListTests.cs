using Xunit;

namespace TExplorer.Tests;

public sealed class TransferListTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static Func<Transfer, CancellationToken, Task<TransferResult>> Until(TaskCompletionSource gate, string text = "ok") =>
        async (_, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new TransferResult(text);
        };

    [Fact]
    public async Task GroupsAreSentOneAfterAnother()
    {
        var list = new TransferList();
        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        var a = list.Add(TransferKind.Send, "a", Until(first));
        var b = list.Add(TransferKind.Send, "b", Until(second));

        Assert.Equal(TransferState.Running, a.State);
        Assert.Equal(TransferState.Waiting, b.State);
        first.SetResult();
        await a.Completion.WaitAsync(Patience);
        second.SetResult();
        await b.Completion.WaitAsync(Patience);
        Assert.Equal(TransferState.Done, b.State);
    }

    [Fact]
    public async Task CancellingAWaitingGroupDoesNotLetTheNextOneJumpAhead()
    {
        var list = new TransferList();
        var first = new TaskCompletionSource();
        list.Add(TransferKind.Send, "a", Until(first));
        var b = list.Add(TransferKind.Send, "b", (_, _) => throw new InvalidOperationException("must not run"));
        var c = list.Add(TransferKind.Send, "c", (_, _) => Task.FromResult(new TransferResult("c")));

        b.Cancel();
        await b.Completion.WaitAsync(Patience);
        Assert.Equal(TransferState.Cancelled, b.State);
        await Task.Delay(50);
        Assert.Equal(TransferState.Waiting, c.State);

        first.SetResult();
        await c.Completion.WaitAsync(Patience);
        Assert.Equal(TransferState.Done, c.State);
    }

    [Fact]
    public void DownloadsDoNotWaitForSending()
    {
        var list = new TransferList();
        list.Add(TransferKind.Send, "a", Until(new TaskCompletionSource()));

        Assert.Equal(TransferState.Running, list.Add(TransferKind.Download, "b", Until(new TaskCompletionSource())).State);
        Assert.Equal(2, list.ActiveCount);
    }

    [Fact]
    public async Task LateReportsDoNotReplaceTheResult()
    {
        var list = new TransferList();
        var gate = new TaskCompletionSource();
        var transfer = list.Add(TransferKind.Download, "a", Until(gate, "Готово"));
        transfer.Report("половина", 0.5);
        Assert.Equal(("половина", 0.5), (transfer.Text, transfer.Fraction));

        gate.SetResult();
        await transfer.Completion.WaitAsync(Patience);
        transfer.Report("половина", 0.5);
        Assert.Equal("Готово", transfer.Text);
    }

    [Fact]
    public async Task CancelledActionKeepsItsOwnSummary()
    {
        var transfer = new TransferList().Add(TransferKind.Download, "a", async (_, ct) =>
        {
            await Task.WhenAny(Task.Delay(Timeout.Infinite, ct));
            return new TransferResult("Уже сохранено: 2 из 5.");
        });
        transfer.Cancel();
        Assert.True(transfer.IsCancelling);
        await transfer.Completion.WaitAsync(Patience);

        Assert.Equal((TransferState.Cancelled, "Уже сохранено: 2 из 5."), (transfer.State, transfer.Text));
    }

    [Fact]
    public async Task AnyFailureBecomesAProblemAndTheQueueGoesOn()
    {
        var list = new TransferList();
        var a = list.Add(TransferKind.Send, "a", (_, _) => throw new IOException("диск полон"));
        var b = list.Add(TransferKind.Send, "b", (_, _) => throw new NullReferenceException("internal"));
        await b.Completion.WaitAsync(Patience);

        Assert.Equal((TransferState.Problem, "Не получилось: диск полон"), (a.State, a.Text));
        Assert.Equal((TransferState.Problem, "Не получилось."), (b.State, b.Text));
    }

    [Fact]
    public async Task QuickActionsLeaveATraceOnlyWhenTheyFail()
    {
        var list = new TransferList();
        await list.Add(TransferKind.Download, "a", (_, _) => Task.FromResult(new TransferResult("ok")), keep: false).Completion.WaitAsync(Patience);
        Assert.Empty(list.Items);

        await list.Add(TransferKind.Download, "b", (_, _) => throw new IOException("x"), keep: false).Completion.WaitAsync(Patience);
        Assert.Single(list.Items);
    }

    [Fact]
    public async Task ActiveIsShownFirstThenTheProblem()
    {
        var list = new TransferList();
        Assert.Null(list.Featured);
        var gate = new TaskCompletionSource();
        var active = list.Add(TransferKind.Download, "active", Until(gate));
        var problem = list.Add(TransferKind.Download, "problem", (_, _) => throw new IOException("x"));
        await problem.Completion.WaitAsync(Patience);
        list.Add(TransferKind.Download, "done", (_, _) => Task.FromResult(new TransferResult("ok")));

        Assert.Same(active, list.Featured);
        gate.SetResult();
        await active.Completion.WaitAsync(Patience);
        Assert.Same(problem, list.Featured);
    }

    [Fact]
    public void TheRunningGroupIsShownNotTheNewerWaitingOne()
    {
        var list = new TransferList();
        var running = list.Add(TransferKind.Send, "a", Until(new TaskCompletionSource()));
        list.Add(TransferKind.Send, "b", Until(new TaskCompletionSource()));

        Assert.Same(running, list.Featured);
    }

    [Fact]
    public async Task OnlyFinishedEntriesCanBeRemoved()
    {
        var list = new TransferList();
        var active = list.Add(TransferKind.Download, "a", Until(new TaskCompletionSource()));
        await list.Add(TransferKind.Download, "b", (_, _) => Task.FromResult(new TransferResult("ok"))).Completion.WaitAsync(Patience);

        list.Remove(active);
        list.RemoveFinished();
        Assert.Equal([active], list.Items);

        await list.CancelAllAsync(Patience);
        Assert.Equal(TransferState.Cancelled, active.State);
    }
}

public sealed class FileSortingTests
{
    private sealed record File(string Name, long Size = 0, int Day = 1, string Kind = "Документ") : ISortableFile
    {
        public DateTimeOffset Date => new(2026, 1, Day, 0, 0, 0, TimeSpan.Zero);
    }

    private static string[] Names(SortOption sort, params File[] files) => FileSorting.Sort(files, sort).Select(f => f.Name).ToArray();

    [Fact]
    public void NumbersInNamesAreComparedAsNumbers()
    {
        File[] files = [new("Смета 10"), new("смета 9"), new("Акт"), new("Смета 100")];

        Assert.Equal(["Акт", "смета 9", "Смета 10", "Смета 100"], Names(SortOption.NameAsc, files));
        Assert.Equal(["Смета 100", "Смета 10", "смета 9", "Акт"], Names(SortOption.NameDesc, files));
    }

    [Fact]
    public void SortsBySizeDateAndKind()
    {
        File[] files = [new("a", 5, 2, "Фото"), new("b", 9, 1), new("c", 1, 3)];

        Assert.Equal(["b", "a", "c"], Names(SortOption.SizeDesc, files));
        Assert.Equal(["c", "a", "b"], Names(SortOption.SizeAsc, files));
        Assert.Equal(["c", "a", "b"], Names(SortOption.DateDesc, files));
        Assert.Equal(["b", "a", "c"], Names(SortOption.DateAsc, files));
        Assert.Equal(["c", "b", "a"], Names(SortOption.KindAsc, files));
    }

    [Fact]
    public void OnlyTheNewestFirstOrderWorksPageByPage() => Assert.Equal(
        [SortOption.DateDesc], Enum.GetValues<SortOption>().Where(s => !FileSorting.NeedsWholeChat(s)));
}
