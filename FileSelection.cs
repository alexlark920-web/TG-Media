namespace TExplorer;

/// <summary>
/// Selection rules of a file list: anchor, current item, Ctrl and Shift. Items are identified by key,
/// so the selection survives sorting and loading of further pages.
/// </summary>
internal sealed class FileSelection<TKey> where TKey : struct, IEquatable<TKey>
{
    private IReadOnlyList<TKey> _order = [];
    private Dictionary<TKey, int> _indexes = [];
    private HashSet<TKey> _selected = [];
    private TKey? _anchor;
    private TKey? _current;

    public int Count => _selected.Count;
    public int CurrentIndex => IndexOf(_current);
    public IEnumerable<int> SelectedIndexes => _selected.Select(k => _indexes[k]).Order();

    public bool IsSelected(int index) => IsValid(index) && _selected.Contains(_order[index]);

    /// <summary>Replaces the list. Whatever is no longer in it leaves the selection.</summary>
    public void SetItems(IReadOnlyList<TKey> order)
    {
        _order = order;
        _indexes = new Dictionary<TKey, int>(order.Count);
        for (var i = 0; i < order.Count; i++)
            _indexes[order[i]] = i;
        _selected.RemoveWhere(k => !_indexes.ContainsKey(k));
        if (IndexOf(_anchor) < 0) _anchor = null;
        if (IndexOf(_current) < 0) _current = null;
    }

    /// <summary>A click, or a click-like choice, on one item.</summary>
    public void Click(int index, bool ctrl = false, bool shift = false)
    {
        if (!IsValid(index))
            return;

        if (shift)
        {
            SelectRange(index, keepOthers: ctrl);
            return;
        }

        if (ctrl)
        {
            Toggle(index);
            return;
        }

        _selected = [_order[index]];
        _anchor = _current = _order[index];
    }

    /// <summary>Keyboard movement: Shift extends from the anchor, Ctrl moves without selecting.</summary>
    public void MoveTo(int index, bool ctrl = false, bool shift = false)
    {
        if (!IsValid(index))
            return;
        if (ctrl && !shift)
            _current = _order[index];
        else
            Click(index, ctrl, shift);
    }

    public void Toggle(int index)
    {
        if (!IsValid(index))
            return;
        var key = _order[index];
        if (!_selected.Remove(key))
            _selected.Add(key);
        _anchor = _current = key;
    }

    public void SelectAll()
    {
        _selected = [.. _order];
        if (_current is null && _order.Count > 0)
            _anchor = _current = _order[0];
    }

    public void Clear() => _selected = [];

    /// <summary>Selects exactly these, wherever they are in the list.</summary>
    public void SelectOnly(IEnumerable<TKey> keys)
    {
        _selected = keys.Where(_indexes.ContainsKey).ToHashSet();
        if (_selected.Count > 0)
            _anchor = _current = _order[SelectedIndexes.First()];
    }

    public IReadOnlySet<TKey> Snapshot() => new HashSet<TKey>(_selected);

    /// <summary>
    /// Selection by a rubber band. Items under it are inverted relative to the selection at the start of the drag,
    /// which is empty unless Ctrl was held.
    /// </summary>
    public void SelectByBand(IReadOnlySet<TKey> atStart, IEnumerable<int> covered)
    {
        var next = new HashSet<TKey>(atStart);
        foreach (var index in covered)
        {
            if (!IsValid(index))
                continue;
            var key = _order[index];
            if (!next.Remove(key))
                next.Add(key);
            _current = key;
            _anchor ??= key;
        }
        next.RemoveWhere(k => !_indexes.ContainsKey(k));
        _selected = next;
    }

    private void SelectRange(int index, bool keepOthers)
    {
        var from = IndexOf(_anchor);
        if (from < 0)
        {
            from = index;
            _anchor = _order[index];
        }

        if (!keepOthers)
            _selected = [];
        for (var i = Math.Min(from, index); i <= Math.Max(from, index); i++)
            _selected.Add(_order[i]);
        _current = _order[index];
    }

    private bool IsValid(int index) => index >= 0 && index < _order.Count;

    private int IndexOf(TKey? key) => key is { } k && _indexes.TryGetValue(k, out var i) ? i : -1;
}
