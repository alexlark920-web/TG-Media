using System.Globalization;

namespace TExplorer;

/// <param name="Others">Other spellings: "Kino" for "Кино".</param>
/// <param name="Styles">Exact styles and the country, as numbers: only for telling how close two artists are.</param>
/// <param name="Rank">0 for the most listened.</param>
/// <param name="Photo">Where the picture is in the file with all of them.</param>
internal sealed record Artist(string Name, string Key, string[] Others, Genre Genre, int[] Styles, int Rank, (long Start, int Length) Photo)
{
    public bool HasPhoto => Photo.Length > 0;
}

/// <summary>The list of artists that comes with the program. Built by tools\artists from Wikidata, ListenBrainz and Wikimedia Commons.</summary>
internal static class Artists
{
    private static readonly Lazy<(List<Artist> All, Dictionary<string, Artist> ByKey, Dictionary<int, double> Weights)> Catalogue = new(Load);

    /// <summary>The most listened first.</summary>
    public static IReadOnlyList<Artist> All => Catalogue.Value.All;

    /// <param name="key">From any spelling of the name.</param>
    public static Artist? Find(string key) => Catalogue.Value.ByKey.GetValueOrDefault(key);

    /// <summary>A rare style says more than a common one.</summary>
    public static double WeightOf(int style) => Catalogue.Value.Weights.GetValueOrDefault(style);

    /// <summary>0 for nothing in common, 1 for the same styles. A rare style says more than a common one.</summary>
    public static double Likeness(IReadOnlyCollection<int> one, IReadOnlyCollection<int> other)
    {
        if (one.Count == 0 || other.Count == 0)
            return 0;
        var weights = Catalogue.Value.Weights;
        double Sum(IEnumerable<int> styles) => styles.Sum(s => weights.GetValueOrDefault(s));
        var both = Sum(one.Where(other.Contains));
        return both == 0 ? 0 : both / Math.Sqrt(Sum(one) * Sum(other));
    }

    private static (List<Artist>, Dictionary<string, Artist>, Dictionary<int, double>) Load()
    {
        var all = new List<Artist>();
        var byKey = new Dictionary<string, Artist>();
        using var stream = typeof(Artists).Assembly.GetManifestResourceStream("artists.tsv")!;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#'))
                continue;
            var part = line.Split('\t');
            var key = Radio.PlainKey(part[0]);
            if (key.Length == 0 || byKey.ContainsKey(key))
                continue;
            var photo = part[4].Split(' ');
            byKey[key] = new Artist(part[0], key, part[1].Split('|', StringSplitOptions.RemoveEmptyEntries), Enum.Parse<Genre>(part[2]),
                part[3].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray(), all.Count,
                photo.Length == 2 ? (long.Parse(photo[0], CultureInfo.InvariantCulture), int.Parse(photo[1], CultureInfo.InvariantCulture)) : default);
            all.Add(byKey[key]);
        }
        foreach (var artist in all) // After all the names: another spelling never takes a name away.
        {
            foreach (var other in artist.Others)
            {
                if (Radio.PlainKey(other) is { Length: > 2 } key) // Two letters may mean anyone.
                    byKey.TryAdd(key, artist);
            }
        }
        var weights = all.SelectMany(a => a.Styles).CountBy(s => s).ToDictionary(s => s.Key, s => Math.Log((double)(all.Count + 1) / s.Value));
        return (all, byKey, weights);
    }
}
