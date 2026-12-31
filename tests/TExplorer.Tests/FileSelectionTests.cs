using Xunit;

namespace TExplorer.Tests;

public sealed class FileSelectionTests
{
    private static FileSelection<int> Create(int count = 10)
    {
        var s = new FileSelection<int>();
        s.SetItems(Enumerable.Range(100, count).ToList());
        return s;
    }

    [Fact]
    public void PlainClickSelectsOnlyThatItem()
    {
        var s = Create();
        s.Click(2);
        s.Click(5);
        Assert.Equal([5], s.SelectedIndexes);
        Assert.Equal(5, s.CurrentIndex);
    }

    [Fact]
    public void CtrlClickAddsAndRemoves()
    {
        var s = Create();
        s.Click(2);
        s.Click(5, ctrl: true);
        s.Click(2, ctrl: true);
        Assert.Equal([5], s.SelectedIndexes);
    }

    [Fact]
    public void ShiftClickIsAlwaysMeasuredFromTheAnchor()
    {
        var s = Create();
        s.Click(4);
        s.Click(7, shift: true);
        Assert.Equal([4, 5, 6, 7], s.SelectedIndexes);
        s.Click(2, shift: true);
        Assert.Equal([2, 3, 4], s.SelectedIndexes);
    }

    [Fact]
    public void CtrlShiftAddsARangeToTheSelection()
    {
        var s = Create();
        s.Click(0);
        s.Click(4, ctrl: true);
        s.Click(6, ctrl: true, shift: true);
        Assert.Equal([0, 4, 5, 6], s.SelectedIndexes);
    }

    [Fact]
    public void CtrlArrowMovesWithoutSelecting()
    {
        var s = Create();
        s.Click(1);
        s.MoveTo(2, ctrl: true);
        s.MoveTo(3, ctrl: true);
        Assert.Equal([1], s.SelectedIndexes);
        Assert.Equal(3, s.CurrentIndex);
        s.Toggle(3);
        Assert.Equal([1, 3], s.SelectedIndexes);
    }

    [Fact]
    public void ShiftArrowGrowsAndShrinks()
    {
        var s = Create();
        s.Click(3);
        s.MoveTo(4, shift: true);
        s.MoveTo(5, shift: true);
        s.MoveTo(4, shift: true);
        Assert.Equal([3, 4], s.SelectedIndexes);
    }

    [Fact]
    public void SelectionFollowsItemsWhenSortedAndDropsMissingOnes()
    {
        var s = Create(4);
        s.Click(0);
        s.Click(3, ctrl: true);
        s.SetItems([103, 102, 101]);
        Assert.Equal([0], s.SelectedIndexes);
        Assert.Equal(0, s.CurrentIndex);
        s.SetItems([]);
        Assert.Equal(0, s.Count);
        Assert.Equal(-1, s.CurrentIndex);
    }

    [Fact]
    public void BandInvertsWhatWasSelectedAtItsStart()
    {
        var s = Create();
        s.Click(1);
        s.Click(2, ctrl: true);
        var start = s.Snapshot();
        s.SelectByBand(start, [2, 3, 4]);
        Assert.Equal([1, 3, 4], s.SelectedIndexes);
        s.SelectByBand(start, [3]);
        Assert.Equal([1, 2, 3], s.SelectedIndexes);
        s.SelectByBand(new HashSet<int>(), [6, 7]);
        Assert.Equal([6, 7], s.SelectedIndexes);
    }

    [Fact]
    public void SelectAllAndClear()
    {
        var s = Create(3);
        s.SelectAll();
        Assert.Equal(3, s.Count);
        s.Clear();
        Assert.Equal(0, s.Count);
        Assert.Equal(0, s.CurrentIndex);
    }

    [Fact]
    public void IgnoresIndexesOutsideTheList()
    {
        var s = Create(2);
        s.Click(-1);
        s.Click(2, shift: true);
        s.MoveTo(9);
        Assert.Equal(0, s.Count);
    }
}

public sealed class FileGridGeometryTests
{
    // 3 columns of 100 with gaps of 10; 8 items make rows of 3, 3 and 2.
    private static readonly FileGridGeometry Grid = new(8, 320, 100, 50, 10);
    private static readonly FileGridGeometry Table = new(20, 500, 0, 40, 2);

    [Fact]
    public void ComputesColumnsAndSizes()
    {
        Assert.Equal((3, 3, 100d, 170d), (Grid.Columns, Grid.Rows, Grid.ItemWidth, Grid.Height));
        Assert.Equal((1, 20, 500d), (Table.Columns, Table.Rows, Table.ItemWidth));
        Assert.Equal(1, new FileGridGeometry(5, 60, 100, 50, 10).Columns);
        Assert.Equal(0, new FileGridGeometry(0, 320, 100, 50, 10).Height);
    }

    [Fact]
    public void HitTestAgreesWithPositions()
    {
        for (var i = 0; i < Grid.Count; i++)
        {
            var (x, y) = Grid.PositionOf(i);
            Assert.Equal(i, Grid.IndexAt(x, y));
            Assert.Equal(i, Grid.IndexAt(x + Grid.ItemWidth - 1, y + Grid.ItemHeight - 1));
        }
        Assert.Equal(-1, Grid.IndexAt(105, 10));
        Assert.Equal(-1, Grid.IndexAt(10, 55));
        Assert.Equal(-1, Grid.IndexAt(250, 130));
        Assert.Equal(-1, Grid.IndexAt(-1, 10));
    }

    [Fact]
    public void BandCoversTouchedItemsInAnyDirection()
    {
        Assert.Equal([0, 1, 3, 4], Grid.IndexesIn(50, 25, 150, 80));
        Assert.Equal([0, 1, 3, 4], Grid.IndexesIn(150, 80, 50, 25));
        Assert.Empty(Grid.IndexesIn(102, 0, 108, 200));
        Assert.Equal([6, 7], Grid.IndexesIn(0, 165, 320, 900));
    }

    [Theory]
    [InlineData(4, FileListMove.Up, 1)]
    [InlineData(1, FileListMove.Up, 1)]
    [InlineData(4, FileListMove.Down, 7)]
    [InlineData(5, FileListMove.Down, 7)]
    [InlineData(6, FileListMove.Down, 6)]
    [InlineData(2, FileListMove.Right, 3)]
    [InlineData(0, FileListMove.Left, 0)]
    [InlineData(7, FileListMove.PageUp, 1)]
    [InlineData(1, FileListMove.PageDown, 7)]
    [InlineData(3, FileListMove.Home, 0)]
    [InlineData(3, FileListMove.End, 7)]
    [InlineData(-1, FileListMove.Down, 0)]
    internal void MovesInAGrid(int from, FileListMove move, int expected) =>
        Assert.Equal(expected, Grid.Move(from, move, 125));

    [Fact]
    public void SideArrowsDoNothingInATable()
    {
        Assert.Equal(5, Table.Move(5, FileListMove.Right, 400));
        Assert.Equal(14, Table.Move(5, FileListMove.PageDown, 400));
    }

    [Theory]
    [InlineData("Изображение", "", MediaType.Photo)]
    [InlineData("Видеокружок", "video/mp4", MediaType.Video)]
    [InlineData("Документ", "image/PNG", MediaType.Photo)]
    [InlineData("Документ", "audio/mpeg", MediaType.Audio)]
    [InlineData("Документ", "application/pdf", MediaType.None)]
    [InlineData("Документ", "image/vnd.adobe.photoshop", MediaType.None)]
    internal void ViewerOpensOnlyMedia(string kind, string mime, MediaType expected) =>
        Assert.Equal(expected, MediaTypeRules.Of(kind, mime));
}
