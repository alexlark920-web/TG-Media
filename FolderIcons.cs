namespace TExplorer;

/// <summary>
/// Maps a TDLib chatFolderIcon name to a glyph present in both Segoe Fluent Icons and Segoe MDL2 Assets.
/// Cat, Crown, Flower and Party have no matching glyph, so the closest one is used.
/// </summary>
internal static class FolderIcons
{
    public const string Default = "\uE8B7";

    // Beginnings of words. The first match wins, so "Рабочие чаты" is work and not groups.
    private static readonly (string Icon, string[] Words)[] Titles =
    [
        ("Work", ["work", "job", "office", "business", "работ", "рабоч", "офис", "бизнес"]),
        ("Bots", ["bot", "бот"]),
        ("Channels", ["channel", "news", "канал", "новост"]),
        ("Private", ["personal", "private", "direct", "лично", "личны", "персонал"]),
        ("Study", ["study", "school", "university", "course", "учеб", "учёб", "школ", "универ", "курс"]),
        ("Home", ["home", "family", "дом", "семь", "семей"]),
        ("Travel", ["travel", "trip", "путешеств", "поезд", "отпуск"]),
        ("Money", ["money", "finance", "bank", "деньг", "финанс", "банк"]),
        ("Trade", ["trade", "trading", "crypto", "трейд", "крипт", "инвест"]),
        ("Game", ["game", "gaming", "игр"]),
        ("Sport", ["sport", "football", "спорт", "футбол"]),
        ("Book", ["book", "книг"]),
        ("Palette", ["theme", "design", "art", "тем", "дизайн", "искусств"]),
        ("Favorite", ["favorite", "favourite", "избранн"]),
        ("Unread", ["unread", "непрочит"]),
        ("Groups", ["group", "chat", "групп", "чат", "бесед"])
    ];

    /// <summary>
    /// Telegram names an icon only when it was chosen by hand or follows from the rules of the folder. For the others it is
    /// guessed: from the title, then from the chats when they are all of one kind.
    /// </summary>
    /// <param name="kinds">An icon name for each chat of the folder.</param>
    public static string Choose(string? iconName, string title, IEnumerable<string> kinds)
    {
        if (Glyph(iconName) != Default)
            return Glyph(iconName);
        var words = title.Split(title.Where(c => !char.IsLetter(c)).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries);
        foreach (var (icon, beginnings) in Titles)
            if (words.Any(w => beginnings.Any(b => w.StartsWith(b, StringComparison.OrdinalIgnoreCase))))
                return Glyph(icon);
        return kinds.Distinct().Take(2).ToList() is [var only] ? Glyph(only) : Default;
    }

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
