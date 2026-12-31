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

    [Theory]
    [InlineData("Personal", "Private")]
    [InlineData("Group chats", "Groups")]
    [InlineData("Channels", "Channels")]
    [InlineData("Work", "Work")]
    [InlineData("Bots", "Bots")]
    [InlineData("💼 Рабочие чаты", "Work")]
    [InlineData("Личные", "Private")]
    [InlineData("Party", null)]
    public void AFolderWithoutAnIconGetsOneFromItsTitle(string title, string? expected)
    {
        foreach (var icon in new[] { null, "", "Custom" })
            Assert.Equal(FolderIcons.Glyph(expected), FolderIcons.Choose(icon, title, ["Bots", "Groups"]));
    }

    [Fact]
    public void TheChosenIconWinsAndTheChatsDecideLast()
    {
        Assert.Equal(FolderIcons.Glyph("Cat"), FolderIcons.Choose("Cat", "Work", []));
        Assert.Equal(FolderIcons.Glyph("Channels"), FolderIcons.Choose("Custom", "Разное", ["Channels", "Channels"]));
        Assert.Equal(FolderIcons.Default, FolderIcons.Choose("Custom", "Разное", ["Channels", "Bots"]));
        Assert.Equal(FolderIcons.Default, FolderIcons.Choose("Custom", "", []));
    }
}
