namespace TExplorer;

internal enum NavKind
{
    Home,
    Settings,
    GlobalSearch,
    Section,
    Chat,
    Topic,
    Radio,
    MyAudio,
    News
}

/// <summary>
/// A place in the app. Holds ids only: names come from the source tree when the place is shown.
/// A chat remembers the section it was opened from, so Up leads back there.
/// </summary>
/// <param name="List">The section, as in <see cref="ChatLists"/>: all chats, a kind of chats, a Telegram folder or the archive.</param>
/// <param name="IsSaved">Saved messages belong to no section.</param>
internal sealed record NavLocation(NavKind Kind, string? List = null, long ChatId = 0, int TopicId = 0, bool IsSaved = false)
{
    public static readonly NavLocation Home = new(NavKind.Home);

    public NavLocation? Parent => Kind switch
    {
        NavKind.Topic => this with { Kind = NavKind.Chat, TopicId = 0 },
        NavKind.Chat when !IsSaved => new(NavKind.Section, List ?? ChatLists.All),
        NavKind.Section => Home,
        _ => null // Radio, search, settings and the like stand on their own.
    };

    /// <summary>From the top down to this place.</summary>
    public IReadOnlyList<NavLocation> Path
    {
        get
        {
            var path = new List<NavLocation>();
            for (var location = this; location is not null; location = location.Parent)
                path.Insert(0, location);
            return path;
        }
    }
}

/// <summary>What a page looked like when it was left, so that Back brings it back.</summary>
/// <param name="WasSearched">The query was sent, not only typed.</param>
/// <param name="Count">How many items had been loaded.</param>
/// <param name="Mode">The category of the search of all chats. Chats keep theirs in the preferences.</param>
/// <param name="Top">The first visible item and how far it was scrolled past the edge. Null: the list was at its top.</param>
internal sealed record PageState(
    string Query,
    bool WasSearched = false,
    int TypeIndex = 0,
    int Count = 0,
    ((long, long, int) Key, double Past)? Top = null,
    (long, long, int)? Selected = null,
    SavedTag? Tag = null,
    ChatMode? Mode = null);

/// <summary>Back and Forward, as in a browser or Explorer.</summary>
internal sealed class NavigationHistory(NavLocation start)
{
    public const int Limit = 100;

    private readonly List<NavLocation> _entries = [start];
    private readonly List<PageState?> _states = [null];
    private int _index;

    public NavLocation Current => _entries[_index];
    /// <summary>Belongs to the visit, not to the place: the same chat may be in the history twice.</summary>
    public PageState? State { get => _states[_index]; set => _states[_index] = value; }
    public bool CanGoBack => _index > 0;
    public bool CanGoForward => _index < _entries.Count - 1;

    public void Push(NavLocation location)
    {
        if (location == Current)
            return;
        _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _states.RemoveRange(_index + 1, _states.Count - _index - 1);
        _entries.Add(location);
        _states.Add(null);
        if (_entries.Count > Limit)
        {
            _entries.RemoveAt(0);
            _states.RemoveAt(0);
        }
        _index = _entries.Count - 1;
    }

    public void Replace(NavLocation location)
    {
        _entries[_index] = location;
        _states[_index] = null;
    }

    public void Reset(NavLocation location)
    {
        _entries.Clear();
        _states.Clear();
        _entries.Add(location);
        _states.Add(null);
        _index = 0;
    }

    /// <summary>Places that no longer exist, such as a deleted folder, are skipped. Null: nowhere to go.</summary>
    public NavLocation? Back(Func<NavLocation, bool> exists) => Move(-1, exists);

    public NavLocation? Forward(Func<NavLocation, bool> exists) => Move(1, exists);

    private NavLocation? Move(int step, Func<NavLocation, bool> exists)
    {
        for (var i = _index + step; i >= 0 && i < _entries.Count; i += step)
        {
            if (_entries[i] == Current || !exists(_entries[i]))
                continue;
            _index = i;
            return Current;
        }
        return null;
    }
}

/// <summary>Only the newest request counts: starting one cancels the previous, whose late answer must be ignored.</summary>
internal sealed class LatestRequest(CancellationToken owner)
{
    private CancellationTokenSource? _source;

    public void Cancel() => _source?.Cancel();

    public CancellationToken Begin()
    {
        _source?.Cancel();
        _source?.Dispose();
        _source = CancellationTokenSource.CreateLinkedTokenSource(owner);
        return _source.Token;
    }
}
