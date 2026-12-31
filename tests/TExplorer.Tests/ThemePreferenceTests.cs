using Xunit;

namespace TExplorer.Tests;

public sealed class ThemePreferenceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("TExplorer тест ").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void FollowsSystemUntilTheUserChooses() =>
        Assert.Equal(AppTheme.System, new MainViewModel(_dir).Theme);

    [Theory]
    [InlineData(AppTheme.System)]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void SavedChoiceSurvivesRestart(AppTheme theme)
    {
        new MainViewModel(_dir).SaveTheme(theme);
        Assert.Equal(theme, new MainViewModel(_dir).Theme);
    }

    [Theory]
    [InlineData("dark", AppTheme.Dark)]
    [InlineData("light", AppTheme.Light)]
    [InlineData("garbage", AppTheme.System)]
    [InlineData("2", AppTheme.System)]
    public void ReadsFilesOfThePreviousVersion(string content, AppTheme expected)
    {
        File.WriteAllText(Path.Combine(_dir, "theme.preference"), content);
        Assert.Equal(expected, new MainViewModel(_dir).Theme);
    }
}
