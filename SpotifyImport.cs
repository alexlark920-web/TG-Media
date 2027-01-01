using System.IO.Compression;
using System.Text.Json;

namespace TExplorer;

/// <param name="Plays">How many times a song of theirs was listened to, not skipped.</param>
/// <param name="Liked">How many of their songs are saved in the library.</param>
internal sealed record SpotifyArtist(string Name, int Plays, int Liked, bool IsFollowed)
{
    // A saved song or a followed artist says more than one listening.
    public int Score => Plays + Liked * 5 + (IsFollowed ? 10 : 0);
}

/// <summary>
/// Reads the archive of "Download your data" from Spotify: who the user listens to.
/// The file is read on this PC and nothing of it is sent anywhere.
/// </summary>
internal static class SpotifyImport
{
    private const int HeardMs = 30_000; // Spotify itself counts a play from here.
    private const long MaxEntryBytes = 100 * 1024 * 1024; // Far above any real file of the archive.

    /// <returns>Artists, the most listened to first. Empty when the archive has no music data.</returns>
    /// <exception cref="InvalidDataException">Not a zip archive, or a damaged one.</exception>
    public static List<SpotifyArtist> Read(Stream zip)
    {
        var artists = new Dictionary<string, SpotifyArtist>();
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        // The library goes first: its spelling of a name is the one from the catalogue.
        foreach (var entry in archive.Entries.OrderByDescending(e => Is(e, "YourLibrary")))
        {
            var isLibrary = Is(entry, "YourLibrary");
            // "StreamingHistory0", "StreamingHistory_music_0" and, in the extended package, "Streaming_History_Audio_2024".
            var isHistory = Is(entry, "StreamingHistory") && !entry.Name.Contains("podcast", StringComparison.OrdinalIgnoreCase)
                || Is(entry, "Streaming_History_Audio");
            if (!isLibrary && !isHistory) continue;
            if (entry.Length > MaxEntryBytes) throw new InvalidDataException($"{entry.Name} is too large.");

            try
            {
                using var stream = entry.Open();
                using var json = JsonDocument.Parse(stream);
                if (isLibrary) ReadLibrary(json.RootElement, artists);
                else ReadHistory(json.RootElement, artists);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{entry.Name} is damaged.", ex);
            }
        }
        return artists.Values.OrderByDescending(a => a.Score).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool Is(ZipArchiveEntry entry, string prefix) =>
        entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static void ReadLibrary(JsonElement library, Dictionary<string, SpotifyArtist> artists)
    {
        foreach (var track in Items(library, "tracks"))
            Add(artists, Text(track, "artist"), a => a with { Liked = a.Liked + 1 });
        foreach (var artist in Items(library, "artists"))
            Add(artists, Text(artist, "name"), a => a with { IsFollowed = true });
    }

    private static void ReadHistory(JsonElement history, Dictionary<string, SpotifyArtist> artists)
    {
        if (history.ValueKind != JsonValueKind.Array) return;
        foreach (var play in history.EnumerateArray())
        {
            if (play.ValueKind != JsonValueKind.Object) continue;
            var isExtended = play.TryGetProperty("ms_played", out var played);
            if (!isExtended && !play.TryGetProperty("msPlayed", out played)) continue;
            if (played.ValueKind != JsonValueKind.Number || !played.TryGetInt64(out var ms) || ms < HeardMs) continue;
            Add(artists, Text(play, isExtended ? "master_metadata_album_artist_name" : "artistName"), a => a with { Plays = a.Plays + 1 });
        }
    }

    private static void Add(Dictionary<string, SpotifyArtist> artists, string name, Func<SpotifyArtist, SpotifyArtist> change)
    {
        name = name.Trim();
        if (!Radio.HasPerformer(name)) return;
        // The same key as the radio has, so that "Kino" and "Кино" are one artist.
        var key = Radio.PerformerKey(name);
        artists[key] = change(artists.GetValueOrDefault(key) ?? new SpotifyArtist(name, 0, 0, false));
    }

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object)
            : [];

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
}
