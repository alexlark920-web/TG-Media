namespace TExplorer;

internal enum TransferKind
{
    Download,
    Send,
    Delete
}

internal enum TransferState
{
    Waiting,
    Running,
    Done,
    Problem,
    Cancelled
}

/// <param name="Text">What happened, for the user.</param>
/// <param name="HasProblem">Something did not work, even if the rest did.</param>
/// <param name="Folder">Where the saved files are.</param>
internal sealed record TransferResult(string Text, bool HasProblem = false, string? Folder = null);

/// <summary>One action the user started: a group of files to download, send or delete.</summary>
internal sealed class Transfer
{
    private readonly Action<Transfer> _changed;
    private readonly CancellationTokenSource _cancel = new();

    internal Transfer(TransferKind kind, string title, Action<Transfer> changed)
    {
        Kind = kind;
        Title = title;
        _changed = changed;
    }

    public TransferKind Kind { get; }
    public string Title { get; }
    public TransferState State { get; private set; }
    public string Text { get; private set; } = Tr("Ждёт своей очереди");

    /// <summary>From 0 to 1, or null when it is not known.</summary>
    public double? Fraction { get; private set; }

    public string? Folder { get; private set; }
    public bool IsActive => State is TransferState.Waiting or TransferState.Running;
    public bool IsCancelling => IsActive && _cancel.IsCancellationRequested;

    /// <summary>Completes when the action has ended in any way. Never fails.</summary>
    public Task Completion { get; internal set; } = Task.CompletedTask;

    public void Cancel()
    {
        if (!IsActive || IsCancelling)
            return;
        Text = Tr("Отменяем…");
        _cancel.Cancel();
        _changed(this);
    }

    /// <summary>Late reports, after the end or a cancel, are ignored: they would replace the result.</summary>
    public void Report(string text, double? fraction = null)
    {
        if (State != TransferState.Running || IsCancelling)
            return;
        Text = text;
        Fraction = fraction is { } f ? Math.Clamp(f, 0, 1) : null;
        _changed(this);
    }

    internal async Task RunAsync(Task before, Func<Transfer, CancellationToken, Task<TransferResult>> work)
    {
        TransferState state;
        try
        {
            await before.WaitAsync(_cancel.Token);
            State = TransferState.Running;
            Report(Tr("Начинаем…"));
            var result = await work(this, _cancel.Token);
            Text = result.Text;
            Folder = result.Folder;
            state = _cancel.IsCancellationRequested ? TransferState.Cancelled
                : result.HasProblem ? TransferState.Problem
                : TransferState.Done;
        }
        catch (OperationCanceledException)
        {
            Text = Tr("Отменено.");
            state = TransferState.Cancelled;
        }
        catch (Exception ex)
        {
            Text = ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException
                ? Tr($"Не получилось: {ex.Message}")
                : Tr("Не получилось.");
            state = TransferState.Problem;
        }
        State = state;
        _changed(this);
    }
}

/// <summary>
/// Everything that is going on or has ended, newest first. Does not depend on the open page.
/// Files are sent strictly one group after another, so they appear in the chat in the order they were sent.
/// Used from one thread.
/// </summary>
internal sealed class TransferList
{
    private readonly List<Transfer> _items = [];
    private Task _sends = Task.CompletedTask;
    private Task _all = Task.CompletedTask;

    /// <summary>An entry has appeared or left.</summary>
    public event Action? ListChanged;

    public event Action<Transfer>? TransferChanged;

    public IReadOnlyList<Transfer> Items => _items;
    public int ActiveCount => _items.Count(t => t.IsActive);

    /// <summary>The one worth showing when there is room for one: one that is running, then a waiting one, then a problem.</summary>
    public Transfer? Featured =>
        _items.FirstOrDefault(t => t.State == TransferState.Running) ??
        _items.FirstOrDefault(t => t.State == TransferState.Waiting) ??
        _items.FirstOrDefault(t => t.State == TransferState.Problem) ??
        _items.FirstOrDefault();

    /// <param name="keep">False for quick actions: the entry stays only if there was a problem.</param>
    public Transfer Add(TransferKind kind, string title, Func<Transfer, CancellationToken, Task<TransferResult>> work, bool keep = true)
    {
        var transfer = new Transfer(kind, title, t => TransferChanged?.Invoke(t));
        _items.Insert(0, transfer);
        ListChanged?.Invoke();

        async Task RunAsync()
        {
            await transfer.RunAsync(kind == TransferKind.Send ? _sends : Task.CompletedTask, work);
            if (!keep && transfer.State != TransferState.Problem)
                Remove(transfer);
        }

        transfer.Completion = RunAsync();
        // Not just the last one: a cancelled waiting group ends before the group it was waiting for.
        if (kind == TransferKind.Send)
            _sends = Task.WhenAll(_sends, transfer.Completion);
        _all = Task.WhenAll(_all, transfer.Completion);
        return transfer;
    }

    public void Remove(Transfer transfer)
    {
        if (!transfer.IsActive && _items.Remove(transfer))
            ListChanged?.Invoke();
    }

    public void RemoveFinished()
    {
        if (_items.RemoveAll(t => !t.IsActive) > 0)
            ListChanged?.Invoke();
    }

    /// <summary>Everything is being stopped because the app closes or signs out, not because the user cancelled one action.</summary>
    public bool IsCancellingAll { get; private set; }

    public async Task CancelAllAsync(TimeSpan patience)
    {
        IsCancellingAll = true;
        foreach (var transfer in _items.ToList())
            transfer.Cancel();
        await Task.WhenAny(_all, Task.Delay(patience));
        IsCancellingAll = false;
    }
}
