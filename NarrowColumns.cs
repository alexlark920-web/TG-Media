namespace TExplorer;

/// <summary>Which columns of a list give way in a narrow window, so that the name stays readable.</summary>
internal static class NarrowColumns
{
    /// <param name="room">Width of the whole row.</param>
    /// <param name="name">What the name needs at least.</param>
    /// <param name="others">Widths of the other columns; the name takes what they leave.</param>
    /// <param name="first">Indexes in <paramref name="others"/>, the least needed one first. The rest always stay.</param>
    /// <param name="gaps">All gaps together: an empty column keeps its gap.</param>
    /// <returns>Indexes of the columns to hide.</returns>
    public static IReadOnlyList<int> Hidden(double room, double name, IReadOnlyList<double> others, IReadOnlyList<int> first, double gaps)
    {
        var left = room - gaps - others.Sum();
        var hidden = new List<int>();
        foreach (var index in first)
        {
            if (left >= name)
                break;
            left += others[index];
            hidden.Add(index);
        }
        return hidden;
    }

    public const double ViewIcon = 64;

    /// <summary>Widths of the boxes above the list, so that none is cut off: the view gives up its word first, then the others shrink alike.</summary>
    /// <param name="others">Full widths of the boxes that are shown beside the view.</param>
    /// <param name="view">Full width of the view box, 0 when it is not shown.</param>
    public static (double View, double Share) Filters(double room, IReadOnlyList<double> others, double view, double gap)
    {
        var gaps = gap * (others.Count - (view > 0 ? 0 : 1));
        if (others.Sum() + view + gaps <= room)
            return (view, 1);
        view = Math.Min(view, ViewIcon);
        return (view, Math.Clamp((room - gaps - view) / others.Sum(), 0, 1));
    }
}
