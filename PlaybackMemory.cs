using System.Text.Json;
using System.Text.Json.Serialization;

namespace TExplorer;

/// <param name="ChatId">0 for a track of the user's profile, which belongs to no message.</param>
/// <param name="Song">From <see cref="MyAudio.SongOf"/>. File ids live for one session only, so a track of the profile is found again by it.</param>
internal sealed record SavedTrack(long ChatId, long MessageId, string Song = "");

/// <summary>What was playing when the program was closed. It stays on this PC.</summary>
/// <param name="Tracks">In the order of playing.</param>
/// <param name="Wanted">Those the user has put before the rest.</param>
/// <param name="Tail">Where the chat goes on after the last track.</param>
internal sealed record SavedPlayback(
    string? Source, List<SavedTrack> Tracks, int Index, double Seconds, bool Shuffle = false, RepeatMode Repeat = RepeatMode.All, QueueTail? Tail = null, List<SavedTrack>? Wanted = null)
{
    public static SavedPlayback? Load(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), PlaybackJsonContext.Default.SavedPlayback) is { Tracks: { Count: > 0 } tracks } saved &&
                saved.Index >= 0 && saved.Index < tracks.Count ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(string path)
    {
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, PlaybackJsonContext.Default.SavedPlayback));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The music matters more than its memory.
        }
    }

    public static void Forget(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The messages to ask for, by chat, not more at once than Telegram answers.</summary>
    public IEnumerable<(long ChatId, List<long> Messages)> Requests() => Tracks.Concat(Wanted ?? [])
        .Where(t => t.ChatId != 0)
        .Distinct()
        .GroupBy(t => t.ChatId)
        .SelectMany(g => g.Select(t => t.MessageId).Distinct().Chunk(100).Select(ids => (g.Key, ids.ToList())));

    /// <summary>The queue of what is still there.</summary>
    /// <param name="find">Null for a track that has been deleted or cannot be reached.</param>
    /// <returns>Without the track that was playing, the next one starts from its beginning.</returns>
    public (List<T> Tracks, int Index, double Seconds) Rebuild<T>(Func<SavedTrack, T?> find) where T : class
    {
        var found = new List<T>();
        var index = -1;
        for (var i = 0; i < Tracks.Count; i++)
        {
            if (find(Tracks[i]) is not { } track)
                continue;
            if (i >= Index && index < 0)
                index = found.Count;
            found.Add(track);
        }
        return (found, index < 0 ? found.Count - 1 : index, find(Tracks[Index]) is null ? 0 : Seconds);
    }
}

/// <summary>Where the chat goes on after the last track of the queue.</summary>
internal sealed record QueueTail(long ChatId, int TopicId, string Query, long NextFromMessageId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SavedPlayback))]
internal sealed partial class PlaybackJsonContext : JsonSerializerContext;
