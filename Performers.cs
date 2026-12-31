using System.Text.RegularExpressions;

namespace TExplorer;

internal enum Genre
{
    None,
    Rock,
    Pop,
    HipHop,
    Electronic,
    Metal,
    Indie,
    Jazz,
    Classical
}

/// <param name="Songs">How many songs were found in the user's channels; 0 for a name from the starting list.</param>
/// <param name="Cover">A song with a cover, if there is one.</param>
internal sealed record Performer<TFile>(string Name, int Songs, IReadOnlySet<long> Channels, Genre Genre, TFile? Cover) where TFile : class
{
    public string Key { get; } = Radio.PerformerKey(Name);
}

/// <summary>Performers the user can choose from: those of the user's channels first, then well-known ones.</summary>
internal static partial class Performers
{
    // For those who have little music in their channels yet.
    private static readonly (Genre Genre, string[] Names)[] Known =
    [
        (Genre.Rock, ["Queen", "Кино", "Pink Floyd", "Океан Ельзи", "The Beatles", "Сплин", "Red Hot Chili Peppers", "Земфира"]),
        (Genre.Pop, ["ABBA", "Michael Jackson", "Dua Lipa", "The Weeknd", "Lady Gaga", "Adele", "Billie Eilish", "Coldplay"]),
        (Genre.HipHop, ["Eminem", "Kendrick Lamar", "2Pac", "Баста", "Drake", "Kanye West", "Скриптонит", "Dr. Dre"]),
        (Genre.Electronic, ["Daft Punk", "The Prodigy", "Massive Attack", "deadmau5", "Moby", "ONUKA", "Justice", "Boards of Canada"]),
        (Genre.Metal, ["Metallica", "Rammstein", "Linkin Park", "Iron Maiden", "System of a Down", "Jinjer", "Slipknot", "Black Sabbath"]),
        (Genre.Indie, ["Arctic Monkeys", "Radiohead", "Tame Impala", "Molchat Doma", "The Strokes", "Lana Del Rey", "alt-J", "The xx"]),
        (Genre.Jazz, ["Miles Davis", "Louis Armstrong", "Nina Simone", "Ella Fitzgerald", "Chet Baker", "Norah Jones", "John Coltrane", "Billie Holiday"]),
        (Genre.Classical, ["Ludovico Einaudi", "Hans Zimmer", "Max Richter", "Philip Glass", "Yann Tiersen", "Ólafur Arnalds"])
    ];

    private static readonly Dictionary<string, Genre> Genres = Known.SelectMany(g => g.Names.Select(n => (Key: Radio.PerformerKey(n), g.Genre))).ToDictionary(n => n.Key, n => n.Genre);

    /// <summary>Everyone named in the performer of a track: "A feat. B" is by both. The whole text comes first.</summary>
    public static IEnumerable<string> Parts(string performer) => Separators().Split(performer).Prepend(performer).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct();

    /// <param name="key">From <see cref="Radio.PerformerKey"/>.</param>
    public static bool IsBy(string performer, string key) => Parts(performer).Any(p => Radio.PerformerKey(p) == key);

    /// <summary>Counts performers of the songs, the most frequent first.</summary>
    public static List<Performer<TFile>> Collect<TFile>(IEnumerable<(string Performer, long Channel, TFile File, bool HasCover)> songs) where TFile : class
    {
        // Without the guests: "A feat. B" is a song of A. "A & B" may be one name, so it is A only when A is known alone.
        var named = songs.Select(s => (Name: Guests().Split(s.Performer)[0].Trim(), s.Channel, s.File, s.HasCover)).Where(s => IsName(s.Name)).ToList();
        var alone = named.Select(s => Radio.PerformerKey(s.Name)).ToHashSet();
        return named
            .Select(s => Separators().Split(s.Name)[0].Trim() is { Length: > 0 } lead && alone.Contains(Radio.PerformerKey(lead)) ? s with { Name = lead } : s)
            .GroupBy(s => Radio.PerformerKey(s.Name))
            .Select(g => new Performer<TFile>(
                g.GroupBy(s => s.Name).OrderByDescending(n => n.Count()).First().Key, // The usual spelling.
                g.Count(),
                g.Select(s => s.Channel).ToHashSet(),
                Genres.GetValueOrDefault(g.Key),
                g.Where(s => s.HasCover).Select(s => s.File).FirstOrDefault()))
            .OrderByDescending(p => p.Songs)
            .ToList();
    }

    /// <summary>Adds the well-known ones, one of each genre in turn.</summary>
    public static List<Performer<TFile>> WithKnown<TFile>(IReadOnlyList<Performer<TFile>> found) where TFile : class
    {
        var keys = found.Select(p => p.Key).ToHashSet();
        var known = Enumerable.Range(0, Known.Max(g => g.Names.Length)).SelectMany(i => Known.Where(g => i < g.Names.Length).Select(g => new Performer<TFile>(g.Names[i], 0, new HashSet<long>(), g.Genre, null)));
        return [.. found, .. known.Where(p => !keys.Contains(p.Key))];
    }

    /// <summary>What to show first: the user's choice, then mostly the own ones with some well-known between them.</summary>
    public static List<Performer<TFile>> First<TFile>(IReadOnlyList<Performer<TFile>> all, IReadOnlyCollection<string> favorites, int count) where TFile : class
    {
        var byKey = all.ToDictionary(p => p.Key);
        var chosen = favorites.Select(f => byKey.GetValueOrDefault(Radio.PerformerKey(f)) ?? new Performer<TFile>(f, 0, new HashSet<long>(), Genre.None, null)).ToList();
        var keys = chosen.Select(p => p.Key).ToHashSet();
        var own = all.Where(p => p.Songs > 0 && !keys.Contains(p.Key)).Take(count * 2 / 3).ToList();
        var known = all.Where(p => p.Songs == 0 && !keys.Contains(p.Key)).Take(count - own.Count);
        return [.. chosen, .. own, .. known];
    }

    /// <summary>Those who are close to a performer: they share its channels or its genre. A channel with everything in it says little.</summary>
    public static List<Performer<TFile>> Related<TFile>(Performer<TFile> to, IReadOnlyList<Performer<TFile>> all, IReadOnlySet<string> shown, int count) where TFile : class
    {
        var sizes = all.SelectMany(p => p.Channels).CountBy(c => c).ToDictionary();
        return all
            .Where(p => p.Key != to.Key && !shown.Contains(p.Key))
            .Select(p => (Performer: p, Score: p.Channels.Where(to.Channels.Contains).Sum(c => 1.0 / sizes[c]) + (p.Genre != Genre.None && p.Genre == to.Genre ? 0.5 : 0)))
            .Where(p => p.Score > 0)
            .OrderByDescending(p => p.Score).ThenByDescending(p => p.Performer.Songs)
            .Take(count).Select(p => p.Performer).ToList();
    }

    /// <summary>Names that begin with the text go before those that only contain it.</summary>
    public static List<Performer<TFile>> Find<TFile>(IReadOnlyList<Performer<TFile>> all, string text) where TFile : class =>
        all.Where(p => p.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || p.Key.Contains(Radio.PerformerKey(text)) && Radio.PerformerKey(text).Length > 0)
            .OrderBy(p => p.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ToList();

    /// <summary>Channels write their address or "Various Artists" there too.</summary>
    public static bool IsName(string name) =>
        name.Length <= 40 && Radio.HasPerformer(name) && !Address().IsMatch(name) && Radio.PerformerKey(name) is not ("variousartists" or "va" or "разныеисполнители");

    [GeneratedRegex(@"\s*[(\[]?\b(?:feat|ft|featuring)\b\.?\s+", RegexOptions.IgnoreCase)] private static partial Regex Guests();
    [GeneratedRegex(@"\s*[(\[]?\b(?:feat|ft|featuring)\b\.?\s+|\s*[,;/&]\s*|\s+[xх×]\s+", RegexOptions.IgnoreCase)] private static partial Regex Separators();
    [GeneratedRegex(@"@|://|t\.me|\.(?:com|ru|net|org|fm|me)\b", RegexOptions.IgnoreCase)] private static partial Regex Address();
}
