using System.Text.RegularExpressions;

namespace TExplorer;

/// <param name="FileId">The same number for a file that was forwarded or sent again without a new upload.</param>
internal sealed record FileTraits(int FileId, string Kind, string Extension, string Name, long Size, int Seconds, string Performer, string Title, DateTimeOffset Date);

/// <summary>Finds what a chat has more than once.</summary>
internal static partial class Duplicates
{
    private const int SameLength = 2; // Seconds: other encoders cut the silence differently.
    private const long LargeFile = 1 << 20;

    /// <returns>Groups of two and more. The first file of a group is the one to keep: the largest, among equal ones the oldest.</returns>
    public static List<List<T>> Find<T>(IReadOnlyList<T> files, Func<T, FileTraits> describe)
    {
        var traits = files.Select(describe).ToList();
        var parent = Enumerable.Range(0, files.Count).ToArray();
        int Root(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        void Join(IEnumerable<IGrouping<object, int>> groups)
        {
            foreach (var group in groups)
                foreach (var i in group.Skip(1))
                    parent[Root(i)] = Root(group.First());
        }

        var all = Enumerable.Range(0, files.Count).ToList();
        Join(all.Where(i => traits[i].FileId != 0).GroupBy(i => (object)traits[i].FileId));
        Join(all.Where(i => ContentKey(traits[i]) is not null).GroupBy(i => ContentKey(traits[i])!));
        // The same song in another file, for example with a better sound.
        foreach (var song in all.Where(i => traits[i] is { Kind: "Аудио", Seconds: > 0, Performer.Length: > 0, Title.Length: > 0 }).GroupBy(i => Radio.SongKey(traits[i].Performer, traits[i].Title)))
        {
            var byLength = song.OrderBy(i => traits[i].Seconds).ToList();
            for (var n = 1; n < byLength.Count; n++)
            {
                if (traits[byLength[n]].Seconds - traits[byLength[n - 1]].Seconds <= SameLength)
                    parent[Root(byLength[n])] = Root(byLength[n - 1]);
            }
        }
        return all.GroupBy(Root).Where(g => g.Count() > 1)
            .Select(g => g.OrderByDescending(i => traits[i].Size).ThenBy(i => traits[i].Date).Select(i => files[i]).ToList())
            .ToList();
    }

    /// <summary>
    /// An equal size says that the files are the same only together with something else. Telegram compresses every photo
    /// anew and their sizes are often equal by chance, so photos are compared by <see cref="FileTraits.FileId"/> alone.
    /// Tracks of one bitrate and length are of equal size too, so for them the names decide.
    /// </summary>
    private static object? ContentKey(FileTraits file) => file switch
    {
        { Size: <= 0 } or { Kind: "Изображение" } => null,
        { Kind: "Аудио" } => file.Title.Length > 0 ? (file.Size, Radio.SongKey(file.Performer, file.Title)) : null,
        { Seconds: > 0 } => (file.Kind, file.Size, file.Seconds),
        { Size: >= LargeFile } => (file.Extension.ToLowerInvariant(), file.Size),
        _ => (file.Extension.ToLowerInvariant(), file.Size, CopyMark().Replace(Path.GetFileNameWithoutExtension(file.Name), "").ToLowerInvariant())
    };

    [GeneratedRegex(@"\s*(\(\d+\)|(—|-)\s*(копия|copy|копія)(\s*\(\d+\))?)$", RegexOptions.IgnoreCase)] private static partial Regex CopyMark();
}
