using System.Runtime.InteropServices;
using Xunit;

namespace TExplorer.Tests;

public class TaskbarButtonsTests
{
    [Fact]
    public void AButtonHasTheSizeThatWindowsExpects()
    {
        Assert.Equal(552, Marshal.SizeOf<TaskbarButtons.ThumbButton>());
        Assert.Equal(544, (int)Marshal.OffsetOf<TaskbarButtons.ThumbButton>("Flags"));
    }

    [Theory]
    [InlineData("\uE768", false)]
    [InlineData("\uE769", true)]
    [InlineData("\uE892", false)]
    [InlineData("\uE893", true)]
    public void AnIconIsASignOnNothing(string glyph, bool isDark)
    {
        var pixels = TaskbarButtons.DrawGlyph(glyph, 24, isDark);
        Assert.InRange(pixels.Count(p => p >> 24 > 200), 20, 400);
        Assert.Equal(0u, pixels[0] >> 24);
        Assert.Equal(0u, pixels[^1] >> 24);
        Assert.All(pixels, p => Assert.Equal(isDark ? 0u : 0xFFFFFFu, p & 0xFFFFFF));
    }
}
