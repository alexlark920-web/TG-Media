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
}
