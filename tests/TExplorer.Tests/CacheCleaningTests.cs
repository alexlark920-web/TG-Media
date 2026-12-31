using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public sealed class CacheCleaningTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("texplorer-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData(0, 1000, false)]
    [InlineData(1, 23, false)]
    [InlineData(1, 24, true)]
    [InlineData(3, 71, false)]
    [InlineData(3, 72, true)]
    [InlineData(7, 168, true)]
    [InlineData(30, 719, false)]
    [InlineData(30, 720, true)]
    public void CleaningIsDueAfterTheChosenDays(int days, int hoursAgo, bool expected) =>
        Assert.Equal(expected, CacheCleaning.IsDue(days, Now.AddHours(-hoursAgo), Now));

    [Theory]
    [InlineData(0, long.MaxValue, false)]
    [InlineData(1, 1073741823, false)]
    [InlineData(1, 1073741824, true)]
    [InlineData(50, 53687091200, true)]
    public void LimitIsInGigabytes(int limit, long bytes, bool expected) => Assert.Equal(expected, CacheCleaning.IsOverLimit(limit, bytes));

    [Fact]
    public void UnknownValueMeansOff()
    {
        Assert.Equal(7, CacheCleaning.Known(7, CacheCleaning.Days));
        Assert.Equal(0, CacheCleaning.Known(-1, CacheCleaning.Days));
        Assert.Equal(0, CacheCleaning.Known(3, CacheCleaning.Limits));
    }

    [Fact]
    public void OnlyARealAnswerHasASize()
    {
        Assert.Equal(12L, CacheCleaning.ReadFilesSize(JsonDocument.Parse("""{"files_size":12}""").RootElement));
        Assert.Null(CacheCleaning.ReadFilesSize(JsonDocument.Parse("""{"@type":"error"}""").RootElement));
    }

    [Fact]
    public void RulesSurviveRestartAndAreOffInOldFiles()
    {
        File.WriteAllText(Path.Combine(_dir, "view.preferences"), """{"sortIndex":2,"viewModeIndex":1}""");
        var old = new MainViewModel(_dir).ReadViewPreferences();
        Assert.Equal((0, 0, null), (old.CacheDays, old.CacheLimitGb, old.CacheCleanedAt));

        new MainViewModel(_dir).SaveViewPreferences(old with { CacheDays = 3, CacheLimitGb = 5, CacheCleanedAt = Now });
        var saved = new MainViewModel(_dir).ReadViewPreferences();
        Assert.Equal((3, 5, Now), (saved.CacheDays, saved.CacheLimitGb, saved.CacheCleanedAt));
    }
}
