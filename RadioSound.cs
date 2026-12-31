namespace TExplorer;

/// <summary>
/// How music sounds, as far as names tell: the styles of the artist, or of those next to whom an unknown one is posted.
/// Lives for one choice of tracks; what it knows comes from the memory of the radio.
/// </summary>
internal sealed class RadioSound
{
    private const int EnoughNeighbours = 5;
    private const double CommonShare = 0.2; // A style of a channel belongs to at least so many of its artists.
    private const double GenreWeight = 2.5; // Like a common style: two metal bands are a little alike even without a style in common.
    private const double Unknown = 0.35; // Between "alike" and "not alike".

    private readonly RadioMemory _memory;
    private readonly List<(Dictionary<int, double> Sound, double Liked, double Skipped)> _known = [];
    private readonly Dictionary<(string, long), Dictionary<int, double>?> _sounds = [];
    private readonly Dictionary<Dictionary<int, double>, double> _fits = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, Dictionary<int, double>?> _channels = [];
    private readonly bool _hasLikes;

    public RadioSound(RadioMemory memory, DateTimeOffset now)
    {
        _memory = memory;
        var favorites = memory.Favorites.Select(Radio.PerformerKey).ToHashSet();
        foreach (var key in favorites.Union(memory.Performers.Keys))
        {
            var score = memory.Performers.GetValueOrDefault(key)?.Fade(now) ?? new RadioScore(0, 0, now);
            if (Artists.Find(key) is { } artist)
                _known.Add((Of(artist), score.Liked + (favorites.Contains(key) ? 2 : 0), score.Skipped));
        }
        _hasLikes = _known.Any(k => k.Liked >= 1);
    }

    /// <summary>Null when nothing is known about the artist, nor about the channel.</summary>
    public Dictionary<int, double>? Of(string performer, long channelId)
    {
        if (_sounds.TryGetValue((performer, channelId), out var known))
            return known;
        var artists = Performers.Voices(performer).Select(Artists.Find).OfType<Artist>().Distinct().ToList();
        return _sounds[(performer, channelId)] = artists.Count > 0 ? Mean(artists, 0) : OfChannel(channelId);
    }

    public Dictionary<int, double>? OfChannel(long channelId)
    {
        if (_channels.TryGetValue(channelId, out var known))
            return known;
        var artists = (_memory.Neighbours.GetValueOrDefault(channelId) ?? []).Select(Artists.Find).OfType<Artist>().ToList();
        return _channels[channelId] = artists.Count >= EnoughNeighbours ? Mean(artists, CommonShare) : null;
    }

    /// <summary>0 for nothing in common, 1 for the same styles.</summary>
    public static double Closeness(Dictionary<int, double>? one, Dictionary<int, double>? other)
    {
        if (one is null || other is null)
            return Unknown;
        static double Weight(int style) => style < 0 ? GenreWeight : Artists.WeightOf(style);
        static double Size(Dictionary<int, double> sound) => sound.Sum(s => Weight(s.Key) * s.Value * s.Value);
        var both = one.Sum(s => Weight(s.Key) * s.Value * other.GetValueOrDefault(s.Key));
        return both <= 0 ? 0 : both / Math.Sqrt(Size(one) * Size(other));
    }

    /// <summary>How well it fits what the user likes: around 1 for the unknown, up to 2, close to 0 for quite another music.</summary>
    public double Fit(Dictionary<int, double>? sound)
    {
        if (!_hasLikes || sound is null)
            return 1;
        if (_fits.TryGetValue(sound, out var fit))
            return fit;
        // The few closest ones count: with several tastes at once the average would fit nobody.
        var near = _known.Select(k => (Near: Closeness(sound, k.Sound), k.Liked, k.Skipped)).ToList();
        var closest = near.Where(k => k.Liked > 0).Select(k => k.Near * Math.Min(1, k.Liked / 2)).OrderDescending().Take(3).Average();
        // One skipped band among many liked ones like it says little; the same alone says a lot.
        double Votes(Func<(double Near, double Liked, double Skipped), double> of) => near.Sum(k => Math.Pow(k.Near, 4) * of(k));
        var skipped = Votes(k => k.Skipped);
        return _fits[sound] = Math.Min(2, Math.Pow(closest / 0.45, 1.5)) * (1 - skipped / (2 + Votes(k => k.Liked) + skipped));
    }

    private static Dictionary<int, double> Of(Artist artist) => Mean([artist], 0);

    private static Dictionary<int, double> Mean(IReadOnlyList<Artist> artists, double least)
    {
        var sum = new Dictionary<int, double>();
        void Add(int what, double weight) => sum[what] = sum.GetValueOrDefault(what) + weight / artists.Count;
        foreach (var artist in artists)
        {
            foreach (var style in artist.Styles)
                Add(style, 1);
            Add(-(int)artist.Genre, 1);
            if (artist.Genre is Genre.Metal or Genre.Indie)
                Add(-(int)Genre.Rock, 0.5);
        }
        return least == 0 ? sum : sum.Where(s => s.Value >= least).ToDictionary();
    }
}
