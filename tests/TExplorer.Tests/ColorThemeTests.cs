using Xunit;

namespace TExplorer.Tests;

public sealed class ColorThemeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("TExplorer тест ").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    public static TheoryData<string, bool> Tinted()
    {
        var data = new TheoryData<string, bool>();
        foreach (var theme in ColorThemes.All.Where(t => !t.FollowsWindows))
        {
            data.Add(theme.Id, false);
            data.Add(theme.Id, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Tinted))]
    public void TextIsReadableOnEverySurface(string id, bool dark)
    {
        var theme = ColorThemes.Find(id);
        // MutedBrush of App.xaml, the palest colour used for whole sentences.
        var text = dark ? 0xA7B0C0u : 0x5C6678u;
        foreach (var key in new[] { "CanvasBrush", "SidebarBrush", "CardBrush", "CardHoverBrush", "SubtleBrush" })
        {
            var surface = theme.Surface(key, dark)!.Value;
            Assert.True(ColorThemes.Contrast(text, surface) >= 4.5, $"{key}: {ColorThemes.Contrast(text, surface):0.00}");
        }
    }

    [Theory]
    [MemberData(nameof(Tinted))]
    public void AccentIsVisibleAndItsTextReadable(string id, bool dark)
    {
        var theme = ColorThemes.Find(id);
        Assert.True(ColorThemes.Contrast(dark ? 0x000000u : 0xFFFFFFu, theme.Accent(dark)) >= 4.5);
        Assert.True(ColorThemes.Contrast(theme.Accent(dark), theme.Surface("CardBrush", dark)!.Value) >= 3);
    }

    [Fact]
    public void UnknownNamesMeanTheWindowsTheme()
    {
        Assert.True(ColorThemes.Find(null).FollowsWindows);
        Assert.True(ColorThemes.Find("from a newer version").FollowsWindows);
        Assert.Null(ColorThemes.Find(null).Surface("CanvasBrush", true));
        Assert.Equal(ColorThemes.All.Count, ColorThemes.All.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void ContrastAndMixAreCorrect()
    {
        Assert.Equal(21, ColorThemes.Contrast(0x000000, 0xFFFFFF), 3);
        Assert.Equal(4.54, ColorThemes.Contrast(0x767676, 0xFFFFFF), 2);
        Assert.Equal(0x804000u, ColorThemes.Mix(0xFF0000, 0x008000, 0.5));
    }

    [Fact]
    public void ChoiceSurvivesRestartAndOldFilesStillOpen()
    {
        var file = Path.Combine(_dir, "view.preferences");
        File.WriteAllText(file, """{"sortIndex":2,"viewModeIndex":1,"gallerySize":2,"volume":0.5}""");
        var old = new MainViewModel(_dir).ReadViewPreferences();
        Assert.Null(old.ColorTheme);
        Assert.Equal(2, old.SortIndex);

        new MainViewModel(_dir).SaveViewPreferences(old with { ColorTheme = "mint" });
        Assert.Equal("mint", new MainViewModel(_dir).ReadViewPreferences().ColorTheme);
    }

    // A colour written into the code would not follow the themes, and nothing would check its contrast.
    [Fact]
    public void TheAppTakesColoursOnlyFromTheTheme()
    {
        var here = Path();
        var root = Directory.GetParent(System.IO.Path.GetDirectoryName(here)!)!.Parent!.FullName;
        var guilty = Directory.GetFiles(root, "*.cs").Where(f => File.ReadAllText(f).Contains("Brush(\"#")).Select(System.IO.Path.GetFileName);
        Assert.Empty(guilty);

        // Colors.Transparent is a transparent white: a button that fades from it to its hover colour flashes.
        var flashing = Directory.GetFiles(root, "*.cs")
            .Where(f => System.IO.Path.GetFileName(f) != "PhotoViewer.cs") // White on black there.
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f),
                @"new Button\s*\{[^;]*?\bBackground = [^,;]*Colors\.Transparent|\(\(Grid\)\S+Content\)\.Background = [^;]*Colors\.Transparent"))
            .Select(System.IO.Path.GetFileName);
        Assert.Empty(flashing);

        static string Path([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
    }
}
