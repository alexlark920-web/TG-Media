using Xunit;

namespace TExplorer.Tests;

public sealed class PlayQueueTests
{
    private static PlayQueue<string, string> Queue(string tracks, int index, bool shuffle = false)
    {
        var queue = new PlayQueue<string, string>(t => t, new Random(7));
        queue.SetShuffle(shuffle);
        queue.Start(tracks.Select(c => c.ToString()).ToList(), index);
        return queue;
    }

    [Fact]
    public void PlaysInOrderAndWrapsOnlyWhenRepeating()
    {
        var queue = Queue("abc", 1);
        Assert.Equal(2, queue.Next());
        Assert.Equal(0, queue.Next());
        Assert.Equal(2, queue.Previous());

        queue.Repeat = RepeatMode.Off;
        Assert.Equal(-1, queue.Next());
        Assert.Equal("c", queue.Current);
    }

    [Fact]
    public void RepeatOneAppliesWhenATrackEndsButNotToTheButton()
    {
        var queue = Queue("abc", 0);
        queue.Repeat = RepeatMode.One;
        Assert.Equal(0, queue.Next(ended: true));
        Assert.Equal(1, queue.Next());
    }

    [Fact]
    public void ShufflePlaysEveryTrackOnceAndPreviousReturnsToWhatWasHeard()
    {
        var queue = Queue("abcdefgh", 3, shuffle: true);
        var heard = new List<int> { queue.CurrentIndex };
        for (var i = 0; i < 7; i++)
            heard.Add(queue.Next());

        Assert.Equal(3, heard[0]);
        Assert.Equal(Enumerable.Range(0, 8), heard.Order());
        Assert.Equal(heard[6], queue.Previous());
        Assert.Equal(heard[7], queue.Next());
        Assert.NotEqual(heard[7], queue.Next());
    }

    [Fact]
    public void ChosenTrackDoesNotDropTheRestOfAShuffledQueue()
    {
        var queue = Queue("abcdefgh", 0, shuffle: true);
        var heard = new List<int> { 0, queue.Next() };
        var chosen = Enumerable.Range(0, 8).Except(heard).Last();
        queue.MoveTo(chosen);
        heard.Add(queue.CurrentIndex);
        for (var i = 0; i < 5; i++)
            heard.Add(queue.Next());

        Assert.Equal(chosen, heard[2]);
        Assert.Equal(Enumerable.Range(0, 8), heard.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadingMoreTracksKeepsTheCurrentOneAndAddsTheRest(bool shuffle)
    {
        var queue = Queue("abc", 1, shuffle);
        Assert.True(queue.Update(["x", "a", "b", "c", "y"]));
        Assert.Equal("b", queue.Current);

        var heard = new HashSet<string> { "b" };
        for (var i = 0; i < 4; i++)
            heard.Add(queue.Items[queue.Next()]);
        Assert.Equal(5, heard.Count);
    }

    [Fact]
    public void ListWithoutTheCurrentTrackIsIgnored()
    {
        var queue = Queue("abc", 1);
        Assert.False(queue.Update(["a", "c"]));
        Assert.Equal("b", queue.Current);
        Assert.False(new PlayQueue<string, string>(t => t).Update(["a"]));
    }

    [Fact]
    public void SwitchingShuffleKeepsTheTrack()
    {
        var queue = Queue("abcdef", 4);
        queue.SetShuffle(true);
        Assert.Equal(4, queue.CurrentIndex);
        queue.Next();
        var current = queue.CurrentIndex;
        queue.SetShuffle(false);
        Assert.Equal((current + 1) % 6, queue.Next());
    }
}

public sealed class SectionGeometryTests
{
    // Three columns of 100x50 with gaps of 10. Sections: 0-3 (rows at 30, 90), 4-5 (header 150, row 180), 6-9 (header 240, rows 270, 330).
    private static readonly FileGridGeometry Grid = new(10, 320, 100, 50, 10, [0, 4, 6], 30);

    [Fact]
    public void SectionsStartOnANewRowUnderAHeader()
    {
        Assert.Equal([0d, 150d, 240d], Grid.HeaderTops);
        Assert.Equal((0d, 90d), Grid.PositionOf(3));
        Assert.Equal((0d, 180d), Grid.PositionOf(4));
        Assert.Equal((110d, 270d), Grid.PositionOf(7));
        Assert.Equal(380, Grid.Height);
    }

    // The gallery sorted by size has no months: placing a header for it crashed the window.
    [Fact]
    public void ListWithoutSectionsHasNoHeaders() =>
        Assert.Empty(new FileGridGeometry(10, 320, 100, 0, 2, [], 44).HeaderTops);

    [Fact]
    public void HeadersAndEmptyCellsAreNotItems()
    {
        Assert.Equal(-1, Grid.IndexAt(20, 10));
        Assert.Equal(-1, Grid.IndexAt(120, 100));
        Assert.Equal(-1, Grid.IndexAt(20, 160));
        Assert.Equal(5, Grid.IndexAt(120, 190));
        for (var i = 0; i < Grid.Count; i++)
        {
            var (x, y) = Grid.PositionOf(i);
            Assert.Equal(i, Grid.IndexAt(x + 1, y + 1));
        }
    }

    [Fact]
    public void ArrowsCrossSectionsInTheSameColumn()
    {
        Assert.Equal(3, Grid.Move(2, FileListMove.Down, 100));
        Assert.Equal(4, Grid.Move(3, FileListMove.Down, 100));
        Assert.Equal(7, Grid.Move(5, FileListMove.Down, 100));
        Assert.Equal(5, Grid.Move(8, FileListMove.Up, 100));
        Assert.Equal(3, Grid.Move(5, FileListMove.Up, 100));
        Assert.Equal(6, Grid.Move(5, FileListMove.Right, 100));
        Assert.Equal(9, Grid.Move(0, FileListMove.PageDown, 1000));
    }

    [Fact]
    public void VisibleItemsAndRubberBandSpanSections()
    {
        Assert.Equal((3, 5), Grid.ItemsIn(95, 200));
        Assert.Equal((4, 3), Grid.ItemsIn(155, 170));
        Assert.Equal((0, 9), Grid.ItemsIn(0, 1000));
        Assert.Equal([3, 4], Grid.IndexesIn(0, 100, 50, 200));
    }

    [Fact]
    public void ZeroHeightMeansSquareItems() => Assert.Equal(100, new FileGridGeometry(3, 320, 100, 0, 10).ItemHeight);
}

public sealed class ChatModeTests
{
    [Fact]
    public void MonthsFollowTheOrderOfTheFiles()
    {
        DateTime[] dates = [new(2026, 10, 5), new(2026, 10, 1), new(2026, 9, 30), new(2025, 9, 30)];
        Assert.Equal(
            [new FileSection(0, "Октябрь 2026"), new FileSection(2, "Сентябрь 2026"), new FileSection(3, "Сентябрь 2025")],
            ChatModes.Months(dates));
        Assert.Empty(ChatModes.Months([]));
    }

    [Fact]
    public void GalleryTakesAMiddlePhotoSize()
    {
        Assert.Equal(1, ChatModes.PreviewSize([(90, 60), (320, 213), (1280, 853)]));
        Assert.Equal(1, ChatModes.PreviewSize([(60, 90), (200, 300)]));
        Assert.Equal(0, ChatModes.PreviewSize([(90, 60)]));
    }

    [Theory]
    [InlineData("", "03 Intro", "")]
    [InlineData("Intro", "Intro", "")]
    [InlineData("Band — Intro — live", "Intro — live", "Band")]
    public void TrackTextFallsBackToTheFileName(string tag, string title, string performer) =>
        Assert.Equal((title, performer), ChatModes.TrackText("03 Intro.mp3", tag));

    [Theory]
    [InlineData("Kuzma_Skryabin_-_Some_Song_(Skryabin_cover).mp3", "", "Some Song (Skryabin cover)", "Kuzma Skryabin")]
    [InlineData("Band - Song.mp3", "", "Song", "Band")]
    [InlineData("03. Band - Song - live.mp3", "", "Song - live", "Band")]
    [InlineData("03 - Intro.mp3", "", "03 - Intro", "")] // A number is nobody's name.
    [InlineData("30 Seconds to Mars - Hurricane.mp3", "", "Hurricane", "30 Seconds to Mars")]
    [InlineData("03 Intro.mp3", "", "03 Intro", "")]
    [InlineData("___.mp3", "", "___", "")]
    [InlineData("a.mp3", "Band_-_Some_Song", "Some Song", "Band")] // The file name stands in the tag.
    [InlineData("a.mp3", "Some_Band — Some_Song", "Some Song", "Some Band")]
    [InlineData("a.mp3", "Song - Acoustic", "Song - Acoustic", "")] // Written by a person: left as it is.
    [InlineData("a.mp3", "Band — My _song_", "My _song_", "Band")]
    public void ATrackWithoutTagsIsShownByItsFileName(string file, string tag, string title, string performer) =>
        Assert.Equal((title, performer), ChatModes.ShownTrack(file, tag));

    [Fact]
    public void Times()
    {
        Assert.Equal("4:07", ChatModes.Clock(TimeSpan.FromSeconds(247)));
        Assert.Equal("1:00:05", ChatModes.Clock(TimeSpan.FromSeconds(3605)));
        Assert.Equal("26 ч 3 мин", ChatModes.TotalTime(26 * 3600 + 3 * 60 + 5));
    }

    [Fact]
    public void ModeOfAChatIsRememberedAndOldSettingsStillOpen()
    {
        var folder = Directory.CreateTempSubdirectory("texplorer-test").FullName;
        try
        {
            var vm = new MainViewModel(folder);
            File.WriteAllText(Path.Combine(folder, "view.preferences"), """{"sortIndex":3,"viewModeIndex":2}""");
            var old = vm.ReadViewPreferences();
            Assert.Equal((3, 2, 1, 1d), (old.SortIndex, old.ViewModeIndex, old.GallerySize, old.Volume));

            Assert.True(old.ShowsArchive); // Files of older versions know nothing about it.
            vm.SaveViewPreferences(old with { ShowsArchive = false, ChatModes = new() { ["-100:0"] = 2 }, Volume = 0.4, ChatList = "folder:7" });
            var saved = new MainViewModel(folder).ReadViewPreferences();
            Assert.False(saved.ShowsArchive);
            Assert.Null(old.ChatList);
            Assert.Equal("folder:7", saved.ChatList);
            Assert.Equal(2, saved.ChatModes!["-100:0"]);
            Assert.Equal(0.4, saved.Volume);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TracksLeftGrowWithTheQueue(bool shuffle)
    {
        var queue = new PlayQueue<int, int>(i => i, new Random(1));
        Assert.Equal(0, queue.Remaining);
        queue.SetShuffle(shuffle);
        queue.Start([1, 2, 3], 0);
        Assert.Equal(2, queue.Remaining);
        queue.Next();
        queue.Next();
        Assert.Equal(0, queue.Remaining);
        var last = queue.Current;
        queue.Update([1, 2, 3, 4, 5]);
        Assert.Equal(last, queue.Current);
        Assert.Equal(2, queue.Remaining);
        queue.Next();
        Assert.InRange(queue.Current, 4, 5); // What has just come is played, not a repeat.
    }

    [Fact]
    public void ShufflingWhileTheListIsLoadingPlaysEveryTrackOnceFromAllOfIt()
    {
        var queue = new PlayQueue<int, int>(i => i, new Random(1));
        queue.SetShuffle(true);
        queue.Start(Enumerable.Range(0, 100).ToList(), 40);
        for (var loaded = 200; loaded <= 1000; loaded += 100)
            queue.Update(Enumerable.Range(0, loaded).ToList());

        var heard = new List<int> { queue.Current };
        while (queue.Remaining > 0)
        {
            queue.Next();
            heard.Add(queue.Current);
        }
        Assert.Equal(1000, heard.Distinct().Count());
        Assert.Equal(1000, heard.Count);
        Assert.InRange(heard.Take(200).Count(i => i >= 500), 60, 140); // The old half of the channel is not left for the end.
    }
}
