using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TExplorer;

/// <summary>
/// Looks for the cover of a song in MusicBrainz and the Cover Art Archive. Sends the performer and the title, so only when the user
/// has switched it on. The answers stay on this PC, "nothing found" too: no song is asked about twice in a row.
/// </summary>
internal sealed class OnlineCovers
{
    public const string MusicBrainz = "https://musicbrainz.org";
    public const string Archive = "https://coverartarchive.org";
    public const int TooSmall = 200; // A picture of Telegram this small looks blurred in the big player.

    private const int Attempts = 6; // The server often says it is busy and answers a moment later.
    private const int KeptFiles = 1000;
    private static readonly TimeSpan NothingFor = TimeSpan.FromDays(30);
    private static readonly string[] OtherMusic = ["Compilation", "Live", "Remix", "DJ-mix", "Mixtape/Street", "Interview", "Demo", "Spokenword", "Audiobook", "Audio drama"];

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly string _search;
    private readonly string _pictures;
    private readonly TimeSpan _pause;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastSearch;

    /// <param name="pause">MusicBrainz allows one request a second for each address: https://musicbrainz.org/doc/MusicBrainz_API/Rate_Limiting.</param>
    public OnlineCovers(string folder, string search = MusicBrainz, string pictures = Archive, HttpMessageHandler? handler = null, TimeSpan? pause = null)
    {
        (_folder, _search, _pictures, _pause) = (folder, search, pictures, pause ?? TimeSpan.FromSeconds(1.2));
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 5 * 1024 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"TG-Media/{AppUpdates.Current} ( https://github.com/{AppUpdates.Repository} )"); // MusicBrainz wants to know whom to write to.
    }

    /// <summary>The cover found before, or null. Asks nobody.</summary>
    public string? Known(string performer, string title) =>
        IsSong(performer, title) && PathOf(performer, title) is var path && File.Exists(path) ? path : null;

    /// <returns>Path of the picture, or null when there is none or nobody answers.</returns>
    public async Task<string?> FindAsync(string performer, string title, CancellationToken ct)
    {
        if (!IsSong(performer, title))
            return null;
        if (Known(performer, title) is { } known)
            return known;
        var path = PathOf(performer, title);
        var nothing = Path.ChangeExtension(path, ".none");
        if (File.Exists(nothing) && DateTime.UtcNow - File.GetLastWriteTimeUtc(nothing) < NothingFor)
            return null;
        try
        {
            if (await SearchAsync(performer, title, ct).ConfigureAwait(false) is not { } answer)
                return null; // Busy is not the same as "nothing found".
            foreach (var album in Albums(answer, performer, title).Take(3))
            {
                using var response = await _http.GetAsync($"{_pictures}/release-group/{album}/front-500", ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    continue; // This album has no picture.
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
                    return null;
                var picture = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                Directory.CreateDirectory(_folder);
                var part = $"{path}.{Guid.NewGuid():N}.part";
                await File.WriteAllBytesAsync(part, picture, CancellationToken.None).ConfigureAwait(false);
                File.Move(part, path, overwrite: true);
                CleanUp();
                return path;
            }
            Directory.CreateDirectory(_folder);
            await File.WriteAllBytesAsync(nothing, [], CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            // No connection, another track or a full disk: the note stays in place of the cover.
        }
        return null;
    }

    private async Task<string?> SearchAsync(string performer, string title, CancellationToken ct)
    {
        var address = $"{_search}/ws/2/recording?fmt=json&limit=100&query={Uri.EscapeDataString(Query(performer, title))}";
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_lastSearch + _pause - DateTime.UtcNow is var wait && wait > TimeSpan.Zero)
                    await Task.Delay(wait < _pause ? wait : _pause, ct).ConfigureAwait(false);
                _lastSearch = DateTime.UtcNow;
                using var response = await _http.GetAsync(address, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
                    return null;
            }
            finally
            {
                _gate.Release();
            }
        }
        return null;
    }

    /// <summary>Without concerts: there are hundreds of them for a known song, and they would push out its album.</summary>
    public static string Query(string performer, string title)
    {
        static string Quoted(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return $"recording:{Quoted(Radio.PlainTitle(title))} AND artist:{Quoted(Performers.LeadOf(performer))} AND status:official AND video:false AND NOT comment:live";
    }

    /// <summary>Albums of this very performer with this very song, the first one where the song came out at the top; singles after albums.</summary>
    public static IReadOnlyList<string> Albums(string answer, string performer, string title)
    {
        using var doc = JsonDocument.Parse(answer);
        var voices = Performers.Voices(performer);
        var song = Radio.TitleKey(title);
        var found = new List<(string Id, int Rank, string Date)>();
        foreach (var recording in List(doc.RootElement, "recordings"))
        {
            if (Radio.TitleKey(Text(recording, "title")) != song || !IsBy(recording, voices))
                continue;
            foreach (var release in List(recording, "releases"))
            {
                if (!release.TryGetProperty("release-group", out var album) || Text(album, "id") is not { Length: > 0 } id || !Guid.TryParse(id, out _) ||
                    release.TryGetProperty("artist-credit", out _) && !IsBy(release, voices))
                    continue;
                var others = List(album, "secondary-types").Select(t => t.GetString()).ToList();
                if (others.Any(OtherMusic.Contains))
                    continue;
                var rank = Text(album, "primary-type") != "Album" ? 1 : others.Count > 0 ? 2 : 0;
                found.Add((id, rank, Text(release, "date") is { Length: > 0 } date ? date : "9999"));
            }
        }
        return found.OrderBy(a => a.Rank).ThenBy(a => a.Date, StringComparer.Ordinal).Select(a => a.Id).Distinct().ToList();
    }

    private static bool IsBy(JsonElement item, IReadOnlyList<string> voices) => List(item, "artist-credit").Any(c => voices.Contains(Radio.PerformerKey(Text(c, "name"))));

    private static IEnumerable<JsonElement> List(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    private static bool IsSong(string performer, string title) => Radio.HasPerformer(performer) && !string.IsNullOrWhiteSpace(title);

    private string PathOf(string performer, string title) =>
        Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Radio.SongKey(performer, title))))[..32] + ".jpg");

    private void CleanUp()
    {
        foreach (var old in new DirectoryInfo(_folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptFiles))
            old.Delete();
    }
}
