using Xunit;

namespace TExplorer.Tests;

public sealed class FolderIconsTests
{
    // The values TDLib documents for chatFolderIcon.name.
    private static readonly string[] Names =
    [
        "All", "Unread", "Unmuted", "Bots", "Channels", "Groups", "Private", "Custom", "Setup", "Cat",
        "Crown", "Favorite", "Flower", "Game", "Home", "Love", "Mask", "Party", "Sport", "Study",
        "Trade", "Travel", "Work", "Airplane", "Book", "Light", "Like", "Money", "Note", "Palette"
    ];

    [Fact]
    public void EveryDocumentedNameExceptCustomHasItsOwnGlyph()
    {
        var glyphs = Names.Where(n => n != "Custom").Select(FolderIcons.Glyph).ToList();

        Assert.DoesNotContain(FolderIcons.Default, glyphs);
        Assert.Equal(glyphs.Count, glyphs.Distinct().Count());
        Assert.All(glyphs, g => Assert.Single(g));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Custom")]
    [InlineData("SomethingNew")]
    public void UnknownOrEmptyNameIsAPlainFolder(string? name) =>
        Assert.Equal(FolderIcons.Default, FolderIcons.Glyph(name));
}
