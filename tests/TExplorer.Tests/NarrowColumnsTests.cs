using Xunit;

namespace TExplorer.Tests;

public class NarrowColumnsTests
{
    // The table: the box, type, size, date. The type goes first, then the size, then the date.
    [Theory]
    [InlineData(1078, new int[0])] // A window of 1440.
    [InlineData(818, new int[0])] // 1180.
    [InlineData(538, new[] { 1 })] // 900.
    [InlineData(480, new[] { 1, 2 })]
    [InlineData(338, new[] { 1, 2, 3 })] // 700.
    [InlineData(100, new[] { 1, 2, 3 })] // The box stays even when nothing helps.
    public void TheNameKeepsItsRoom(double room, int[] hidden) =>
        Assert.Equal(hidden, NarrowColumns.Hidden(room, 220, [28, 150, 90, 125], [1, 2, 3], 40));

    [Theory]
    [InlineData(538, 140, 140, 1)] // 900: everything fits.
    [InlineData(400, 140, 64, 1)] // The view is an icon.
    [InlineData(338, 140, 64, 262.0 / 322)] // 700: the others shrink.
    [InlineData(338, 0, 0, 1)] // A playlist has no view box.
    [InlineData(40, 140, 64, 0)]
    public void NoFilterIsCutOff(double room, double fullView, double view, double share)
    {
        double[] others = [156, 166];
        var (shownView, shownShare) = NarrowColumns.Filters(room, others, fullView, 6);
        Assert.Equal((view, share), (shownView, shownShare));
        if (room > 76)
            Assert.True(others.Sum() * shownShare + shownView + 12 <= room + 0.001);
    }
}
