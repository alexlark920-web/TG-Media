namespace TExplorer;

internal enum RepeatMode
{
    Off,
    All,
    One
}

/// <summary>
/// The order in which tracks are played. Shuffling is a real permutation: every track is played once
/// before any is repeated, and "previous" returns to what was actually heard. Tracks the user has asked for
/// come before the rest; they may be from anywhere, and the list goes on after them where it was left.
/// </summary>
internal sealed class PlayQueue<T, TKey>(Func<T, TKey> keyOf, Random? random = null) where TKey : notnull
{
    private readonly Random _random = random ?? Random.Shared;
    private List<int> _order = [];
    private int _position = -1;
    private readonly List<T> _wanted = [];
    private (bool IsOn, T? Track) _guest; // The asked-for track that plays now. The position stays at the track before it.

    public IReadOnlyList<T> Items { get; private set; } = [];
    public RepeatMode Repeat { get; set; } = RepeatMode.All;
    public bool Shuffle { get; private set; }

    /// <summary>What the user has asked for, in this order.</summary>
    public IReadOnlyList<T> Wanted => _wanted;

    /// <summary>The track that plays was asked for, it is not the one at <see cref="CurrentIndex"/>.</summary>
    public bool IsGuest => _guest.IsOn;

    /// <summary>Index in <see cref="Items"/>, or -1 when nothing is chosen.</summary>
    public int CurrentIndex => _position < 0 ? -1 : _order[_position];
    public T? Current => _guest.IsOn ? _guest.Track : _position < 0 ? default : Items[_order[_position]];

    /// <summary>How many tracks are left before the end or a new round.</summary>
    public int Remaining => _position < 0 ? 0 : _order.Count - _position - 1;

    /// <summary>What was asked for stays: it comes after the first track of the new list.</summary>
    public void Start(IReadOnlyList<T> items, int index)
    {
        _guest = default;
        Items = items;
        BuildOrder(index);
    }

    /// <summary>Goes on with a queue from an earlier session: the tracks are already in the order of playing.</summary>
    public void Restore(IReadOnlyList<T> items, int index, bool shuffle, IEnumerable<T> wanted)
    {
        Shuffle = false;
        Start(items, index);
        Shuffle = shuffle;
        _wanted.Clear();
        _wanted.AddRange(wanted);
    }

    public void Clear()
    {
        _wanted.Clear();
        Start([], -1);
    }

    /// <summary>Tracks around the current one in the order of playing.</summary>
    public (List<T> Tracks, int Index) Around(int before, int after)
    {
        if (_position < 0)
            return ([], -1);
        var first = Math.Max(0, _position - before);
        var tracks = _order.Skip(first).Take(_position - first + 1 + after).Select(i => Items[i]).ToList();
        var index = _position - first;
        if (_guest.IsOn)
            tracks.Insert(++index, _guest.Track!);
        return (tracks, index);
    }

    /// <summary>What comes after the asked-for tracks, with the places in <see cref="Items"/>.</summary>
    public List<(T Track, int Index)> Upcoming(int count) =>
        _position < 0 ? [] : _order.Skip(_position + 1).Take(count).Select(i => (Items[i], i)).ToList();

    /// <param name="isNext">Before the others that were asked for, not after them.</param>
    public void Want(IReadOnlyList<T> tracks, bool isNext)
    {
        var keys = tracks.Select(keyOf).ToHashSet();
        _wanted.RemoveAll(w => keys.Contains(keyOf(w)));
        _wanted.InsertRange(isNext ? 0 : _wanted.Count, tracks);
    }

    public void ClearWanted() => _wanted.Clear();

    public void Unwant(TKey key) => _wanted.RemoveAll(w => keyOf(w).Equals(key));

    /// <summary>Plays an asked-for track at once; the others stay.</summary>
    public void MoveToWanted(TKey key)
    {
        var index = _wanted.FindIndex(w => keyOf(w).Equals(key));
        if (index < 0)
            return;
        _guest = (true, _wanted[index]);
        _wanted.RemoveAt(index);
    }

    /// <summary>A track chosen by the user. The rest of a shuffled queue is still played after it.</summary>
    public void MoveTo(int index)
    {
        if (index < 0 || index >= Items.Count)
            return;
        _guest = default;
        if (index == CurrentIndex)
            return;
        if (!Shuffle)
        {
            _position = index;
            return;
        }
        var from = _order.IndexOf(index);
        _order.RemoveAt(from);
        if (from < _position)
            _position--;
        _order.Insert(++_position, index);
    }

    public void SetShuffle(bool shuffle)
    {
        if (Shuffle == shuffle)
            return;
        Shuffle = shuffle;
        BuildOrder(CurrentIndex);
    }

    /// <param name="ended">The track has ended by itself, so "repeat one" plays it again.</param>
    /// <returns>Index of the next track of the list, or -1 at its end. The queue itself does not move.</returns>
    public int PeekNext(bool ended = false)
    {
        if (_position < 0)
            return -1;
        if (ended && Repeat == RepeatMode.One && !_guest.IsOn)
            return CurrentIndex;
        if (_position + 1 < _order.Count)
            return _order[_position + 1];
        return Repeat == RepeatMode.Off ? -1 : _order[0];
    }

    public int PeekPrevious()
    {
        if (_position < 0)
            return -1;
        if (_guest.IsOn)
            return CurrentIndex;
        if (_position > 0)
            return _order[_position - 1];
        return Repeat == RepeatMode.Off ? -1 : _order[^1];
    }

    /// <summary>The next track, whether it was asked for or comes from the list.</summary>
    public (bool Exists, T? Track) NextTrack => _wanted.Count > 0 ? (true, _wanted[0]) : PeekNext() is >= 0 and var next ? (true, Items[next]) : (false, default);

    /// <summary>Moves on and returns the new index, or -1 at the end of the queue. For an asked-for track the index stays.</summary>
    public int Next(bool ended = false)
    {
        if (ended && Repeat == RepeatMode.One)
            return CurrentIndex;
        if (_wanted.Count > 0 && _position >= 0)
        {
            MoveToWanted(keyOf(_wanted[0]));
            return CurrentIndex;
        }
        var next = PeekNext(ended);
        if (next < 0)
            return next;
        _guest = default;
        if (next == CurrentIndex)
            return next;
        if (_position + 1 < _order.Count)
            _position++;
        else if (Shuffle)
            ShuffleAgain();
        else
            _position = 0;
        return CurrentIndex;
    }

    public int Previous()
    {
        var previous = PeekPrevious();
        if (_guest.IsOn)
            _guest = default;
        else if (previous >= 0)
            _position = _position > 0 ? _position - 1 : _order.Count - 1;
        return previous;
    }

    /// <summary>
    /// The same playlist with tracks added, removed or sorted. The current track stays current;
    /// when it is no longer in the list, nothing changes.
    /// </summary>
    public bool Update(IReadOnlyList<T> items)
    {
        if (_position < 0)
            return false;
        var indexes = new Dictionary<TKey, int>(items.Count);
        for (var i = 0; i < items.Count; i++)
            indexes[keyOf(items[i])] = i;
        if (!indexes.TryGetValue(keyOf(Items[CurrentIndex]), out var current))
            return false;

        if (Shuffle)
        {
            var order = _order.Select(i => keyOf(Items[i])).Where(indexes.ContainsKey).Select(k => indexes[k]).ToList();
            var known = order.ToHashSet();
            _position = order.IndexOf(current);
            foreach (var added in indexes.Values.Where(i => !known.Contains(i)))
                order.Insert(_random.Next(_position + 1, order.Count + 1), added);
            _order = order;
            Items = items;
        }
        else
        {
            Items = items;
            BuildOrder(current);
        }
        return true;
    }

    private void BuildOrder(int current)
    {
        _order = Enumerable.Range(0, Items.Count).ToList();
        _position = current >= 0 && current < Items.Count ? current : -1;
        if (!Shuffle || _position < 0)
            return;
        _order.RemoveAt(current);
        Mix(_order);
        _order.Insert(0, current);
        _position = 0;
    }

    // A new round must not begin with the track that has just been played.
    private void ShuffleAgain()
    {
        var last = CurrentIndex;
        Mix(_order);
        if (_order[0] == last)
            (_order[0], _order[^1]) = (_order[^1], _order[0]);
        _position = 0;
    }

    private void Mix(List<int> order)
    {
        for (var i = order.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
    }
}
