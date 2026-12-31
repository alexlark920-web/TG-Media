using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TExplorer;

internal enum RadioMode
{
    Mixed,
    Own,
    New
}

internal enum RadioReaction
{
    None,
    Liked,
    Skipped
}

/// <summary>How a channel or a performer is listened to. Old reactions fade by half in two months.</summary>
internal sealed record RadioScore(double Liked, double Skipped, DateTimeOffset At)
{
    public RadioScore Fade(DateTimeOffset now)
    {
        var part = Math.Pow(0.5, Math.Max(0, (now - At).TotalDays) / 60);
        return new(Liked * part, Skipped * part, now);
    }
}

/// <param name="IsOwn">The user is subscribed to it; otherwise Telegram calls it similar to one of the user's channels.</param>
/// <param name="Votes">How many tracks were found in an own channel, or how many own channels a new one is similar to.</param>
/// <param name="NewestId">The newest message with music, 0 when not known yet.</param>
/// <param name="LikeTitle">For a new channel: the own channel it is similar to.</param>
/// <param name="Performer">The chosen performer it was found for.</param>
internal sealed record RadioChannel(long Id, string Title, bool IsOwn, int Votes, long NewestId = 0, bool HasNoMusic = false, string LikeTitle = "", string Performer = "");

/// <summary>Everything the radio remembers. It stays on this PC.</summary>
internal sealed class RadioMemory
{
    public RadioMode Mode { get; set; }
    public Dictionary<long, RadioScore> Channels { get; set; } = [];
    public Dictionary<string, RadioScore> Performers { get; set; } = [];
    public List<string> Recent { get; set; } = [];
    public HashSet<long> Muted { get; set; } = [];
    public List<RadioChannel> Known { get; set; } = [];
    public DateTimeOffset FoundAt { get; set; }

    /// <summary>Performers the user has chosen, as they are written.</summary>
    public List<string> Favorites { get; set; } = [];

    /// <summary>When channels of a chosen performer were looked for, by its key.</summary>
    public Dictionary<string, DateTimeOffset> Searched { get; set; } = [];

    /// <summary>The window with the choice has been offered once.</summary>
    public bool TasteAsked { get; set; }

    /// <summary>Channels that did not answer. They get another chance after a restart.</summary>
    [JsonIgnore] public HashSet<long> Failed { get; } = [];

    public static RadioMemory Load(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), RadioJsonContext.Default.RadioMemory) is { } memory ? memory : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, RadioJsonContext.Default.RadioMemory));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The radio goes on; only this step is forgotten.
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RadioMemory))]
internal sealed partial class RadioJsonContext : JsonSerializerContext;

internal sealed record RadioTrack<TFile>(TFile File, long ChannelId, string Performer, string Title, int Seconds)
{
    public string Song => Radio.SongKey(Performer, Title);
}

/// <summary>Chooses music for the radio by what the user listens to.</summary>
internal static partial class Radio
{
    private const int RecentLimit = 3000;
    private const int PerformerRest = 15; // So many songs by others come between two of one performer, if there is a choice.
    private const double Tired = 1e-6; // Only when there is nobody else.
    private static readonly TimeSpan SearchAgainAfter = TimeSpan.FromDays(14);
    private const double FavoriteLikes = 4; // A chosen performer starts as if liked so many times. It does not fade.
    private const long IdStep = 1 << 20; // Ids of messages on the server are multiples of it.

    /// <summary>How many of the last songs must not come again. Shorter ones are for when there is little music.</summary>
    public static readonly int[] RestAfter = [RecentLimit, 1000, 300, 100, 20, 3];

    /// <summary>Shorter ones are jingles, longer ones are podcasts and mixes.</summary>
    public static bool IsSong(int seconds) => seconds is >= 60 and <= 900;

    /// <summary>Voice notes and recordings of talks come as audio too, but nobody writes a performer on them.</summary>
    public static bool HasPerformer(string performer) => PerformerKey(performer) is { Length: > 0 } and not "unknown" and not "unknownartist" and not "неизвестен" and not "неизвестныйисполнитель";

    /// <summary>A news channel with a song now and then is not a music channel: at least one post in twenty has to be a song.</summary>
    /// <param name="newestId">The first and the last of the songs counted.</param>
    public static bool IsMusicChannel(int songs, long newestId, long oldestId) =>
        songs >= 3 && songs * 20L >= (newestId - oldestId) / IdStep + 1;

    public static JsonObject BuildFindMusic(string offset) => new()
    {
        ["chat_list"] = null,
        ["query"] = string.Empty,
        ["offset"] = offset,
        ["limit"] = 100,
        ["filter"] = new JsonObject { ["@type"] = "searchMessagesFilterAudio" },
        ["chat_type_filter"] = new JsonObject { ["@type"] = "searchMessagesChatTypeFilterChannel" },
        ["min_date"] = 0,
        ["max_date"] = 0
    };

    public static JsonObject BuildFindPublic(string query) => new() { ["query"] = query };

    public static JsonObject BuildSimilar(long chatId) => new() { ["chat_id"] = chatId };

    /// <summary>Counts songs by channel.</summary>
    /// <returns>Channels with the number of songs, the newest and the oldest of them, and the offset of the next page.</returns>
    public static (List<(long ChatId, int Songs, long Newest, long Oldest)> Channels, string Next) ReadMusic(JsonElement found)
    {
        var channels = new List<(long, int, long, long)>();
        if (found.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
        {
            channels = messages.EnumerateArray()
                .Where(m => m.TryGetProperty("content", out var content) && content.TryGetProperty("audio", out var audio) &&
                            audio.TryGetProperty("duration", out var duration) && duration.TryGetInt32(out var seconds) && IsSong(seconds) &&
                            (HasPerformer(Text(audio, "performer")) || Text(audio, "file_name").Contains(" - ")))
                .GroupBy(m => m.GetProperty("chat_id").GetInt64())
                .Select(g => (g.Key, g.Count(), g.Max(m => m.GetProperty("id").GetInt64()), g.Min(m => m.GetProperty("id").GetInt64())))
                .ToList();
        }
        return (channels, found.TryGetProperty("next_offset", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString()! : string.Empty);
    }

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    public static List<long> ReadChats(JsonElement chats) =>
        chats.TryGetProperty("chat_ids", out var ids) && ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray().Select(i => i.GetInt64()).ToList() : [];

    /// <summary>A random place in the history of a channel, so that the radio does not play only what is new.</summary>
    public static long RandomStart(long newestId, Random random)
    {
        var count = newestId / IdStep;
        // A quarter of the time from the newest one: fresh music matters too.
        return count < 2 || random.Next(4) == 0 ? 0 : random.NextInt64(1, count + 1) * IdStep;
    }

    /// <summary>The same song comes from several channels, with other marks around its name.</summary>
    public static string SongKey(string performer, string title)
    {
        return PerformerKey(TExplorer.Performers.LeadOf(performer)) + "|" + (Clean(TitleTail().Replace(title, "")) is { Length: > 0 } clean ? clean : title.ToLowerInvariant());
    }

    /// <summary>The same for every spelling of a known artist: "Kino" and "Кино".</summary>
    public static string PerformerKey(string performer) => PlainKey(performer) is var key && Artists.Find(key) is { } artist ? artist.Key : key;

    public static string PlainKey(string performer) => Clean(performer);

    private static string Clean(string text) => string.Concat(NotLetters().Split(Brackets().Replace(text.ToLowerInvariant().Replace('ё', 'е'), " ")));

    /// <summary>How ready a performer is to be heard again: the lately played ones wait, then come back little by little.</summary>
    /// <param name="heard">Keys of songs, the last one is the newest.</param>
    private static double Rested(IReadOnlyList<string> heard, string performer)
    {
        var key = PerformerKey(TExplorer.Performers.LeadOf(performer));
        if (key.Length == 0)
            return 1;
        for (var ago = 1; ago <= Math.Min(heard.Count, PerformerRest * 3); ago++)
        {
            if (heard[^ago].AsSpan(0, heard[^ago].IndexOf('|')).SequenceEqual(key))
                return ago <= PerformerRest ? Tired : (double)(ago - PerformerRest) / (PerformerRest * 2);
        }
        return 1;
    }

    /// <summary>What a change of the track says about it.</summary>
    public static RadioReaction React(TimeSpan played, TimeSpan length, bool ended)
    {
        if (ended)
            return RadioReaction.Liked;
        if (length <= TimeSpan.Zero)
            return RadioReaction.None;
        var part = played / length;
        return part >= 0.6 ? RadioReaction.Liked : part < 0.3 && played < TimeSpan.FromMinutes(1) ? RadioReaction.Skipped : RadioReaction.None;
    }

    /// <param name="channelId">0 for music that did not come from the radio: it tells about the performer only.</param>
    /// <param name="weight">Negative takes a reaction back.</param>
    public static void Learn(RadioMemory memory, long channelId, string performer, RadioReaction reaction, DateTimeOffset now, double weight = 1)
    {
        if (reaction == RadioReaction.None)
            return;
        RadioScore Add(RadioScore? score)
        {
            var faded = score?.Fade(now) ?? new RadioScore(0, 0, now);
            return reaction == RadioReaction.Liked ? faded with { Liked = Math.Max(0, faded.Liked + weight) } : faded with { Skipped = Math.Max(0, faded.Skipped + weight) };
        }
        if (channelId != 0)
            memory.Channels[channelId] = Add(memory.Channels.GetValueOrDefault(channelId));
        if (PerformerKey(performer) is { Length: > 0 } key)
            memory.Performers[key] = Add(memory.Performers.GetValueOrDefault(key));
    }

    public static void Remember(RadioMemory memory, string song)
    {
        memory.Recent.Remove(song);
        memory.Recent.Add(song);
        if (memory.Recent.Count > RecentLimit)
            memory.Recent.RemoveRange(0, memory.Recent.Count - RecentLimit);
    }

    /// <summary>1 for something unknown, up to 2 for what is always listened to the end, close to 0 for what is always skipped.</summary>
    /// <param name="liked">Likes that do not fade.</param>
    public static double Taste(RadioScore? score, DateTimeOffset now, double liked = 0)
    {
        var faded = score?.Fade(now) ?? new RadioScore(0, 0, now);
        return 2 * (1 + faded.Liked + liked) / (2 + faded.Liked + liked + faded.Skipped);
    }

    /// <summary>For "A feat. B" what is known about the two together, otherwise the best of what is known about each.</summary>
    public static double PerformerTaste(RadioMemory memory, string performer, DateTimeOffset now)
    {
        double? Of(string name)
        {
            var key = PerformerKey(name);
            var likes = key.Length > 0 && memory.Favorites.Any(f => PerformerKey(f) == key) ? FavoriteLikes : 0;
            return memory.Performers.GetValueOrDefault(key) is var score && score is null && likes == 0 ? null : Taste(score, now, likes);
        }
        return Of(performer) ?? TExplorer.Performers.Parts(performer).Select(Of).Max() ?? 1;
    }

    public static bool IsByFavorite(RadioMemory memory, string performer) => memory.Favorites.Any(f => TExplorer.Performers.IsBy(performer, PerformerKey(f)));

    /// <summary>The choice can be taken back; what was learned by listening stays.</summary>
    public static void SetFavorite(RadioMemory memory, string performer, bool isOn)
    {
        var key = PerformerKey(performer);
        memory.Favorites.RemoveAll(f => PerformerKey(f) == key);
        if (isOn)
        {
            memory.Favorites.Add(performer);
            return;
        }
        memory.Searched.Remove(key);
        memory.Known.RemoveAll(c => c.Performer.Length > 0 && PerformerKey(c.Performer) == key);
    }

    /// <summary>The chosen performer whose channels are to be looked for next, the latest choice first.</summary>
    public static string? NextToSearch(RadioMemory memory, DateTimeOffset now) =>
        memory.Favorites.LastOrDefault(f => !memory.Searched.TryGetValue(PerformerKey(f), out var at) || now - at > SearchAgainAfter);

    /// <summary>A name alone finds bots, films and casinos; with "music" it finds channels with songs.</summary>
    public static string[] PublicQueries(string performer) =>
        performer.Any(c => c is >= '\u0400' and <= '\u04FF') ? [$"{performer} музыка", $"{performer} music"] : [$"{performer} music", $"{performer} музыка"];

    public static List<RadioChannel> ChannelsOf(RadioMemory memory, string performer) =>
        memory.Known.Where(c => c.Performer.Length > 0 && PerformerKey(c.Performer) == PerformerKey(performer)).ToList();

    /// <summary>What was found for a performer. A channel that is known already is not added twice.</summary>
    public static void Found(RadioMemory memory, string performer, IReadOnlyList<RadioChannel> channels, DateTimeOffset now)
    {
        var key = PerformerKey(performer);
        if (memory.Favorites.All(f => PerformerKey(f) != key))
            return; // Taken back meanwhile.
        memory.Known.RemoveAll(c => c.Performer.Length > 0 && PerformerKey(c.Performer) == key);
        memory.Known.AddRange(channels.Where(c => memory.Known.All(k => k.Id != c.Id)));
        memory.Searched[key] = now;
    }

    /// <summary>After a new search for channels: those of the chosen performers stay.</summary>
    public static List<RadioChannel> WithPerformers(RadioMemory memory, IReadOnlyList<RadioChannel> found) =>
        [.. found, .. memory.Known.Where(c => c.Performer.Length > 0 && found.All(f => f.Id != c.Id))];

    /// <summary>Where to look for a chosen performer: where its songs have been seen, if the mode allows, otherwise where the radio is going anyway.</summary>
    /// <param name="homes">Channels with its songs besides those that were found for it.</param>
    public static RadioChannel ChannelFor(RadioMemory memory, string performer, IReadOnlySet<long>? homes, RadioChannel otherwise, Random random)
    {
        var found = ChannelsOf(memory, performer);
        var channels = memory.Known.Where(c => (found.Contains(c) || homes?.Contains(c.Id) == true) &&
            !c.HasNoMusic && !memory.Muted.Contains(c.Id) && !memory.Failed.Contains(c.Id) && (memory.Mode == RadioMode.Mixed || c.IsOwn == (memory.Mode == RadioMode.Own))).ToList();
        return channels.Count == 0 ? otherwise : channels[random.Next(channels.Count)];
    }

    /// <summary>Whom to look for in the next channel: every other time one of the chosen, less often those who are skipped.</summary>
    /// <param name="always">For the start: the first thing the user hears should be a chosen one.</param>
    /// <param name="chance">0 for those who cannot be played now, more for those who surely can.</param>
    public static string? PickFavorite(RadioMemory memory, DateTimeOffset now, Random random, bool always = false, Func<string, double>? chance = null) =>
        !always && random.Next(2) == 0 ? null : Draw(memory.Favorites.Select(f => (f, Rested: Rested(memory.Recent, f))).Where(f => always || f.Rested > Tired)
            .Select(f => (f.f, Math.Pow(PerformerTaste(memory, f.f, now), 2) * (chance?.Invoke(f.f) ?? 1) * f.Rested)).ToList(), 1, random).FirstOrDefault();

    /// <summary>Channels to take the next tracks from, different ones, by taste and mode.</summary>
    public static List<RadioChannel> PickChannels(RadioMemory memory, int count, DateTimeOffset now, Random random)
    {
        double Weight(RadioChannel channel)
        {
            if (channel.HasNoMusic || memory.Failed.Contains(channel.Id) || memory.Muted.Contains(channel.Id) || memory.Mode == RadioMode.Own && !channel.IsOwn || memory.Mode == RadioMode.New && channel.IsOwn)
                return 0;
            var taste = Taste(memory.Channels.GetValueOrDefault(channel.Id), now);
            return taste * taste * Math.Sqrt(Math.Max(1, channel.Votes));
        }
        // In a mix both kinds get the same share, however many channels of each kind there are.
        var weights = memory.Known.Select(c => (Channel: c, Weight: Weight(c))).ToList();
        var own = weights.Where(w => w.Channel.IsOwn).Sum(w => w.Weight);
        var other = weights.Where(w => !w.Channel.IsOwn).Sum(w => w.Weight);
        return Draw(weights.Select(w => (w.Channel, w.Channel.IsOwn || other == 0 || own == 0 ? w.Weight : w.Weight * own / other)).ToList(), count, random);
    }

    /// <summary>Chooses tracks from the pool: no song twice, nothing played lately, a performer rests between two songs, no channel twice in a row if there is a choice.</summary>
    /// <param name="strict">Rather fewer tracks than a performer who was heard a moment ago.</param>
    public static List<RadioTrack<TFile>> PickTracks<TFile>(IReadOnlyList<RadioTrack<TFile>> pool, RadioMemory memory, int count, DateTimeOffset now, Random random, int rest = RecentLimit, bool strict = false)
    {
        var heard = memory.Recent.TakeLast(PerformerRest * 3).ToList();
        var used = memory.Recent.TakeLast(rest).ToHashSet();
        var left = pool.Where(t => IsSong(t.Seconds) && !used.Contains(t.Song) && !memory.Muted.Contains(t.ChannelId)).DistinctBy(t => t.Song).ToList();
        var picked = new List<RadioTrack<TFile>>();
        while (picked.Count < count && left.Count > 0)
        {
            var last = picked.LastOrDefault();
            var next = Draw(left.Select(t =>
            {
                var taste = PerformerTaste(memory, t.Performer, now) * Taste(memory.Channels.GetValueOrDefault(t.ChannelId), now);
                var rested = Rested(heard, t.Performer);
                return (t, strict && rested <= Tired ? 0 : taste * taste * rested * (last?.ChannelId == t.ChannelId ? 0.15 : 1));
            }).ToList(), 1, random).FirstOrDefault();
            if (next is null)
                break;
            picked.Add(next);
            heard.Add(next.Song);
            left.Remove(next);
        }
        return picked;
    }

    private static List<T> Draw<T>(List<(T Item, double Weight)> items, int count, Random random)
    {
        var left = items.Where(i => i.Weight > 0).ToList();
        var drawn = new List<T>();
        while (drawn.Count < count && left.Count > 0)
        {
            var point = random.NextDouble() * left.Sum(i => i.Weight);
            var index = 0;
            while (index < left.Count - 1 && (point -= left[index].Weight) > 0)
                index++;
            drawn.Add(left[index].Item);
            left.RemoveAt(index);
        }
        return drawn;
    }

    // "Song - Remastered 2011", "Song feat. B": the same song.
    [GeneratedRegex(@"\s+[-–—]\s+(\d{4}\s+)?(remaster|radio edit|single version|album version|live\b|official|explicit).*$|\s+(feat|ft|featuring)\b\.?\s.*$", RegexOptions.IgnoreCase)] private static partial Regex TitleTail();
    [GeneratedRegex(@"[^\p{L}\p{N}]+")] private static partial Regex NotLetters();
    [GeneratedRegex(@"\(.*?\)|\[.*?\]")] private static partial Regex Brackets();
}
