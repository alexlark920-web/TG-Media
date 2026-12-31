using Xunit;

namespace TExplorer.Tests;

public class DuplicateTests
{
    private static int _next = 1;

    private static FileTraits File(string name, long size, string kind = "Документ", int seconds = 0, string performer = "", string title = "", int id = 0, int day = 1) =>
        new(id == 0 ? 1000 + _next++ : id, kind, Path.GetExtension(name).TrimStart('.'), name, size, seconds, performer, title, new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero));

    private static List<List<string>> Find(params FileTraits[] files) => Duplicates.Find(files, f => f).Select(g => g.Select(f => f.Name).ToList()).ToList();

    [Fact]
    public void ForwardedAndReloadedFilesAreFoundAndTheOldestStays()
    {
        var group = Assert.Single(Find(
            File("report (1).pdf", 5000, day: 3), File("other.pdf", 5000), File("Report.pdf", 5000, day: 2), File("report — копия.pdf", 5000, day: 4), File("report.docx", 5000)));
        Assert.Equal(["Report.pdf", "report (1).pdf", "report — копия.pdf"], group);

        Assert.Equal(["a.zip", "b.zip"], Assert.Single(Find(File("a.zip", 5_000_000), File("b.zip", 5_000_000, day: 2), File("c.zip", 5_000_001)))); // Renamed, but large.
    }

    [Fact]
    public void PhotosOfEqualSizeAreNotTheSamePhoto()
    {
        Assert.Empty(Find(File("a.jpg", 90_000, "Изображение"), File("b.jpg", 90_000, "Изображение")));
        Assert.Single(Find(File("a.jpg", 90_000, "Изображение", id: 7), File("b.jpg", 90_000, "Изображение", id: 7)));
    }

    [Fact]
    public void ASongInTwoFilesIsFoundAndTheLargerFileStays()
    {
        var group = Assert.Single(Find(
            File("small.mp3", 4_000_000, "Аудио", 200, "Queen", "One Vision"),
            File("large.flac", 30_000_000, "Аудио", 201, "QUEEN", "One vision (Remastered 2011)"),
            File("live.mp3", 6_000_000, "Аудио", 290, "Queen", "One Vision"),
            File("noname1.mp3", 3_000_000, "Аудио", 100), File("noname2.mp3", 3_100_000, "Аудио", 100)));
        Assert.Equal(["large.flac", "small.mp3"], group);
    }

    [Fact]
    public void FilesAlikeInDifferentWaysMakeOneGroup()
    {
        var group = Assert.Single(Find(
            File("1.mp3", 4_000_000, "Аудио", 200, "Queen", "One Vision", id: 5),
            File("2.mp3", 4_000_000, "Аудио", 200, id: 5), // Forwarded without its name.
            File("4.mp3", 4_000_000, "Аудио", 200, "ABBA", "Waterloo"), // Another song of the same bitrate and length.
            File("3.mp3", 5_000_000, "Аудио", 201, "Queen", "One Vision")));
        Assert.Equal(3, group.Count);
    }
}
