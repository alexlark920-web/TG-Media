using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>The music of the user's Telegram profile: which tracks are already there, and the requests.</summary>
internal sealed class MyAudio
{
    public const int PageSize = 100;

    private readonly Dictionary<int, string> _songs = [];

    /// <summary>The same track can come as another file, so it is also known by its name and length.</summary>
    public static string SongOf(string performer, string title, int seconds) => $"{Radio.SongKey(performer, title)}|{seconds}";

    public void Clear() => _songs.Clear();

    public void Add(int fileId, string song) => _songs[fileId] = song;

    public void Remove(int fileId) => _songs.Remove(fileId);

    /// <summary>The file in the profile that is this track, or 0.</summary>
    public int Find(int fileId, string song) =>
        _songs.ContainsKey(fileId) ? fileId : _songs.FirstOrDefault(s => s.Value == song).Key;

    public static JsonObject BuildList(long userId, int offset) => new()
    {
        ["user_id"] = userId,
        ["offset"] = offset,
        ["limit"] = PageSize
    };

    /// <summary>The file is already on the servers of Telegram: nothing is uploaded.</summary>
    public static JsonObject BuildAdd(int fileId, int seconds, string title, string performer) => new()
    {
        ["audio"] = new JsonObject
        {
            ["@type"] = "inputAudio",
            ["audio"] = new JsonObject { ["@type"] = "inputFileId", ["id"] = fileId },
            ["album_cover_thumbnail"] = null,
            ["duration"] = seconds,
            ["title"] = Cut(title),
            ["performer"] = Cut(performer)
        }
    };

    public static JsonObject BuildRemove(int fileId) => new() { ["file_id"] = fileId };

    // Telegram takes up to 64 characters.
    private static string Cut(string text) => text.Length <= 64 ? text : text[..(char.IsHighSurrogate(text[63]) ? 63 : 64)];
}
