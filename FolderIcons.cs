namespace TExplorer;

/// <summary>
/// Maps a TDLib chatFolderIcon name to a glyph present in both Segoe Fluent Icons and Segoe MDL2 Assets.
/// Cat, Crown, Flower and Party have no matching glyph, so the closest one is used.
/// </summary>
internal static class FolderIcons
{
    public const string Default = "\uE8B7";

    public static string Glyph(string? iconName) => iconName switch
    {
        "All" => "\uE8BD",
        "Unread" => "\uE715",
        "Unmuted" => "\uEA8F",
        "Bots" => "\uE99A",
        "Channels" => "\uE789",
        "Groups" => "\uE716",
        "Private" => "\uE77B",
        "Custom" => Default,
        "Setup" => "\uE9D5",
        "Cat" => "\uE76E",
        "Crown" => "\uE735",
        "Favorite" => "\uE734",
        "Flower" => "\uE706",
        "Game" => "\uE7FC",
        "Home" => "\uE80F",
        "Love" => "\uEB51",
        "Mask" => "\uE899",
        "Party" => "\uECAD",
        "Sport" => "\uE805",
        "Study" => "\uE7BE",
        "Trade" => "\uE9D2",
        "Travel" => "\uE709",
        "Work" => "\uE821",
        "Airplane" => "\uE724",
        "Book" => "\uE82D",
        "Light" => "\uEA80",
        "Like" => "\uE8E1",
        "Money" => "\uE8C7",
        "Note" => "\uE8D6",
        "Palette" => "\uE790",
        _ => Default
    };
}
