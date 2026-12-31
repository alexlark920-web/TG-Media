namespace TExplorer;

internal enum ChatCategory
{
    SavedMessages,
    Folder,
    Channel,
    GroupOrForum,
    PrivateOrBot
}

internal sealed record TelegramChatFolder(int Id, string Title, string IconName, IReadOnlyList<long> IncludedChatIds);

internal sealed record TelegramChat(
    long Id,
    string Title,
    ChatCategory Category,
    bool IsSavedMessages = false,
    bool IsForum = false,
    long SupergroupId = 0,
    int UnreadCount = 0,
    int PhotoFileId = 0,
    string? MiniPhoto = null,
    bool CanPost = true,
    bool IsBot = false);

internal sealed record TelegramSourceTree(
    IReadOnlyList<TelegramChat> MainChats,
    IReadOnlyList<TelegramChat> ArchiveChats,
    IReadOnlyList<TelegramChatFolder> Folders,
    IReadOnlyDictionary<long, TelegramChat> AllChatsById);
