using Xunit;

namespace TExplorer.Tests;

public class StreamWindowTests
{
    [Theory]
    [InlineData(0, 262144, 0, 262144, 262144)]
    [InlineData(0, 262144, 0, 175000, 0)] // A short answer broke tracks from YouTube Music.
    [InlineData(5767168, 70431, 5767168, 7832, 0)]
    [InlineData(5767168, 70431, 5767168, 70431, 70431)]
    [InlineData(100, 50, 200, 500, 0)]
    [InlineData(700, 50, 200, 500, 0)]
    [InlineData(100, 0, 0, 500, 0)]
    public void OnlyWholeRequestsAreAnswered(long position, int wanted, long offset, long downloaded, int expected) =>
        Assert.Equal(expected, StreamWindow.Readable(position, wanted, offset, downloaded));
}
