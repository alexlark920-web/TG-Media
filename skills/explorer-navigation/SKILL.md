---
name: explorer-navigation
description: WinUI 3 cloud file-explorer navigation architecture for T-Explorer: source tree, Telegram chat folders, channels, groups, archive, forum topics as subfolders, breadcrumbs, and table/grid views.
---

# Skill: Explorer Navigation & Hierarchy (MainWindow.xaml.cs, TelegramService.cs)

## 1. Left Sidebar Source Tree (`BuildShell`)

Replace static placeholder text in the left navigation rail with a live, collapsible source tree populated on `authorizationStateReady` and updated via TDLib updates:

1. **Quick Access:**
   - Избранное (`SavedMessagesChatId`, resolved via `createPrivateChat` for current user ID from `getMe`).
2. **Папки Telegram (`updateChatFolders`):**
   - Subscribe to `updateChatFolders` (`chat_folders` array with `id`, `title`, `icon`).
   - Load folder chats via `loadChats` / `getChats` with `chat_list: { "@type": "chatListFolder", "chat_folder_id": folderId }`.
3. **Категории основного списка (`chatListMain`) & Архив (`chatListArchive`):**
   - Каналы (`chatTypeSupergroup` with `is_channel == true`)
   - Группы и форумы (`chatTypeBasicGroup` or `chatTypeSupergroup` with `is_channel == false`)
   - Архив (`chat_list: { "@type": "chatListArchive" }`)

## 2. Forum Topics as Subfolders

- Detect forum supergroups via `supergroup.is_forum == true` (from `updateSupergroup` / `getSupergroup`).
- When expanding or opening a forum chat:
  - Call `getForumTopics` (`chat_id`, `query: ""`, `offset_date: 0`, `offset_message_id: 0`, `offset_forum_topic_id: 0`, `limit: 100`).
  - Render each topic (`info.forum_topic_id`, `info.name`) as a child folder node under the chat in the tree and in the main file list.
  - Selecting a topic scopes `searchChatMessages` with `"topic_id": { "@type": "messageTopicForum", "forum_topic_id": … }`.

## 3. Explorer Workspace Chrome

- **Breadcrumb Bar:** Interactive path segments (Источники > [Папка] > [Канал / Чат] > [Топик]) allowing one-click navigation up the hierarchy.
- **Filter & View Toolbar:**
  - Attachment type filter pills: Все файлы, Документы, Фото и видео, Аудио.
  - Instant search box (`query` parameter in `searchChatMessages`).
  - View mode toggle: **Table View** (Имя файла, Тип / Расширение, Размер, Дата, Подпись) vs **Thumbnail Grid View** (using TDLib minithumbnail / thumbnail file for visual preview).
- **Auto-Paging:** Automatically fetch the next batch when scrolling near the bottom of the `ScrollViewer` / `ListView` (`VerticalOffset >= ScrollableHeight - 200`) while `hasMore` is true, with a cancellation token tied to the current navigation target.
