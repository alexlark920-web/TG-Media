using System.Globalization;

namespace TExplorer;

internal enum SortOption
{
    DateDesc,
    DateAsc,
    NameAsc,
    NameDesc,
    SizeDesc,
    SizeAsc,
    KindAsc
}

internal interface ISortableFile
{
    string Name { get; }
    string Kind { get; }
    long Size { get; }
    DateTimeOffset Date { get; }
}

internal static class FileSorting
{
    /// <summary>
    /// Telegram gives files from the newest to the oldest. Any other order is wrong until the whole chat is loaded:
    /// the largest file may be on the last page.
    /// </summary>
    public static bool NeedsWholeChat(SortOption sort) => sort != SortOption.DateDesc;

    public static List<T> Sort<T>(IEnumerable<T> files, SortOption sort) where T : ISortableFile
    {
        // "File 9" goes before "File 10", as in Explorer.
        var names = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return (sort switch
        {
            SortOption.DateAsc => files.OrderBy(x => x.Date),
            SortOption.NameAsc => files.OrderBy(x => x.Name, names),
            SortOption.NameDesc => files.OrderByDescending(x => x.Name, names),
            SortOption.SizeDesc => files.OrderByDescending(x => x.Size),
            SortOption.SizeAsc => files.OrderBy(x => x.Size),
            SortOption.KindAsc => files.OrderBy(x => Tr(x.Kind), names).ThenByDescending(x => x.Date),
            _ => files.OrderByDescending(x => x.Date)
        }).ToList();
    }
}
