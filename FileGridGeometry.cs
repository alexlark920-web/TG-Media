namespace TExplorer;

internal enum FileListMove
{
    Left,
    Right,
    Up,
    Down,
    PageUp,
    PageDown,
    Home,
    End
}

/// <summary>
/// Positions of equally sized items laid out row by row, optionally in sections with a header above each.
/// Drawing, hit testing, the rubber band and arrow keys all use it, so they work for items that are not
/// realized on screen too.
/// </summary>
internal sealed class FileGridGeometry
{
    private readonly Block[] _blocks;
    private readonly double _gap;
    private readonly bool _hasHeaders;

    /// <param name="minItemWidth">Smallest item width, or 0 for one item per row.</param>
    /// <param name="itemHeight">Item height, or 0 for square items.</param>
    /// <param name="sections">First item of every section, in order. The first section starts at 0.</param>
    public FileGridGeometry(int count, double width, double minItemWidth, double itemHeight, double gap,
        IReadOnlyList<int>? sections = null, double headerHeight = 0)
    {
        Count = count;
        Width = width;
        _gap = gap;
        Columns = minItemWidth <= 0 ? 1 : Math.Max(1, (int)((width + gap) / (minItemWidth + gap)));
        ItemWidth = Math.Max(0, (width - gap * (Columns - 1)) / Columns);
        ItemHeight = itemHeight > 0 ? itemHeight : ItemWidth;

        if (sections is not { Count: > 0 })
        {
            sections = [0];
            headerHeight = 0;
        }
        else
            _hasHeaders = true;
        var blocks = new List<Block>();
        double top = 0;
        for (var i = 0; i < sections.Count && sections[i] < count; i++)
        {
            var end = i + 1 < sections.Count ? Math.Min(count, sections[i + 1]) : count;
            var rows = (end - sections[i] + Columns - 1) / Columns;
            blocks.Add(new Block(sections[i], end - sections[i], rows, top, top + headerHeight));
            top += headerHeight + rows * (ItemHeight + gap);
        }
        _blocks = blocks.ToArray();
        Height = _blocks.Length == 0 ? 0 : top - gap;
    }

    private readonly record struct Block(int Start, int Count, int Rows, double HeaderTop, double Top);

    public int Count { get; }
    public double Width { get; }
    public int Columns { get; }
    public int Rows => _blocks.Sum(b => b.Rows);
    public double ItemWidth { get; }
    public double ItemHeight { get; }
    public double Height { get; }

    /// <summary>Vertical positions of the section headers; none for a list without sections.</summary>
    public IEnumerable<double> HeaderTops => _hasHeaders ? _blocks.Select(b => b.HeaderTop) : [];

    private double RowStep => ItemHeight + _gap;

    public (double X, double Y) PositionOf(int index)
    {
        var block = _blocks[BlockOf(index)];
        var offset = index - block.Start;
        return (offset % Columns * (ItemWidth + _gap), block.Top + offset / Columns * RowStep);
    }

    /// <summary>Item under the point, or -1 for a gap, a header or empty space.</summary>
    public int IndexAt(double x, double y)
    {
        if (x < 0 || y < 0 || x >= Width || _blocks.Length == 0)
            return -1;
        var block = _blocks[BlockAt(y)];
        y -= block.Top;
        if (y < 0)
            return -1;
        var column = (int)(x / (ItemWidth + _gap));
        var row = (int)(y / RowStep);
        if (column >= Columns || x - column * (ItemWidth + _gap) >= ItemWidth || y - row * RowStep >= ItemHeight)
            return -1;
        var offset = row * Columns + column;
        return offset < block.Count ? block.Start + offset : -1;
    }

    /// <summary>Items touched by the rectangle between two points, in list order.</summary>
    public IEnumerable<int> IndexesIn(double x1, double y1, double x2, double y2)
    {
        var (left, right) = (Math.Min(x1, x2), Math.Max(x1, x2));
        var (top, bottom) = (Math.Min(y1, y2), Math.Max(y1, y2));
        var (first, last) = ItemsIn(top, bottom);
        for (var index = first; index <= last; index++)
        {
            var (x, y) = PositionOf(index);
            if (x <= right && x + ItemWidth >= left && y <= bottom && y + ItemHeight >= top)
                yield return index;
        }
    }

    /// <summary>Items of the rows that intersect the vertical span; Last is less than First when there are none.</summary>
    public (int First, int Last) ItemsIn(double top, double bottom)
    {
        if (_blocks.Length == 0 || bottom < 0)
            return (0, -1);

        var from = _blocks[BlockAt(top)];
        var firstRow = Math.Max(0, (int)((top - from.Top) / RowStep));
        var first = from.Start + Math.Min(from.Count, firstRow * Columns);

        var to = _blocks[BlockAt(bottom)];
        var last = bottom < to.Top
            ? to.Start - 1
            : to.Start + Math.Min(to.Count, ((int)((bottom - to.Top) / RowStep) + 1) * Columns) - 1;
        return (first, last);
    }

    /// <summary>Target of a navigation key. Without a current item (-1) any key starts at the first one.</summary>
    public int Move(int current, FileListMove move, double viewportHeight)
    {
        if (Count == 0)
            return -1;
        if (current < 0)
            return move == FileListMove.End ? Count - 1 : 0;

        var page = Math.Max(1, (int)(viewportHeight / RowStep));
        return move switch
        {
            FileListMove.Left => Columns == 1 ? current : Math.Max(0, current - 1),
            FileListMove.Right => Columns == 1 ? current : Math.Min(Count - 1, current + 1),
            FileListMove.Up => Repeat(current, 1, Above),
            FileListMove.Down => Repeat(current, 1, Below),
            FileListMove.PageUp => Repeat(current, page, Above),
            FileListMove.PageDown => Repeat(current, page, Below),
            FileListMove.Home => 0,
            _ => Count - 1
        };
    }

    private static int Repeat(int index, int times, Func<int, int> step)
    {
        for (; times > 0; times--)
            index = step(index);
        return index;
    }

    private int Above(int index)
    {
        var number = BlockOf(index);
        var offset = index - _blocks[number].Start;
        if (offset >= Columns)
            return index - Columns;
        if (number == 0)
            return index;
        var previous = _blocks[number - 1];
        return previous.Start + Math.Min(previous.Count - 1, (previous.Rows - 1) * Columns + offset);
    }

    // Under an incomplete last row: its last item first, then the next section.
    private int Below(int index)
    {
        var number = BlockOf(index);
        var block = _blocks[number];
        var offset = index - block.Start;
        if (offset + Columns < block.Count)
            return index + Columns;
        if (offset / Columns < block.Rows - 1)
            return block.Start + block.Count - 1;
        if (number == _blocks.Length - 1)
            return index;
        var next = _blocks[number + 1];
        return next.Start + Math.Min(next.Count - 1, offset % Columns);
    }

    private int BlockOf(int index) => LastWhere(b => b.Start <= index);

    private int BlockAt(double y) => LastWhere(b => b.HeaderTop <= y);

    private int LastWhere(Func<Block, bool> matches)
    {
        var (low, high) = (0, _blocks.Length - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (matches(_blocks[middle]))
                low = middle;
            else
                high = middle - 1;
        }
        return low;
    }
}
