using Xunit;

namespace TExplorer.Tests;

public sealed class OfflineLibraryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("texplorer-tests-").FullName;
    private string Root => Path.Combine(_dir, "offline");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static OfflineFile Track(long id, int topic = 0) =>
        new(id, topic, "", $"Песня {id}.mp3", "Аудио", ".mp3", "audio/mpeg", 3, Now, "", 0, 0, 60, "Певец — Песня", null);

    private string Source(string text)
    {
        var path = Path.Combine(_dir, Guid.NewGuid() + ".mp3");
        File.WriteAllText(path, text);
        return path;
    }

    private OfflineLibrary Open()
    {
        var library = new OfflineLibrary(Root);
        library.Load();
        return library;
    }

    [Fact]
    public async Task FilesSurviveCleaningTheCacheAndARestart()
    {
        var library = Open();
        var set = library.Add(-100, 0, 3, "Музыка", null, "Музыка");
        var (first, second, cover) = (Source("one"), Source("two"), Source("jpg"));
        await library.PutAsync(set, Track(1), first, "Песня.mp3", cover);
        await library.PutAsync(set, Track(2), second, "Песня.mp3", null);
        library.Save(set);
        foreach (var cached in new[] { first, second, cover })
            File.Delete(cached); // What cleaning the cache does.

        var files = Open().FilesOf(-100, 0);
        Assert.Equal([2L, 1L], files.Select(f => f.File.MessageId));
        Assert.Equal(["Песня (1).mp3", "Песня.mp3"], files.Select(f => f.File.File));
        Assert.Equal("one", File.ReadAllText(files[1].Set.PathOf(files[1].File)));
        Assert.True(File.Exists(files[1].Set.CoverOf(files[1].File)));
    }

    [Fact]
    public async Task AFileDeletedByHandCountsAsMissing()
    {
        var library = Open();
        var set = library.Add(5, 0, 3, "Чат", null, "Чат");
        await library.PutAsync(set, Track(1), Source("a"), "a.mp3", null);
        Assert.NotNull(library.FindFile(5, 1));
        File.Delete(set.PathOf(set.Files[0]));
        Assert.Null(library.FindFile(5, 1));
        Assert.Empty(library.FilesOf(5, 0));

        await library.PutAsync(set, Track(1), Source("b"), "a.mp3", null);
        Assert.Single(set.Files);
        Assert.Equal("a.mp3", set.Files[0].File);
    }

    [Fact]
    public async Task ATopicAlsoSeesTheFilesOfTheWholeForum()
    {
        var library = Open();
        var forum = library.Add(-7, 0, 0, "Форум", null, "Форум");
        await library.PutAsync(forum, Track(1, topic: 2), Source("a"), "a.mp3", null);
        await library.PutAsync(forum, Track(2, topic: 3), Source("b"), "b.mp3", null);
        var topic = library.Add(-7, 2, 3, "Форум", "Тема", "Тема");
        await library.PutAsync(topic, Track(1, topic: 2), Source("a"), "a.mp3", null);
        Assert.Equal([1L], library.FilesOf(-7, 2).Select(f => f.File.MessageId));
    }

    [Fact]
    public async Task DroppedAndDeletedFilesLeaveTheDisk()
    {
        var library = Open();
        var set = library.Add(5, 0, 3, "Чат", null, "Чат");
        await library.PutAsync(set, Track(1), Source("a"), "a.mp3", null);
        await library.PutAsync(set, Track(2), Source("b"), "b.mp3", null);
        library.Drop(set, 1);
        Assert.Equal(["b.mp3"], Directory.GetFiles(set.FilesPath).Select(Path.GetFileName));

        using (File.Open(set.PathOf(set.Files[0]), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(library.Delete(set));
        Assert.True(library.Delete(set));
        library.Save(set); // A late save must not bring it back.
        Assert.False(Directory.Exists(set.Directory));
        Assert.Empty(Open().Sets);
    }

    [Fact]
    public void ADamagedIndexDoesNotHideTheOthers()
    {
        Open().Add(1, 0, 0, "Хороший", null, "a");
        Directory.CreateDirectory(Path.Combine(Root, "bad"));
        File.WriteAllText(Path.Combine(Root, "bad", "index.json"), "{");
        Assert.Equal("Хороший", Assert.Single(Open().Sets).Title);
    }

    private static Func<long, Task<(IReadOnlyList<long>, long, bool)>> Pages(List<long> read, int count) => from =>
    {
        read.Add(from);
        var start = from == 0 ? count : from - 1;
        IReadOnlyList<long> page = Enumerable.Range(0, 10).Select(i => start - i).Where(i => i > 0).ToList();
        return Task.FromResult((page, page.Count > 0 ? page[^1] : from, page.Count > 0));
    };

    [Fact]
    public async Task AQuickCheckStopsWhereNothingIsNew()
    {
        var read = new List<long>();
        var scan = await OfflineRules.ScanAsync(Pages(read, 100), i => i, i => i <= 97, full: false);
        Assert.Equal([100L, 99L, 98L], scan.Fresh);
        Assert.False(scan.ReachedEnd);
        Assert.Equal(2, read.Count);
    }

    [Fact]
    public async Task AFullCheckFindsGapsAndSeesEverything()
    {
        var scan = await OfflineRules.ScanAsync(Pages([], 100), i => i, i => i != 3, full: true);
        Assert.Equal([3L], scan.Fresh);
        Assert.Equal(100, scan.Seen.Count);
        Assert.True(scan.ReachedEnd);
    }

    [Fact]
    public void FullChecksAreDailyAndSomeRoomStaysFree()
    {
        Assert.True(OfflineRules.NeedsFullScan(new OfflineSet(), Now));
        Assert.False(OfflineRules.NeedsFullScan(new OfflineSet { IsComplete = true, FullCheckAt = Now.AddHours(-5) }, Now));
        Assert.True(OfflineRules.NeedsFullScan(new OfflineSet { IsComplete = true, FullCheckAt = Now.AddHours(-25) }, Now));
        Assert.True(OfflineRules.Fits(1L << 30, 2L << 30));
        Assert.False(OfflineRules.Fits((1L << 30) + 1, 2L << 30));
    }
}
