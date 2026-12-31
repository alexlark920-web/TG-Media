using Xunit;

namespace TExplorer.Tests;

public class SingleInstanceTests
{
    [Fact]
    public void ASecondStartShowsTheFirstAndANewStartAfterClosingIsItsOwn()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var shown = new AutoResetEvent(false);
        var first = SingleInstance.TryStart(folder, () => shown.Set())!;
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryStart(folder.ToUpperInvariant(), () => Assert.Fail()));
        Assert.True(shown.WaitOne(5000));
        Assert.Null(SingleInstance.TryStart(folder, () => Assert.Fail()));
        Assert.True(shown.WaitOne(5000)); // Every time, not only once.

        using var other = SingleInstance.TryStart(folder + "2", () => { });
        Assert.NotNull(other);
        first.Dispose();
        using var next = SingleInstance.TryStart(folder, () => { });
        Assert.NotNull(next);
    }
}
