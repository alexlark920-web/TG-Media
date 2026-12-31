namespace TExplorer;

internal enum RepeatMode
{
    Off,
    All,
    One
}

/// <summary>
/// The order in which tracks are played. Shuffling is a real permutation: every track is played once
/// before any is repeated, and "previous" returns to what was actually heard.
/// </summary>
internal sealed class PlayQueue<T, TKey>(Func<T, TKey> keyOf, Random? random = null) where TKey : notnull
{
    private readonly Random _random = random ?? Random.Shared;
    private List<int> _order = [];
    private int _position = -1;

    public IReadOnlyList<T> Items { get; private set; } = [];
    public RepeatMode Repeat { get; set; } = RepeatMode.All;
    public bool Shuffle { get; private set; }

    /// <summary>Index in <see cref="Items"/>, or -1 when nothing is chosen.</summary>
    public int CurrentIndex => _position < 0 ? -1 : _order[_position];
    public T? Current => _position < 0 ? default : Items[_order[_position]];

    /// <summary>How many tracks are left before the end or a new round.</summary>
    public int Remaining => _position < 0 ? 0 : _order.Count - _position - 1;

    public void Start(IReadOnlyList<T> items, int index)
    {
        Items = items;
        BuildOrder(index);
    }

    public void Clear() => Start([], -1);

    /// <summary>A track chosen by the user. The rest of a shuffled queue is still played after it.</summary>
    public void MoveTo(int index)
    {
        if (index < 0 || index >= Items.Count || index == CurrentIndex)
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
    /// <returns>Index of the next track, or -1 at the end of the queue. The queue itself does not move.</returns>
    public int PeekNext(bool ended = false)
    {
        if (_position < 0)
            return -1;
        if (ended && Repeat == RepeatMode.One)
            return CurrentIndex;
        if (_position + 1 < _order.Count)
            return _order[_position + 1];
        return Repeat == RepeatMode.Off ? -1 : _order[0];
    }

    public int PeekPrevious()
    {
        if (_position < 0)
            return -1;
        if (_position > 0)
            return _order[_position - 1];
        return Repeat == RepeatMode.Off ? -1 : _order[^1];
    }

    /// <summary>Moves on and returns the new index, or -1 at the end of the queue.</summary>
    public int Next(bool ended = false)
    {
        var next = PeekNext(ended);
        if (next < 0 || next == CurrentIndex)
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
        if (previous >= 0)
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
