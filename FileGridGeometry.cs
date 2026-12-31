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
/// Positions of equally sized items laid out row by row. Drawing, hit testing, the rubber band and arrow keys
/// all use it, so they work for items that are not realized on screen too.
/// </summary>
/// <param name="MinItemWidth">Smallest item width, or 0 for one item per row.</param>
internal readonly record struct FileGridGeometry(int Count, double Width, double MinItemWidth, double ItemHeight, double Gap)
{
    public int Columns => MinItemWidth <= 0 ? 1 : Math.Max(1, (int)((Width + Gap) / (MinItemWidth + Gap)));
    public int Rows => (Count + Columns - 1) / Columns;
    public double ItemWidth => Math.Max(0, (Width - Gap * (Columns - 1)) / Columns);
    public double Height => Rows == 0 ? 0 : Rows * (ItemHeight + Gap) - Gap;

    public (double X, double Y) PositionOf(int index) =>
        (index % Columns * (ItemWidth + Gap), index / Columns * (ItemHeight + Gap));

    /// <summary>Item under the point, or -1 for a gap or empty space.</summary>
    public int IndexAt(double x, double y)
    {
        if (x < 0 || y < 0 || x >= Width)
            return -1;
        var column = (int)(x / (ItemWidth + Gap));
        var row = (int)(y / (ItemHeight + Gap));
        if (column >= Columns || x - column * (ItemWidth + Gap) >= ItemWidth || y - row * (ItemHeight + Gap) >= ItemHeight)
            return -1;
        var index = row * Columns + column;
        return index < Count ? index : -1;
    }

    /// <summary>Items touched by the rectangle between two points, in list order.</summary>
    public IEnumerable<int> IndexesIn(double x1, double y1, double x2, double y2)
    {
        var (left, right) = (Math.Min(x1, x2), Math.Max(x1, x2));
        var (first, last) = RowsIn(Math.Min(y1, y2), Math.Max(y1, y2));
        for (var row = first; row <= last; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var index = row * Columns + column;
                if (index >= Count)
                    yield break;
                var (x, y) = PositionOf(index);
                if (x <= right && x + ItemWidth >= left && y <= Math.Max(y1, y2) && y + ItemHeight >= Math.Min(y1, y2))
                    yield return index;
            }
        }
    }

    /// <summary>Range of rows that intersect the vertical span; Last is less than First when there are none.</summary>
    public (int First, int Last) RowsIn(double top, double bottom)
    {
        if (Rows == 0 || bottom < 0)
            return (0, -1);
        return (Math.Max(0, (int)(top / (ItemHeight + Gap))), Math.Min(Rows - 1, (int)(bottom / (ItemHeight + Gap))));
    }

    /// <summary>Target of a navigation key. Without a current item (-1) any key starts at the first one.</summary>
    public int Move(int current, FileListMove move, double viewportHeight)
    {
        if (Count == 0)
            return -1;
        if (current < 0)
            return move == FileListMove.End ? Count - 1 : 0;

        var page = Math.Max(1, (int)(viewportHeight / (ItemHeight + Gap))) * Columns;
        return move switch
        {
            FileListMove.Left => Columns == 1 ? current : Math.Max(0, current - 1),
            FileListMove.Right => Columns == 1 ? current : Math.Min(Count - 1, current + 1),
            FileListMove.Up => current >= Columns ? current - Columns : current,
            FileListMove.Down => Below(current, Columns),
            FileListMove.PageUp => current - page >= 0 ? current - page : current % Columns,
            FileListMove.PageDown => Below(current, page),
            FileListMove.Home => 0,
            _ => Count - 1
        };
    }

    // Past the end: stay on the last row, otherwise go to the last item.
    private int Below(int current, int step) =>
        current + step < Count ? current + step
        : current / Columns == Rows - 1 ? current
        : Count - 1;
}
