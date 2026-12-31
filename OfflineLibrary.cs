using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TExplorer;

/// <summary>A downloaded file with everything needed to show it without a connection.</summary>
/// <param name="File">Its name in the folder of the set.</param>
/// <param name="Cover">The name of the preview picture, if there is one.</param>
internal sealed record OfflineFile(
    long MessageId, int TopicId, string File, string Name, string Kind, string Extension, string MimeType, long Size,
    DateTimeOffset Date, string Caption, int Width, int Height, int DurationSeconds, string PerformerOrTitle,
    string? MiniThumbnail, string? Cover = null);

/// <summary>A chat, or its music only, that is kept on this PC and follows the chat.</summary>
internal sealed class OfflineSet
{
    private Dictionary<long, OfflineFile>? _byMessage;

    public long ChatId { get; init; }
    public int TopicId { get; init; }

    /// <summary>A <c>MediaFilterKind</c>: which files of the chat.</summary>
    public int Filter { get; init; }

    public string Title { get; init; } = "";
    public string? TopicName { get; init; }
    public string Folder { get; init; } = "files";
    public bool IsPaused { get; set; }

    /// <summary>The whole chat has been downloaded once, so a check may stop at the first page without news.</summary>
    public bool IsComplete { get; set; }

    public DateTimeOffset? FullCheckAt { get; set; }
    public List<OfflineFile> Files { get; init; } = [];

    [JsonIgnore] public string Directory { get; internal set; } = "";
    [JsonIgnore] public bool IsDeleted { get; internal set; }
    [JsonIgnore] public string FilesPath => Path.Combine(Directory, Folder);
    [JsonIgnore] public long Size => Files.Sum(f => f.Size);

    public string PathOf(OfflineFile file) => Path.Combine(FilesPath, file.File);

    public string? CoverOf(OfflineFile file) => file.Cover is null ? null : Path.Combine(Directory, "covers", file.Cover);

    public OfflineFile? Find(long messageId)
    {
        _byMessage ??= Files.ToDictionary(f => f.MessageId);
        return _byMessage.TryGetValue(messageId, out var file) && System.IO.File.Exists(PathOf(file)) ? file : null;
    }

    internal void Put(OfflineFile file)
    {
        Files.RemoveAll(f => f.MessageId == file.MessageId);
        Files.Add(file);
        _byMessage = null;
    }

    internal void Drop(long messageId)
    {
        Files.RemoveAll(f => f.MessageId == messageId);
        _byMessage = null;
    }
}

/// <summary>
/// Files kept for use without a connection. They are second names (hard links) of what TDLib has downloaded, so they take
/// no extra room and stay when TDLib's own cache is cleaned. Used from one thread, except the copying itself.
/// </summary>
internal sealed class OfflineLibrary(string root)
{
    private const string IndexName = "index.json";
    private readonly List<OfflineSet> _sets = [];

    public IReadOnlyList<OfflineSet> Sets => _sets;

    public void Load()
    {
        _sets.Clear();
        if (!Directory.Exists(root))
            return;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            try
            {
                var set = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(folder, IndexName)), OfflineJsonContext.Default.OfflineSet);
                if (set is null)
                    continue;
                set.Directory = folder;
                _sets.Add(set);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // The other chats must still open.
            }
        }
    }

    public OfflineSet? Find(long chatId, int topicId, int filter) =>
        _sets.FirstOrDefault(s => s.ChatId == chatId && s.TopicId == topicId && s.Filter == filter);

    /// <summary>The file of a message, whichever set keeps it.</summary>
    public (OfflineSet Set, OfflineFile File)? FindFile(long chatId, long messageId)
    {
        foreach (var set in _sets)
            if (set.ChatId == chatId && set.Find(messageId) is { } file)
                return (set, file);
        return null;
    }

    /// <summary>Everything kept of a chat or topic, newest first, without repeats.</summary>
    public List<(OfflineSet Set, OfflineFile File)> FilesOf(long chatId, int topicId) => _sets
        .Where(s => s.ChatId == chatId)
        .SelectMany(s => s.Files.Select(f => (Set: s, File: f)))
        .Where(x => topicId == 0 || x.Set.TopicId == topicId || x.File.TopicId == topicId)
        .Where(x => File.Exists(x.Set.PathOf(x.File)))
        .DistinctBy(x => x.File.MessageId)
        .OrderByDescending(x => x.File.MessageId)
        .ToList();

    /// <param name="folder">A name for the folder with the files, already fit for Windows.</param>
    public OfflineSet Add(long chatId, int topicId, int filter, string title, string? topicName, string folder)
    {
        if (Find(chatId, topicId, filter) is { } known)
            return known;
        var set = new OfflineSet
        {
            ChatId = chatId, TopicId = topicId, Filter = filter, Title = title, TopicName = topicName, Folder = folder,
            Directory = Path.Combine(root, $"{chatId}_{topicId}_{filter}")
        };
        Save(set);
        _sets.Add(set);
        return set;
    }

    /// <summary>Gives a downloaded file its place in the set.</summary>
    /// <param name="name">Fit for Windows. Gets a number when it is taken.</param>
    public async Task PutAsync(OfflineSet set, OfflineFile file, string source, string name, string? cover)
    {
        var taken = set.Files.Where(f => f.MessageId != file.MessageId).Select(f => f.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = await Task.Run(() =>
        {
            Directory.CreateDirectory(set.FilesPath);
            var free = name;
            for (var i = 1; taken.Contains(free) || File.Exists(Path.Combine(set.FilesPath, free)); i++)
                free = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            HardLink.CreateOrCopy(source, Path.Combine(set.FilesPath, free));

            string? coverName = null;
            if (cover is not null)
            {
                var covers = Directory.CreateDirectory(Path.Combine(set.Directory, "covers")).FullName;
                coverName = file.MessageId + Path.GetExtension(cover);
                if (!File.Exists(Path.Combine(covers, coverName)))
                    HardLink.CreateOrCopy(cover, Path.Combine(covers, coverName));
            }
            return file with { File = free, Cover = coverName };
        });
        if (!set.IsDeleted)
            set.Put(added);
    }

    /// <summary>The message is gone from the chat, so its file goes too. A file in use is left for the next time.</summary>
    public void Drop(OfflineSet set, long messageId)
    {
        if (set.Files.FirstOrDefault(f => f.MessageId == messageId) is not { } file)
            return;
        try
        {
            File.Delete(set.PathOf(file));
            if (set.CoverOf(file) is { } cover)
                File.Delete(cover);
            set.Drop(messageId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Save(OfflineSet set)
    {
        if (set.IsDeleted)
            return;
        Directory.CreateDirectory(set.Directory);
        var path = Path.Combine(set.Directory, IndexName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(set, OfflineJsonContext.Default.OfflineSet));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <returns>False: a file is in use, the set stays with what is left.</returns>
    public bool Delete(OfflineSet set)
    {
        try
        {
            // The index goes last, so that an interrupted deletion can be repeated.
            foreach (var folder in new[] { set.FilesPath, Path.Combine(set.Directory, "covers") })
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            if (Directory.Exists(set.Directory))
                Directory.Delete(set.Directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        set.IsDeleted = true;
        _sets.Remove(set);
        return true;
    }
}

internal sealed record OfflineScan<T>(List<T> Fresh, HashSet<long> Seen, bool ReachedEnd);

internal static class OfflineRules
{
    /// <summary>Reads the chat from the newest message on and collects what is not kept yet.</summary>
    /// <param name="full">False: stop at the first page without news, everything older is known.</param>
    public static async Task<OfflineScan<T>> ScanAsync<T>(
        Func<long, Task<(IReadOnlyList<T> Items, long Next, bool HasMore)>> readPage,
        Func<T, long> messageOf, Func<T, bool> isKept, bool full, Action<int>? report = null)
    {
        var scan = (Fresh: new List<T>(), Seen: new HashSet<long>());
        for (long from = 0; ;)
        {
            var page = await readPage(from);
            var fresh = page.Items.Where(i => scan.Seen.Add(messageOf(i)) && !isKept(i)).ToList();
            scan.Fresh.AddRange(fresh);
            report?.Invoke(scan.Seen.Count);
            if (!page.HasMore)
                return new(scan.Fresh, scan.Seen, true);
            if (!full && fresh.Count == 0 && page.Items.Count > 0)
                return new(scan.Fresh, scan.Seen, false);
            from = page.Next;
        }
    }

    public static bool NeedsFullScan(OfflineSet set, DateTimeOffset now) =>
        !set.IsComplete || set.FullCheckAt is not { } last || last > now || now - last > TimeSpan.FromDays(1);

    /// <summary>One gigabyte stays free for Windows.</summary>
    public static bool Fits(long needed, long free) => needed <= free - (1L << 30);
}

internal static partial class HardLink
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Create(string newName, string existingFile, nint securityAttributes);

    /// <summary>A second name for the same file. On another disk, or when the file has too many names, a copy.</summary>
    public static void CreateOrCopy(string existingFile, string newName)
    {
        if (!Create(newName, existingFile, 0))
            File.Copy(existingFile, newName);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OfflineSet))]
internal partial class OfflineJsonContext : JsonSerializerContext;
