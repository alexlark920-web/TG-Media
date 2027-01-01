namespace TExplorer;

/// <summary>The one list of chats on the left: what can be chosen above it and which chats it then holds.</summary>
internal static class ChatLists
{
    public const string All = "all", Channels = "channels", Groups = "groups", Private = "private", Archive = "archive";

    public static string OfFolder(int folderId) => $"folder:{folderId}";

    /// <summary>What there is to choose from. A kind without chats is left out, a folder never: the user has made it.</summary>
    public static IReadOnlyList<string> Available(TelegramSourceTree tree, long savedId) =>
        [All, .. new[] { Channels, Groups, Private }.Where(id => Pick(tree, id, savedId).Count > 0), .. tree.Folders.Select(f => OfFolder(f.Id))];

    /// <summary>What the overview shows: the same lists and the archive, and how many of them are not folders.</summary>
    public static (IReadOnlyList<string> Lists, int BeforeFolders) Overview(TelegramSourceTree tree, long savedId, bool showsArchive)
    {
        var lists = Available(tree, savedId).ToList();
        var folders = lists.Count - tree.Folders.Count;
        if (showsArchive && Pick(tree, Archive, savedId).Count > 0)
            lists.Insert(folders++, Archive);
        return (lists, folders);
    }

    /// <summary>The remembered list, or all chats when it is gone, as after deleting a folder.</summary>
    public static string Choose(TelegramSourceTree tree, string? id, long savedId) =>
        id is not null && Available(tree, savedId).Contains(id) ? id : All;

    /// <summary>In the order of Telegram, each chat once. Saved messages are left out: they have a button of their own.</summary>
    public static IReadOnlyList<TelegramChat> Pick(TelegramSourceTree tree, string id, long savedId)
    {
        IEnumerable<TelegramChat> chats = id switch
        {
            Channels => tree.MainChats.Where(c => c.Category == ChatCategory.Channel),
            Groups => tree.MainChats.Where(c => c.Category == ChatCategory.GroupOrForum),
            Private => tree.MainChats.Where(c => c.Category == ChatCategory.PrivateOrBot).OrderBy(c => c.IsBot),
            All => tree.MainChats,
            Archive => tree.ArchiveChats,
            _ => (tree.Folders.FirstOrDefault(f => OfFolder(f.Id) == id)?.IncludedChatIds ?? [])
                .Select(chat => tree.AllChatsById.GetValueOrDefault(chat)).OfType<TelegramChat>()
        };
        return Own(chats, savedId);
    }

    /// <summary>A search looks through all chats, whatever is chosen, and through the archive after them.</summary>
    public static IReadOnlyList<TelegramChat> Find(TelegramSourceTree tree, string text, long savedId) =>
        Own(tree.MainChats.Concat(tree.ArchiveChats).Where(c => c.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)), savedId);

    private static List<TelegramChat> Own(IEnumerable<TelegramChat> chats, long savedId) =>
        chats.Where(c => !c.IsSavedMessages && c.Id != savedId).DistinctBy(c => c.Id).ToList();
}
