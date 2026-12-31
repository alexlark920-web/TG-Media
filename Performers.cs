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

/// <param name="Songs">How many songs were found in the user's channels; 0 for an artist from the list of the program.</param>
/// <param name="Cover">A song with a cover, if there is one.</param>
internal sealed record Performer<TFile>(string Name, int Songs, IReadOnlySet<long> Channels, TFile? Cover) where TFile : class
{
    public string Key { get; } = Radio.PerformerKey(Name);

    public Genre Genre => Artist?.Genre ?? Genre.None;

    /// <summary>What the list of the program knows about the name.</summary>
    public Artist? Artist { get; } = Artists.Find(Radio.PlainKey(Name));
}

/// <summary>Performers the user can choose from: those of the user's channels first, then those from the list of the program.</summary>
internal static partial class Performers
{
    /// <summary>Everyone named in the performer of a track: "A feat. B" is by both. The whole text comes first.</summary>
    public static IEnumerable<string> Parts(string performer) => Separators().Split(performer).Prepend(performer).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct();

    /// <param name="key">From <see cref="Radio.PerformerKey"/>.</param>
    public static bool IsBy(string performer, string key) => Parts(performer).Any(p => Radio.PerformerKey(p) == key);

    /// <summary>Counts performers of the songs, the most frequent first.</summary>
    public static List<Performer<TFile>> Collect<TFile>(IEnumerable<(string Performer, long Channel, TFile File, bool HasCover)> songs) where TFile : class
    {
        // Without the guests: "A feat. B" is a song of A. "A & B" may be one name, so it is A only when A is known alone or is a known artist.
        var named = songs.Select(s => (Name: Lead(Guests().Split(s.Performer)[0].Trim()), s.Channel, s.File, s.HasCover)).Where(s => IsName(s.Name)).ToList();
        var alone = named.Select(s => Radio.PerformerKey(s.Name)).ToHashSet();
        return named
            .Select(s => Separators().Split(s.Name)[0].Trim() is { Length: > 0 } lead && Artists.Find(Radio.PlainKey(s.Name)) is null && (alone.Contains(Radio.PerformerKey(lead)) || lead.Length > 2 && Artists.Find(Radio.PlainKey(lead)) is not null) ? s with { Name = lead } : s)
            .GroupBy(s => Radio.PerformerKey(s.Name))
            .Select(g => new Performer<TFile>(
                Artists.Find(g.Key)?.Name ?? g.GroupBy(s => s.Name).OrderByDescending(n => n.Count()).First().Key, // The usual spelling.
                g.Count(),
                g.Select(s => s.Channel).ToHashSet(),
                g.Where(s => s.HasCover).Select(s => s.File).FirstOrDefault()))
            .OrderByDescending(p => p.Songs)
            .ToList();
    }

    /// <summary>Who the song is by, without the guests.</summary>
    public static string LeadOf(string performer) => Lead(Guests().Split(performer)[0].Trim()) is { Length: > 0 } lead ? lead : performer;

    /// <summary>
    /// Keys of everyone who is heard: "A/B" and "A feat. C" have A in common. A known name is not taken apart: "Of Mice &amp; Men", "AC/DC".
    /// For others both the whole and the parts count, as nobody can tell a duo from a band.
    /// </summary>
    public static IReadOnlyList<string> Voices(string performer)
    {
        var keys = new List<string>();
        void Add(string name)
        {
            var key = Radio.PerformerKey(name);
            if (key.Length > 0 && !keys.Contains(key))
                keys.Add(key);
        }
        void Split(string name)
        {
            Add(name);
            if (IsKnown(name))
                return;
            // "AC/DC/B": a known name at the beginning is taken first.
            var ends = Separators().Matches(name);
            if (ends.LastOrDefault(m => IsKnown(name[..m.Index])) is { } end)
            {
                Add(name[..end.Index]);
                Split(name[(end.Index + end.Length)..]);
                return;
            }
            foreach (var part in Separators().Split(name).Where(p => IsKnown(p) || Radio.PlainKey(p).Length > 2))
                Add(part);
        }
        foreach (var name in Guests().Split(performer))
            Split(name.Trim(' ', ')', ']'));
        return keys;
    }

    private static bool IsKnown(string name) => Artists.Find(Radio.PlainKey(name)) is not null;

    /// <summary>A list of names with commas or slashes is a list, unless it is a known name: "Earth, Wind &amp; Fire".</summary>
    private static string Lead(string name) =>
        name.Split(';', ',', '/')[0].Trim() is { Length: >= 3 } lead && Artists.Find(Radio.PlainKey(name)) is null ? lead : name;

    /// <summary>Leaves out what only looks like a performer. News channels sign their recordings with their own name, and so do some music channels.</summary>
    public static List<T> OnlyMusic<T>(IReadOnlyList<T> songs, Func<T, (long Channel, long Message, string Performer)> read, IReadOnlyDictionary<long, string> titles)
    {
        var channels = songs.GroupBy(s => read(s).Channel).ToDictionary(g => g.Key, g => (
            IsMusic: Radio.IsMusicChannel(g.Count(), g.Max(s => read(s).Message), g.Min(s => read(s).Message)),
            Names: g.Select(s => Radio.PerformerKey(read(s).Performer)).Distinct().Count()));
        return songs.Where(s =>
        {
            var (id, _, performer) = read(s);
            var key = Radio.PlainKey(performer);
            // A channel with nothing but its own name is a page of that performer.
            var isSignature = channels[id].Names > 1 && key.Length > 0 && Radio.PlainKey(titles.GetValueOrDefault(id, "")).StartsWith(key, StringComparison.Ordinal);
            return Artists.Find(key) is not null || channels[id].IsMusic && !isSignature;
        }).ToList();
    }

    /// <summary>Everyone, the most fitting first: the user's own, those close to them and the well-known of every genre, one of each in turn.</summary>
    public static List<Performer<TFile>> WithKnown<TFile>(IReadOnlyList<Performer<TFile>> found) where TFile : class
    {
        var keys = found.Select(p => p.Key).ToHashSet();
        // A name nobody knows, met once or twice, waits at the end: it can still be found by its name.
        var own = found.Where(p => p.Artist is not null || p.Songs >= OwnSongs).OrderByDescending(p => p.Songs * (p.Artist is null ? 1 : 3)).ToList();
        var others = Artists.All.Where(a => !keys.Contains(a.Key)).ToList();
        var withPhoto = others.Where(a => a.HasPhoto).ToList();
        var near = Near(own).ToList();
        var known = withPhoto.GroupBy(a => a.Genre).SelectMany(g => g.Select((a, i) => (Artist: a, Turn: i))).OrderBy(a => a.Turn).ThenBy(a => a.Artist.Rank).Select(a => a.Artist);

        Performer<TFile> New(Artist artist) => new(artist.Name, 0, new HashSet<long>(), null);
        var taken = new HashSet<string>();
        return new[] { own, near.Select(New), known.Select(New) }
            .SelectMany((list, turn) => list.Select((p, i) => (Performer: p, Place: i * 3 + turn))).OrderBy(p => p.Place).Select(p => p.Performer)
            .Concat(others.Where(a => !a.HasPhoto).Select(New))
            .Concat(found)
            .Where(p => taken.Add(p.Key)).ToList();

        // What the own ones have in common, more from those with more songs.
        IEnumerable<Artist> Near(List<Performer<TFile>> own)
        {
            var liked = own.Where(p => p.Artist is not null).Take(30).Select(p => (p.Artist!.Styles, Weight: Math.Sqrt(p.Songs))).ToList();
            return liked.Count == 0 ? [] : withPhoto.Select(a => (Artist: a, Score: Fame(a) * liked.Sum(l => l.Weight * Artists.Likeness(l.Styles, a.Styles))))
                .Where(a => a.Score > 0).OrderByDescending(a => a.Score).Take(300).Select(a => a.Artist);
        }
    }

    private const int OwnSongs = 3;

    /// <summary>1 for the most listened, a half for the 1500th.</summary>
    private static double Fame(Artist artist) => 1 / (1 + artist.Rank / 1500.0);

    /// <summary>What to show first: the user's choice, then the most fitting.</summary>
    public static List<Performer<TFile>> First<TFile>(IReadOnlyList<Performer<TFile>> all, IReadOnlyCollection<string> favorites, int count) where TFile : class
    {
        var byKey = all.ToDictionary(p => p.Key);
        var chosen = favorites.Select(f => byKey.GetValueOrDefault(Radio.PerformerKey(f)) ?? new Performer<TFile>(f, 0, new HashSet<long>(), null)).ToList();
        var keys = chosen.Select(p => p.Key).ToHashSet();
        return [.. chosen, .. all.Where(p => !keys.Contains(p.Key)).Take(count)];
    }

    /// <summary>Those who are close to a performer: they share its channels or its styles. A channel with everything in it says little.</summary>
    public static List<Performer<TFile>> Related<TFile>(Performer<TFile> to, IReadOnlyList<Performer<TFile>> all, IReadOnlySet<string> shown, int count) where TFile : class
    {
        var sizes = all.SelectMany(p => p.Channels).CountBy(c => c).ToDictionary();
        return all
            .Where(p => p.Key != to.Key && !shown.Contains(p.Key))
            .Select(p => (Performer: p, Score: p.Channels.Where(to.Channels.Contains).Sum(c => 1.0 / sizes[c])
                + (p.Artist is { } artist && to.Artist is { } own ? Artists.Likeness(own.Styles, artist.Styles) * Fame(artist) * (artist.HasPhoto || p.Cover is not null ? 1 : 0.5) : 0)))
            .Where(p => p.Score > 0)
            .OrderByDescending(p => p.Score).ThenByDescending(p => p.Performer.Songs)
            .Take(count).Select(p => p.Performer).ToList();
    }

    /// <summary>Any spelling will do. The exact name goes first, then those that begin with the text, then those that contain it.</summary>
    public static List<Performer<TFile>> Find<TFile>(IReadOnlyList<Performer<TFile>> all, string text) where TFile : class
    {
        var key = Radio.PlainKey(text);
        int Place(Performer<TFile> performer)
        {
            var place = NotFound;
            foreach (var name in performer.Artist is { } artist ? artist.Others.Append(artist.Name) : [performer.Name])
            {
                var plain = key.Length > 0 ? Radio.PlainKey(name) : string.Empty;
                place = Math.Min(place, plain.Length > 0 && plain == key ? 0
                    : name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) || plain.Length > 0 && plain.StartsWith(key, StringComparison.Ordinal) ? 1
                    : name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || plain.Length > 0 && plain.Contains(key, StringComparison.Ordinal) ? 2
                    : NotFound);
            }
            return place;
        }
        return all.Select(p => (Performer: p, Place: Place(p))).Where(p => p.Place < NotFound).OrderBy(p => p.Place).ThenBy(p => p.Performer.Artist?.Rank ?? 0).Select(p => p.Performer).ToList();
    }

    private const int NotFound = 3;

    /// <summary>Channels write their address or "Various Artists" there too.</summary>
    public static bool IsName(string name) =>
        name.Length <= 40 && Radio.HasPerformer(name) && !Address().IsMatch(name) && Radio.PerformerKey(name) is not ("variousartists" or "va" or "разныеисполнители");

    [GeneratedRegex(@"\s*[(\[]?\b(?:feat|ft|featuring)\b\.?\s+", RegexOptions.IgnoreCase)] private static partial Regex Guests();
    [GeneratedRegex(@"\s*[(\[]?\b(?:feat|ft|featuring)\b\.?\s+|\s*[,;/&]\s*|\s+[xх×]\s+", RegexOptions.IgnoreCase)] private static partial Regex Separators();
    [GeneratedRegex(@"@|://|t\.me|\.(?:com|ru|net|org|fm|me)\b", RegexOptions.IgnoreCase)] private static partial Regex Address();
}
