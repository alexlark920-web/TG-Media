# PROJECT_STATE.md — TG-Media Live Status

Last verified against project files: **2026-12-31 (Step 9: chat photos, sending to another chat, new name)**

## 0. Current Work: familiar file-manager logic (not an Explorer clone)

Branch `feature/explorer-foundation`. `publish\win-x64` is still the 2026-12-26 01:32 build and is older than the sources; do not overwrite it without the owner's request. Test builds go to `artifacts\`.

Commands (PowerShell, repo root; `$dn = "$env:LOCALAPPDATA\Programs\dotnet\dotnet.exe"`):
- Build: `& $dn build TG-Media.csproj -c Release -r win-x64`
- Tests: `& $dn test tests\TExplorer.Tests\TExplorer.Tests.csproj`
- Run without touching the real session: set `$env:TEXPLORER_DATA_DIR` to an empty folder before starting the exe.
- Run with made-up chats and files: a Debug build with `$env:TEXPLORER_DEMO = '1'` and `TEXPLORER_DATA_DIR` set (`dev\DemoTdClient.cs`, not compiled into Release).

**Owner's decisions:** double click / Enter opens photo, video and audio in the built-in viewer and documents in their Windows program, Space is always the quick preview; deleting (with confirmation) and sending files are allowed (step 4); sorting by name or size loads the whole chat in the background with progress and cancel (step 5).

**Step 2 changes (2026-12-31)**
- One list for all four views: `FileListView.cs` (mouse, keyboard, rubber band with auto-scroll, type-ahead, automation), `FileSelection.cs` and `FileGridGeometry.cs` (logic without WinUI). It replaced four near-duplicate branches in `MainWindow.xaml.cs`.
- Click, Ctrl, Shift, arrows, Home/End, PageUp/PageDown, Ctrl+A, Ctrl+Space, Esc, Enter, Space, Menu key; F5 refreshes, Ctrl+F goes to the search box.
- Path, toolbar, column headers and status bar stay in place; only the list scrolls. Loading more keeps the scroll position.
- Media sent as a document is recognized by MIME type (`MediaTypeRules.cs`).
- The sidebar title is replaced by a vector logo: a folder with a paper plane cut out (`BuildLogo`).

**Step 2 verified:** 44 tests; with real mouse and keyboard on made-up files: selection, rubber band, preview, menu, search and paging in the table, selection and rubber band in the grid; the look of all four views; dragging starts and keeps the selection.

**Step 2 not verified:** a signed-in account, dropping a file into another program, opening a document in its Windows program (only the download error path), touch, export of a selection, mouse and keyboard in List and Tiles (same code as the grid).

**Step 3 changes (2026-12-31)**
- `NavigationHistory.cs` (no WinUI): places as ids, Back / Forward / Up, path. `WorkspaceNavigation.cs`: `Navigate` is the only way to open a page.
- Back, Forward, Up buttons and a clickable path are always at the top. Keys: Alt+Left / Right / Up, Backspace (not in text boxes), side mouse buttons. Blocked while the viewer is open. Going up selects the place you came from.
- Home (when signed in), Telegram folders and the archive open as lists of chats in the same `FileListView` and the same four views. In the sidebar the name opens, the chevron only expands.
- `FileListView` shows any `IFileListEntry` (files, chats, folders) and takes the keyboard focus when a page opens.
- Fixed: a forum no longer waits for its topics to open and cannot pull the user back; a page that arrives after leaving a chat is dropped; a search or filter change during loading is no longer ignored (`LatestRequest`).

**Step 3 verified:** 54 tests; with real mouse and keyboard on made-up chats: folder, channel, topic, path, Up, Back, Forward, Backspace, leaving a forum while it loads, searching while a channel loads, Settings, the viewer blocking Back.

**Step 3 not verified:** a signed-in account, side mouse buttons, folders that disappear while the app runs (unit test only).

**Known gap:** Back opens a chat from its beginning: scroll position, selection and search text are not restored.

**Step 1 changes (2026-12-31)**
- The sources did not compile: wrong argument name and a nonexistent `MediaTransportControls.IsFullWindowButtonVisible` in `MediaPlayerOverlay.cs`. Fixed. WinUI has no switch for that button, so the compact audio player may show it.
- Forum topics used field names that TDLib 1.8.71 ignores (`message_thread_id`): the topic list came back empty. Moved to `TdlibTopicApi.cs` with `forum_topic_id` / `topic_id`.
- `App.xaml` lacked `XamlControlsResources`, so controls had no WinUI styles. Added; custom control radii removed.
- Theme: System / Light / Dark (default System, saved choices are kept). Accent comes from Windows. Brushes are recolored in place, so a theme change no longer rebuilds the window.
- Sidebar: inactive items no longer stay bold; buttons have accessible names.
- Streaming audio/video player and Ctrl+wheel view switching (written 2026-12-26 after the last publish) are now part of a compiling build.

**Step 1 verified:** Release build 0 warnings / 0 errors; 12 tests, including a field check against the real `tdjson.dll`; the window with an empty profile: Home, Settings, all three themes, typed text kept on theme change, clean exit.

**Step 1 not verified:** anything that needs a signed-in account (forum topics with live data, file views with the new styles, player, export, drag); live accent change in Windows; high contrast.

**Known gaps:** only the first 100 topics of a forum are loaded.

**Step 4 changes (2026-12-31)**
- `WorkspaceFileActions.cs`: menu, Ctrl+C, save to a folder, drag out, Delete, and sending by button, Ctrl+V or drop. All act on the whole selection. Progress, Cancel and result are at the top and survive opening another chat (one at a time then, a list since step 5).
- Nothing is sent or deleted without a dialog that names the chat and the files. Delete: Cancel is the default button, "for the other side too" is off by default, and the dialog says when a file can only disappear for everyone.
- Files are sent as documents, without compression, one message each (`TelegramMessages.cs`, `TdlibMessageApi.cs`). TDLib 1.8.71 wants the file in a nested `inputDocument`; a contract test asks the real tdjson.dll about every field.
- Files handed to other programs get the names shown in the list, through hard links in `outbox` in the data folder; links older than a day are removed at start.
- `FileClipboard.cs` writes CF_HDROP itself: the WinRT clipboard was empty after `Flush`.

**Step 4 verified:** 70 tests; with real mouse and keyboard on made-up chats: menus, delete (cancel, locked files, for everyone), sending by Ctrl+V and drop, one failing file, a chat without the right to post, Cancel, leaving the chat while sending, Ctrl+C read by another program, dragging four files into another program and three files in, own files dropped on the own window.

**Step 4 not verified:** a signed-in account (real sending and deleting), Windows Explorer itself as source or target, saving to a folder and the "Send files" picker (system dialogs), large files.

**Step 5 changes (2026-12-31)**
- `TransferList.cs` (no WinUI): every download, send and delete is an entry with progress, Cancel and a result. Several run at once; groups are sent strictly one after another; three downloads at a time for all groups together.
- `WorkspaceTransfers.cs`: the line at the top shows the running one, the button next to it opens the whole list. Results stay until removed. Saved groups have "Open folder". Opening, saving and showing a single file can now be cancelled too. A new Ctrl+C cancels the previous copy.
- Closing the window while something is going on asks first; then everything is cancelled before TDLib stops.
- `FileSorting.cs`: every order except "newest first" loads the whole chat, with a count, the date reached and Stop. The list is sorted at the end or on Stop, not on every page, so files do not jump. After Stop the status says that only the loaded files are sorted and offers to load the rest. Numbers in names are compared as numbers.
- Global search sorts only what is loaded and says so.

**Step 5 verified:** 83 tests; with real mouse and keyboard on made-up chats: sorting a 420-file channel by size, Stop, loading the rest, leaving while it loads; two copies in a row, leaving the chat, the list, Cancel; two groups sent in a row with a failing file; delete; dragging four files out; cancelling "open in Windows program"; closing during sending, both answers.

**Step 5 not verified:** a signed-in account (speed on a chat with thousands of files, Telegram's request limits), saving to a folder and "Open folder", a finished Ctrl+C after this change (the clipboard code itself did not change), sorting in global search.

**Step 6 changes (2026-12-31)**
- Every chat, channel and forum topic has three modes: Files, Gallery, Playlist. The choice is remembered per chat (`ChatModes` in `view.preferences`; old files still open).
- Gallery: square tiles of photos and videos, month headers when sorted by date, three tile sizes with Ctrl+wheel. The viewer flips through photos and videos together. Photo previews use the first Telegram size of at least 300 px instead of the smallest.
- Playlist: the whole chat's music is loaded in the background. Double click, Enter and "Listen" play in the bar at the bottom; Space plays and pauses.
- `PlayerBar.cs`: the bar stays while the user walks through chats. Position, shuffle, repeat, speed, volume (remembered), big player, media keys. `PlayQueue.cs` (no WinUI): shuffle plays every track once. Music and the viewer no longer share one list, so a photo cannot become the "next track".
- Fixed crashes inside the Windows App SDK: `MediaPlayerElement` keeps following a player that was taken from it. Music does not use that element, and players are disposed three seconds later (`DisposeLater`).
- Fixed: a grid tile without a mini-thumbnail never loaded its preview. Tiles scrolled away give up their place in the download queue.
- Demo: real (almost silent) WAV music, videos (a clip that comes with Windows; odd ones are broken on purpose). Debug builds write `crash.log` to the data folder for exceptions in event handlers.

**Step 6 verified:** 104 tests; Release build starts and closes; with real mouse and keyboard on made-up chats: all three modes, a topic, the mode after a restart, arrows across months, tile size, viewer, play, pause, end of a track in the bar and in the big player, next, shuffle, seeking, volume, a photo while music plays, real and broken video, a 900 px wide window.

**Step 6 not verified:** a signed-in account (real covers, MP3 and other codecs, streaming of long tracks), media keys and the Windows volume panel, choosing another speed (only the menu was opened), repeat of one track and "previous" (unit tests only), light theme.

**Step 7 changes (2026-12-31)**
- `PhotoViewer.cs`, `PictureStage.cs`: photos fill the whole window, dark in any theme. Fitted at first; wheel zooms to the pointer, drag moves, double click switches between fitted and 100%, R turns, a click beside the photo closes.
- Editor ("Изменить"): crop (free, as the photo, 1:1, 4:3, 3:4, 16:9, 9:16), turn, mirror, pen, marker, arrow, eight colours, brush size, undo and redo. Keys: Ctrl+Z, Ctrl+Y, Ctrl+S, R, Esc. Leaving or closing the window with unsaved edits asks first.
- The photo in Telegram never changes. The result is a copy: "Сохранить…" (JPEG or PNG) or "Отправить…" with the usual confirmation. An edited picture goes as a photo, or as a file without compression by a check box; beyond Telegram's photo limits only as a file.
- `PictureEdit.cs` (no WinUI): geometry, history, crop, zoom and drawing into pixels. No new packages: Windows decodes and encodes.
- Text, stickers, blur and colour correction are not in the editor.

**Step 7 verified:** 131 tests, including the photo request against the real `tdjson.dll`; Release build starts and closes; with real mouse and keyboard on made-up chats: a 24 MP photo with an EXIF turn, a transparent PNG, zoom, drag, turn, previous photo, crop with and without a shape, all three brushes, undo, redo, mirror, both questions about unsaved edits, sending as a photo (the file that was sent matches the screen), a 900 px wide window.

**Step 7 not verified:** a signed-in account (real sending as a photo), saving through the system dialog, sending the edited picture as a file, opening the editor from global search, a click beside the photo, touch.

**Step 8 changes (2026-12-31)**
- `ColorThemes.cs` (no WinUI): seven colour themes: as in Windows (default), Telegram, Graphite, Lavender, Mint, Sunset, Rose. Each works in light and dark mode and tints the surfaces. Saved as `ColorTheme` in `view.preferences`; old files and unknown names mean "as in Windows". High contrast is not touched.
- `Appearance.cs`: light/dark mode, the theme picker in Settings, recolouring. Standard WinUI controls follow the theme too: their accent brushes are recoloured in place (`RecolorControls`).
- Pills: search fields with a magnifier inside (`BuildSearchField`), buttons, drop-down lists, mode tabs with a gliding highlight (`PillTabs.cs`). The sidebar is a floating rounded panel. List rows and the window stay ordinary.
- `Motion.cs`: pages glide in from the side you go to, unfolded folders, player bar, viewer, colour changes and photo zoom are smooth. Everything is meant to be instant when animations are off in Windows.
- In a narrow window the search field gets its own line. Fixed: the selected sidebar item lost its highlight under the pointer.

**Step 8 verified:** 159 tests, including text contrast of every theme in both modes; Release build starts and closes; with real mouse and keyboard on made-up chats: Mint, Lavender, Sunset and Rose, light and dark, the choice after a restart, three modes, player bar, photo zoom, video, quick preview, delete dialog (cancelled), folder and Back, a 900 px wide window; captured frames show the mode switch and the viewer fading at about 60 frames a second.

**Step 8 not verified:** a signed-in account, Telegram and Graphite themes in the window (contrast tests only), animations switched off in Windows, high contrast, live accent change in Windows, the list of transfers in the new style, slow computers.

**Step 9 changes (2026-12-31)**
- The app is called TG-Media: `TG-Media.csproj`, `TG-Media.exe`, window titles, notes. Kept on purpose: the namespace `TExplorer`, the tests folder, the `TEXPLORER_*` variables and the data folder `%LOCALAPPDATA%\TExplorer` (the login is there).
- Chats show their photo in every view, or initials on a colour (`TdlibChatApi.cs`, `ChatPhotosAndForwarding.cs`). Telegram folders show their Telegram icon in the sidebar and in lists (`FolderIcons.cs`).
- "Send to chat" in the file menu and the status bar: TDLib forwards on the server, nothing is downloaded. The dialog has search, photos, topics of a forum, "show where it came from" (off by default) and says who will see the files and how many cannot be forwarded. Chats where the user may not post are not offered.
- App icon: a folder with a paper plane (`assets\app.ico`, drawn by `assets\make-icon.ps1`). Since 01.01.2027 a photo, a note and a video peek out of it from 32 px; smaller sizes and the logo inside the program stay simple. The installer takes its picture from the same file.
- Fixed: in light mode on a dark Windows the strip behind the dialog buttons was black with the theme "as in Windows"; at 900 px the last buttons at the top and bottom were cut off.

**Step 9 verified:** 188 tests, including the fields of `forwardMessages` against the real `tdjson.dll`; Release build starts and closes; with real mouse and keyboard on made-up chats: photos and folder icons in all four views, light and dark; sending one file to a person and 54 to a forum topic, 6 files that cannot be forwarded, a chat that refuses, Cancel, the result in the transfer list; a 900 px wide window.

**Step 9 not verified:** a signed-in account (real photos, real forwarding), "show where it came from" in the window, a list with hundreds of chats, the desktop shortcut by a click. The dialog colour has no unit test (it lives in WinUI resources).

**After step 9: interface review (2026-12-31, owner's request)**
- Home lists only channels, groups, private chats and bots. Saved messages, the archive (moved up next to them) and Telegram folders are only in the sidebar. The sidebar search still finds archived chats; the archive stays marked while one of its chats is open.
- "Search" (was "Global search") also finds chats by name, archive included, while typing (`BuildFoundChats`); files are searched on Enter.
- Fixed: archived channels and groups were called "private chat" (`ChatCategory.Archive` is gone). Bots are told from people (`getUser`).
- Settings: account, downloaded files and data on this PC are separate cards; the app keys are folded away when signed in. Removed: the duplicate page title, "save keys" (signing in saves them), "refresh statistics" (it is counted on opening), the list of features on the start page. Cancel is the default button when deleting data.
- The status at the top right is empty while everything works. Words such as TDLib, DPAPI, cache and "source" are gone from the texts.

**Verified:** 191 tests, including `getUser` against the real `tdjson.dll`; Release starts with an empty profile and closes; Home, archive, search, settings, delete dialog (cancelled) in the demo through UI Automation, not with mouse and keyboard; light mode, a 900 px window. **Not verified:** a signed-in account, size of downloaded files (the demo has no such answer), sign-in with the new page.

**Automatic cleaning of downloaded files (2026-12-31, owner's request)**
- Settings, "Downloaded files": every 1, 3, 7 or 30 days and/or when they take more than 1 to 50 GB. Both are off by default; the rules are in `CacheCleaning.cs`, the timer in `WorkspaceCache.cs`, the choice in `view.preferences`.
- It deletes the same files as the button (`optimizeStorage`), only while the app is open and never while something is played, viewed or transferred. Thumbnails, chat photos and stickers stay but count in the size, so the size rule runs at most once an hour. A document opened in a Windows program is not noticed; if that program locks the file, Windows refuses to delete it.
- Choosing days counts from that moment; choosing a size leaves five minutes to change it.

**Verified:** 207 tests; in the demo an overdue cleaning, cleaning over the size limit, waiting while the player is open, a 900 px window; Release starts and closes. **Not verified:** real files of a signed-in account.

**Signing out (2026-12-31, owner's request)**
- Settings, "Telegram account", "Sign out": `logOut` ends the session in Telegram, then the `tdlib` folder (database, downloaded files) is deleted and the sign-in form comes back. App keys, look and view choices stay. Code: `TdlibSignOut.cs`, `WorkspaceAccount.cs`.
- "You signed out" is shown only after TDLib has closed itself. Without an answer in 20 seconds the app says so and keeps the database, so that TDLib may finish later. Without a connection signing out is not started.
- "Delete all data" still leaves the session in the device list and now says to sign out first.
- Once a connection exists, the app keys are folded away in the sign-in form too; the status at the top right is only "sign-in needed".

**Verified:** 211 tests; in the demo: cancel, sign out, files deleted, sign in again by phone, a 900 px window; Release starts and closes. **Not verified:** signing out of a real account.

**Foldable sidebar sections (2026-12-31, owner's request)**
- (Replaced on 01.01.2027 by one list.) Telegram folders, channels, groups and private chats fold by a click on the heading; the choice is kept in `view.preferences` (`foldedSections`), all are open at first. Code: `SidebarSections.cs`.
- The sidebar search looks into folded sections. When the open chat is in a folded section, its heading is coloured.
- Fixed: a sidebar search without results showed the heading of Telegram folders instead of "nothing found".

**Verified:** 211 tests; in the demo: folding, search, the marked heading, restart. **Not verified:** a long list of a real account.

**Desktop shortcut** `TG-Media.lnk` points to `artifacts\step9\TG-Media.exe`: move it when the build moves.

**Next:** update `publish\win-x64` when the owner says so (the old `TExplorer.exe` would stay there beside the new one).

### Back restores the page; playlists and chats for offline use (2026-12-31)

- `NavigationHistory.cs`: every visit keeps a `PageState` (query, type filter, number of loaded items, first visible item, selection). Back/Forward bring it back; Up and a new visit start clean.
- `OfflineLibrary.cs` (WinUI-free, tested): `%LOCALAPPDATA%\TExplorer\offline\<chat>_<topic>_<filter>\index.json` plus a folder with the files. Files are hard links to TDLib's (a copy when that fails), so they take no extra room and cache cleaning does not remove them.
- `WorkspaceOffline.cs`: the "Скачать" button in the chat's mode row (playlist: music, gallery: photos and videos, files: everything), progress, pause, open folder, remove. New files are fetched while the app runs: after `updateNewMessage`/`updateMessageContent`, after reconnecting and every 15 minutes; a full check once a day. Files whose messages Telegram reports as deleted are removed here too.
- Without a connection a downloaded chat opens from the index and plays; other chats say there is no connection. `PreloadChatListAsync` gives up after 3 s offline and refreshes after reconnecting.
- Signing out deletes the `offline` folder too. After the first login the app opens "Обзор", no longer "Избранное".
- A playlist loads page by page while scrolling; whole only when it has been downloaded or the sorting needs it. The queue loads its next tracks itself (`GrowQueueAsync`), also when the page is closed. "Перемешать" chooses from the whole playlist: the list (not the files) is loaded to its end while the music plays.
- Chats, folders and topics open with one click (`FileListView.OpensOnClick`); files keep click to select, double click to open. Hover colours are `HoverBrush`/`HoverOffBrush` with `Motion.Hover()`; never fade from `Colors.Transparent`, it is a transparent white.
- Demo switches: `TEXPLORER_DEMO_OFFLINE=1`, `TEXPLORER_DEMO_TRACK=<seconds>` (a bot adds a track), `TEXPLORER_DEMO_FOLDERS=<seconds>` (one folder is deleted, then the others).
- Not checked: a real account, a real start without internet, forum topics offline, the 5 GB question, low disk space.

### Installer and updates (2026-12-31)

- Installer: `%LOCALAPPDATA%\Programs\TG-Media` by default, no administrator rights, Start menu and desktop shortcuts, entry in "Installed apps". The new version is unpacked next to the old one and swapped at the end, so a failure keeps the old one. Foreign files in the folder stay.
- Updates: looked for 8 s after the start and every 12 h (can be turned off), downloaded and installed only after a click.
- Published 2026-12-31: https://github.com/alexlark920-web/TG-Media, version 1.0.0. `main` is what is public; the author address in the history was replaced with the GitHub noreply address, so older commit ids no longer exist.
- Checked: silent install, update over a running copy, removal in a test folder; a build numbered 0.9.0 found 1.0.0 on GitHub, downloaded it, restarted as 1.0.0. Not checked: a clean Windows, a real account in the installed copy, the update window by eye.
- Next release: raise `<Version>`, run `tools\release.ps1`, push `main`, `gh release create vX.Y.Z artifacts\release\TG-Media-Setup.exe`. Pushing and publishing only when the user asks.
- Look review (unslop): fixed colours replaced by theme colours. Left: compare corner radii and gaps of elements with the same role.

### Tracks through @murglar_bot (2026-12-31)

- "Добавить" in the playlist mode: inline search, tracks from Zvuk first when the bot names the service, each track is sent by a click, one after another. A stub is waited for up to a minute. Demo queries: any text, `start`, `none`, `slow`.
- The real bot, 31.12.2026, Saved Messages: it always answers with an audio stub `placeholder.mp3` (21 KB) whose button says that it is loading, then replaces it, or writes the reason as the caption and removes the button. Result ids: `sz_` Zvuk, `ynd_` Yandex, `vk_`, `ytm_`; the performer field reads "5:55 - Zvuk - MP3 320". VK MP3 and YouTube Music AAC 128 came in 4-5 s; YouTube AAC 256 and Yandex MP3 320 need a paid subscription; Zvuk timed out 3 times of 3. FLAC was never offered in the answers.
- YouTube tracks are fragmented MP4. While such a file is still downloading, Windows fails with `SourceNotSupported` if a read returns less than asked, so the stream waits for the whole range (`StreamWindow`).
- So a stub is shown with its reason and is neither played nor downloaded. The order of the results: the song itself before other versions, then the chance to load, which the app learns per service and quality (`BotRecords` in the preferences, fading by half a day by day). `dev\BotProbe.cs` logs raw answers (`TEXPLORER_BOT_PROBE`, Debug only).

Queue, agreed with the user: (1) more bots with priorities, results in one list; put off by the user on 31.12.2026; measure on the user's own list of tracks; (2) the recommended newsfeed of Telegram, see below.

### Feed and order of modes (31.12.2026)
- Fourth mode of a chat, "Лента": posts with formatted text, links (web addresses only), albums in even rows, files, polls. `Feed.cs` (no WinUI) groups messages and arranges pictures, `TelegramFeed.cs` loads, `WorkspaceFeed.cs` shows. Newest first; older posts load while scrolling; Back returns to the same post. Service messages are left out. The feed needs a connection.
- The order of modes is kept in `ModeOrder`; the first one is for chats without a choice of their own. It is changed in the settings or by a right click on a tab.
- Newsfeed of Telegram in TDLib 1.8.71: `getNewsfeed`, `getRecommendedNewsfeed`, `searchRecommendedNewsfeed`, interests, hidden channels. Only if the option `is_newsfeed_available`; with `need_premium_for_newsfeed` only for Premium. Never work around it. Asked twice on 31.12.2026, also 26 s after sign-in: the user's account is Premium, but `is_newsfeed_available` is empty, so Telegram does not offer it to this app yet. Found on 01.01.2027: our `tdjson.dll` 1.8.71 answers "Unknown class" to `getNewsfeed` and has no newsfeed method at all, the names above come from a newer schema, so the empty option says nothing about the account. Package 1.8.72 (NuGet, 26.12.2026) has them, ads included; ask the option again with it.
- 1.8.72 tried in a copy of the project: 540 tests pass; of the types used here only `chat` and `supergroup` changed, by one new field each. Its database format is newer than in 1.8.71, so going back may need a new sign-in: copy the database first, ask the user. 1.8.73 (25.12.2026) is not on NuGet, only as source; the database format is the same as in 1.8.72. It takes `chat_folder_id` out of `getNewsfeed`, `readNewsfeed` and `updateNewsfeedReadPosition`, and adds hidden chats, sources, settings and translation of the newsfeed: do not build on folders.
- Moved to 1.8.73 on 02.01.2027, the user's choice: our own build of commit `ee3379b451a1abcbaec374481991b5edcb3e412f`, package `TgMedia.Tdlib.win-x64` in `packages` (not in git), made by `tools\td-build\build.ps1`. The steps of the script were run by hand on this PC (about 11 minutes of compiling), the script itself not yet. The C++ runtime goes along: until now `msvcp140.dll` was missing from the program, on a clean Windows it might not have started. Once NuGet has 1.8.73 or newer, its package can come back, without that runtime.
- Before the move the data and the program were copied to `F:\TG-Media backup 1.8.71` (the sign-in is inside: never share it). Ask the user before deleting it.
- The user's account with 1.8.73 (only reading): signed in as before, chats and search work, `is_newsfeed_available` and `need_premium_for_newsfeed` are true, `getNewsfeed` gave 20 posts, `getRecommendedNewsfeed` 21 items, 9 categories of interest. Command `news` in the bot probe repeats it.
- The next release goes out together with the newsfeed (the user, 02.01.2027).
- Spec of the page "Новости" by Duet (01.01.2027): `duet-10-premium-newsfeed.md` in the notes folder. Its choice of a chat folder goes against the line above: leave it out of the first version.
- Answers of the user to it (01.01.2027): the names "Новости", "Для вас", "Мои каналы" are right; without Premium the page is hidden, not explained, until Telegram opens it to everyone (the option decides, not our own check of Premium); no feed of our own instead; "Подписаться только для новостей" (`toggleChatIsHiddenFromChatLists`) is wanted. It joins a channel in the user's name: only by a click on the card, with a question that says so.
- The user wants it for music: when it opens for this account, it becomes one more source of the radio.
- Not checked: right-click menus of tabs and of files in the feed, dragging a file out of the feed, a real channel with albums and polls.

### Radio (31.12.2026)
- Page "Радио": endless music, three modes (mixed, own channels, new channels), like / dislike, send the track to a chat, list of channels with switches. `Radio.cs` (no WinUI): choice and taste; `TelegramRadio.cs`: finding channels and taking music; `WorkspaceRadio.cs`: page, player queue.
- Channels: `searchMessages` with the audio and channel filters, up to 5 pages; similar ones by `getChatSimilarChats` for the 6 with the most music. Searched again once a day or by the button. Nothing is joined or marked as read.
- A music channel: at least 3 songs and one post in twenty is a song (1 to 15 min, with a performer). Without this rule news channels brought voice notes.
- Taste: played for 60 % or to the end counts for the channel and the performer, skipped in the first 30 % and first minute counts against, buttons count three times. Halves in 60 days. In an ordinary playlist only listening counts, a skip does not. The last 400 songs do not repeat; with little music the limit gets shorter.
- `radio.json` in the data folder, only on this PC; deleted on sign-out.
- Verified: 325 tests; demo: modes, likes, switching a channel off, a collection smaller than the memory; the user's account: 2 own music channels, 20 similar ones, tracks of all three modes play. Not verified: an hour of continuous listening, how well taste works over days, light theme and a narrow window of this page.

### Creating private channels (31.12.2026)
- The round "+" next to the chat filter in the sidebar opens "Новый канал": one name in a line (up to 20), the mode they open in. Nothing is created before "Создать". `NewChannels.cs` (no WinUI), `TelegramChannels.cs` (request), `WorkspaceChannels.cs` (window).
- "По скриптам" is taken as a list of names in one go, 2 s between channels, with progress and stop. A request is never repeated by itself: that could create a second channel. After a refusal the reason and the names left stay in the window.
- The mode is kept in the preferences of this PC, not in Telegram.
- Verified: 333 tests, field contract with the real tdjson.dll; demo: one, a list, refusal in the middle, stop; the user's account: one trial channel was private with one member, opened as a playlist, kept the mode after a restart, and was deleted afterwards with the user's permission (`channels`, `drop` in the bot probe, Debug only). Not verified: a list in the real account.

### Taskbar buttons, hidden archive, profile music (31.12.2026)
- `TaskbarButtons.cs`: previous, play / pause, next under the preview of the window. Windows can only hide such buttons, not remove them; after a restart of Explorer they are added again. Icons are drawn from the icon font for the light or dark taskbar.
- The item "Архив" can be hidden by its menu and brought back in the settings, card "Боковая панель" (`ShowsArchive`).
- "Мои аудиозаписи": music of the user's Telegram profile (`getUserProfileAudios`), others may see it. The "+" in playlists and in the player adds a track, the tick removes it (`addProfileAudio`, `removeProfileAudio`). Nothing is uploaded: the file is already in Telegram. A track is recognised by its file or by performer, title and length. `MyAudio.cs` (no WinUI), `TelegramMyAudio.cs`, `WorkspaceMyAudio.cs`.
- Verified: 340 tests, field contract; demo: all of it, the archive also after a restart; the real taskbar shows the buttons; the user's account: the one track of the profile is listed, another one was added with "+" and removed again. Not verified: a real mouse click on the taskbar buttons (the preview did not open under automation; the same window messages work), a light taskbar, a restart of Explorer, more than 100 tracks.

### Languages (31.12.2026)
- Russian, English, Ukrainian; settings, card "Язык"; by default the language of Windows, English for any other. It changes after a restart, which the card offers. The installer uses the same choice.
- `Texts.cs`: `Tr("Поиск")`, `Tr($"Файлов: {count}")`; the Russian text is the key. `Texts.tsv`: Russian, English, Ukrainian. `TextsTests` fails when a Russian text is not in `Tr()`, has no translation, or a translation is no longer used.
- Kinds of files ("Аудио", "Изображение"...) are data: they are stored and compared in Russian and translated only when shown.
- The "+" for profile music is now also in search, files, feed and on the radio card.
- Verified: 346 tests; demo in English and Ukrainian: settings, overview, files, playlist, feed, radio, search, restart by the button. Proofread by a second reader, not by a native speaker. Not verified: every dialog and error text on screen, long texts in narrow windows.

### Release 1.1.0 (31.12.2026)
- Everything since 1.0.0: more careful search through the bot, feed, order of modes, radio, private channels, taskbar buttons, hidden archive, profile music, languages.
- Verified: 346 tests; 1.0.0 installed into a trial folder with Cyrillic and a space in its name, updated to 1.1.0 by the installer, started. The light theme of the new pages was looked at. Not verified: a clean Windows, the update from inside an installed copy.
- `is_newsfeed_available` asked again: still empty.

---

### Playing track in the feed, soft hover (31.12.2026)
- A track that plays is marked in its post (`FeedView.MarkCurrent`): accent tile with Pause, or Play when paused; a click on it pauses and goes on. `IsCurrentTrack` is shared with the playlist.
- Hover: the white flash came from fading out of `Colors.Transparent`, which is a transparent white, and from WinUI's own menu items without any transition. `HoverBrush` is now a veil with a drop of the accent, `HoverOffBrush` the same colour at zero; buttons without a background go through `Quiet()`; `SoftHover.cs` (set by the styles in `App.xaml`) gives buttons, menu and list items a 220 ms transition; `ControlVeils` recolours the WinUI brushes. A test forbids `Colors.Transparent` on buttons.

- Release 1.1.1 is on GitHub. Verified: 346 tests; pause and going on from the post; recorded colours under the pointer in the sidebar, buttons, tabs, feed and a context menu change step by step without a flash, both themes looked at; an installed 1.1.0 found, downloaded and installed 1.1.1 with its own button and started again. Not verified: hover in drop-down lists, a clean Windows.
- `artifacts\step9` is a copy without the installer: its update button opens the installer's first page instead of updating in place.

- In 1.1.2: "Like" on the radio is a switch (`ToggleButton`, `_radioLikes`), not a button that goes grey. A second click takes the like back (`Radio.Learn` with a negative weight), "Dislike" takes it back too, and the mark stays when the page is opened again. Checked in the demo.

### Lively, predictable interface (31.12.2026, released in 1.1.2)
- The rules are in `AGENTS.md`, "How the interface behaves". New: press response on every button, icon swaps, a loading line over the file list, the player bar and the music viewer fade out, the answer to "Like" is in the status line so the list below does not jump, names for the viewer's minimise and close buttons.
- Verified in the demo, dark and light: pressed frames of a button and a sidebar item, hover on eight controls, the loading line at 0.5 s, player opened, shrunk and closed. Not verified: animations switched off in Windows, high contrast, touch.

### Favourite performers (31.12.2026, released in 1.1.2)
- Window "Какая музыка вам близка?": round covers of performers from the user's channels, a few similar channels and the profile, then well-known ones; similar ones move next to a chosen one; search, and any name can be typed in. `Performers.cs` (no WinUI): names, neighbours, search; `WorkspaceTaste.cs`: the window; `FindSongsAsync` in `TelegramRadio.cs`.
- Offered once by itself after sign-in (`TasteAsked` in `radio.json`), when nothing else is open. Later: radio page, card "Любимые исполнители".
- A chosen performer counts as 4 likes that do not fade; skips still outweigh them. The radio starts with one of them if it finds one, and every other time looks for one of them in a channel (one more `searchChatMessages`).
- Public channels of a chosen performer (`FindChannelsOfAsync`): looked for at once after a tap, one performer after another, again after 14 days or by "Найти каналы заново". `searchPublicChats` with "name music", then "name музыка"; at most 4 channels of each answer are checked, 2 are kept, each must have at least 3 songs of the performer. Nothing is joined. Taking the choice back drops its channels. The tile and the radio page say when nothing was found.
- Why "music": in the user's account (31.12.2026, `public` in the bot probe, only reads) "Queen" alone gave bots, a casino and no usable channel, "Queen music" a channel where all 96 songs are by Queen. The check ended after one and a half performers because the window was closed (no crash in the event log), so how often others are found is not known.
- List of known artists (`Artists.cs`, `assets\artists.tsv`, 8804 names): the user could not pick Bring Me The Horizon out of the former 62 names, many tiles had no photo, and the news channel "Рубикон" was offered as a performer. Names, spellings, styles: Wikidata (CC0). Order: listeners of ListenBrainz (its page of terms could not be read; only the order is taken from it), artists from Ukraine, Russia and neighbours raised, since few of its listeners are there. By fame alone actors and single band members came first.
- `Radio.PerformerKey` is now one for all spellings of a known artist (Kino = Кино); `PlainKey` is the text alone. What was learned under another spelling before is forgotten.
- Order in the window: own, similar to own, well-known of every genre, in turn; tabs by genre; unknown names met less than 3 times go to the end. `Performers.OnlyMusic` drops performers of channels that are not about music and names equal to the title of their channel, unless the artist is in the list.
- Photos: Wikimedia Commons, free licences only, 144 px squares in one file (3299 artists, 19 MB, 01.01.2027; the others show initials); authors and licences: settings, card "Фото исполнителей". Not from Deezer or Spotify: their terms forbid keeping copies. Nothing is requested from outside while the program runs.
- Building again: `tools\artists\collect.py` lists the steps. Commons allows about 30 pictures a minute; the user allowed the link to the repository as the contact in these requests.
- Next, agreed order: covers (Telegram first, then Cover Art Archive); scrobbling and the Last.fm profile (reading needs a paid Pro of the key owner, said to start on 01.12.2026; terms not read, the site refused); anything that sends track names out is off by default. Spotify Canvas and Apple motion covers: no official access, not planned.
- Verified: 379 tests, field contract; the user's account (only reading, 31.12.2026): "Рубикон" is gone, Bring Me The Horizon is among the first 20, 4 music channels with their songs are found; demo: genre tabs, search, authors window, channels found and not found, every one of 5 starts began with the chosen performer, offered once and not after a restart, choosing, taking back, similar ones, search, a typed name, the start from a chosen performer, dark and light, English, a 900x640 window, a change of the choice while the radio plays. Not verified: the window itself on the user's account, no connection, the Ukrainian texts by a native speaker.

### Eight comforts of the player and the files (01.01.2027, released in 1.1.2)
- Radio: a performer rests for 15 songs; re-releases of a song ("Remastered", "feat.") count as the same song.
- The player goes on after a restart: `playback.json` keeps the queue as message ids (`PlaybackMemory.cs`), because file ids of TDLib live for one session. Shown paused, nothing is downloaded until "Играть". "Остановить и закрыть" and signing out delete it. Seen in the demo with a restart; not seen on the user's account.
- Queue: "Играть следующим" and "Добавить в очередь" in the menus of tracks, the list behind a button in the player (`WorkspaceQueue.cs`). `PlayQueue` plays asked-for tracks as guests and then goes on from the same place. The speed moved into the menu "…" and shows in the bar only when it is not 1×.
- Music with the window closed: a switch in the settings, off at first (`WorkspaceBackground.cs`, `TrayIcon.cs`). Only while music plays the window hides to an icon next to the clock. `SingleInstance.cs`: a second start shows the first window. Icon, menu and return checked in the demo through messages, not with a real mouse.
- "Показать в Telegram" for files of channels and large groups (`MessageLinks.cs`, `getMessageLink`): opens the Telegram app through `tg://`, without one the browser. The opening itself is not checked: the demo gives no links.
- Sleep timer in the player menu: 15, 30, 60 minutes or after the current track (`WorkspaceSleep.cs`); the music fades within six seconds. The timed stop was seen with seconds instead of minutes.
- "Повторы" in the type filter of a chat (`Duplicates.cs`): loads the whole chat, shows groups of the same files and songs, "Отметить лишние" marks all but the largest (then oldest) copy. Photos count as the same only when Telegram gives them one file id: equal sizes of photos are often chance. Finding and deleting seen in the demo.
- Mini player above other windows (`WorkspaceMiniPlayer.cs`, player menu): the main window is minimized meanwhile; the arrow, Esc, Alt+F4 or the taskbar button lead back. Seen in the demo; dragging with a real mouse and two monitors are not checked.
- Even volume (`Loudness.cs`, `AudioFile.cs`, `WorkspaceLoudness.cs`, switch in "Музыка", on by default): a track is measured by ITU-R BS.1770 once its file is complete (the first 10 minutes), the player then goes to -14 LUFS smoothly. The player cannot amplify above full volume, so quiet tracks rise only as far as the user's volume leaves room. The next track is downloaded and measured in advance (up to 60 MB). Results: `loudness.json`. Tests: the EBU tones, WAV, MP3, M4A, FLAC. OGG and Opus are not checked; what Windows cannot read plays at the usual level. Not listened to on real music.

### Official sponsored messages (01.01.2027)
- Why: clause 3.3 of https://core.telegram.org/api/terms obliges every client that shows channels to support them and not to interfere. Rules: https://core.telegram.org/api/sponsored-messages. So there is no switch and no close button; an ad goes away only after the user's own report.
- `Ads.cs` (reading, requests, placement, timing of ads over a video, tests in `AdTests.cs`), `TelegramAds.cs` (TDLib), `WorkspaceAds.cs` (screens). All requests are checked against the bundled TDLib 1.8.71.
- Where: in a channel's feed above the newest post (newest is first here) and then every `messages_between` posts; in files, gallery and playlist, and in chats with bots, as a low bar under the list; in search as a labelled chat, only after Enter; over a video of a channel as a small box that can be hidden after the minimum time.
- A view is reported once the whole text is on screen (`messageSourceChatHistory` is required: TDLib drops views from other sources). Links ask first, except Telegram's own hosts.
- Radio plays channels without opening them, the rules do not mention that: no ads there.
- Trap: `AttachMediaStreamAsync` calls `StopMedia`, which clears `_activeMediaElement`; compare `element.MediaPlayer` with `_mediaPlayer` instead.
- Seen in the demo with made-up ads: feed, bar, bot, search, video, views, clicks, question before a link, sponsor info, report. Seen twice in one launch and not reproduced in three later ones: opening a video hid the player bar but no viewer appeared, cause unknown. Not verified: the user's account and real ads. Test channel that always has one: https://t.me/SecretAdTestChannel (the user has to join it themself).

### Queue: small changes of the file list (not started)
Passed on by another Claude session on 01.01.2027 as approved by the user, to be done in the daytime. Judged by the old `docs/screenshot.png` (1.0.0, dark); the overall look stays.
1. "Up one level" and "to the top of the list" look alike: make the second one a button at the bottom of the list that appears after scrolling.
2. Tiles of documents look the same: write the extension large (XLSX, PDF).
3. "Скачать" stands alone at the top right: move it down to "Загрузить ещё", or show it only with a selection. Checked in `WorkspaceOffline.cs`: it keeps the whole chat offline, not the selected files, so "only with a selection" does not fit.
4. Sidebar headings in normal case: no longer needed, 1.1.2 has one list without these headings.

### Queue: reactions and tags above the context menu (idea of the user, 01.01.2027; tags are done, see "Tags of Saved Messages", reactions are not started)
- A row of emoji above the right-click menu of a file, as in Telegram. In ordinary chats it sets a reaction, in Saved Messages the same row sets tags, the ones Telegram Premium has there.
- Show only what TDLib offers for the message (`getMessageAvailableReactions`); `are_tags` tells tags from reactions. Set and take back with `addMessageReaction` / `removeMessageReaction`; the chosen ones are marked.
- Tags in Saved Messages belong to Premium: without it do not imitate them, say so in the row or leave it out. Decide after a look at what TDLib answers on the user's account.
- The user has Premium and allowed a check on the saved posts of their Saved Messages (01.01.2027). Read first; then one test tag on one post without tags, taken back at once. Tags that are there already and their names stay untouched. Not in other chats: reactions are seen by others.
- Worth doing with it: tags on tiles and rows, and a filter of Saved Messages by tag (`getSavedMessagesTags`, `searchSavedMessages`), otherwise the marks can be set but not used here.
- A reaction in a channel or group is seen by others: one click is enough, but never as a side effect. Several selected files and albums: to be decided.
- Spec by Duet (01.01.2027): `duet-12-reactions.md` in the notes folder. Works with TDLib 1.8.71. Open questions to the user are in its section 16. Trying it on the account: only with the consent of the user, in the chat they name, taken back at once.

### "Обзор" shows sections, every path names its section (01.01.2027, variant B of the spec by Duet, chosen by the user)
- "Обзор" has tiles for all chats, the kinds of chats, the archive and the Telegram folders, no chats. A tile opens the page of the section (`RenderSourceList`, as before with a filter and four views) and puts the same choice above the list on the left, except for the archive.
- `NavKind.Section` with `List` (`ChatLists.All`, `Channels`, `Groups`, `Private`, `folder:N`, `Archive`) took the place of `Folder` and `Archive`. Path: "Обзор > Каналы > chat > topic". Links that name only a chat get their section in `Placed`. Saved Messages, radio, my music, search and settings stand alone: one word, "Вверх" is off.
- A folder deleted in Telegram while its page is open leads to "Обзор"; Back skips it. Taken from the advice in the spec: three levels also for "Все чаты", "Обзор" stays the first page after the login, no tile for Saved Messages.
- Verified: 475 tests, demo at 1440, 1400 and 900 px: every path above, up with the tile selected, back. Later the same day: folders deleted while one is open lead to "Обзор" with all chats on the left, an account without folders shows the hint. Not verified: no connection at start.
- The longer path no longer fits a narrow window beside a message about a download: `FitPath` takes the upper places away as a whole.

### Chat header, status line, player bar, one "downloaded" mark (01.01.2027, by the spec of Duet)
- Right of the mode tabs: "Слушать", shuffle and "…" in a playlist, only "…" in the other modes and nothing where the user may not post. "…" holds "Добавить треки…" and "Отправить файлы в этот чат…"; the round send button of the toolbar is gone (Ctrl+V and dropping stay). When the row gets narrow, `FitModeRow` measures and gives up one thing after another: the word, shuffling (then in "…"), the names of the modes not chosen.
- "Скачать" stands at the left of the status line and says what it takes: the whole chat, the whole topic, all photos and videos, all music. Short below 760 px, only an icon while files are chosen.
- One mark for "the file is on this PC": an arrow down in the accent colour, in all views and the playlist (`DownloadedMark`, `IsHere`; it looks at the disk, so it goes when the cache is cleaned). The tip tells "kept for offline" from "in the cache". In the gallery only kept files are marked: every picture that was looked at is in the cache. The check mark now means only "in my music".
- Player bar: "+" stands by the name of the track, speed and sleep timer are written out, volume, queue and "…" on the right, then expand and close. What is hidden in a narrow window is in "…", shuffle and repeat included.
- Not in the spec, found by measuring: the position slider was 14 px wide in windows of 900 to 1180 px. `FitPlayerBar` now measures the buttons and puts the timeline on a line of its own when little is left for it.
- The demo no longer shows photos in the playlist of "Дизайн-архив".
- Verified: 468 tests, demo at 1440, 1300, 1180, 1100, 900 and 700 px, Russian, English, Ukrainian, dark and light: both menus, download of music and photos, selection, sleep timer (it stopped the music after the track), speed. Not verified: keyboard and mouse by hand, the real account. Checked later the same day: a channel without the right to post has no "…", a topic says "Скачать весь топик", a download can be paused and continued.

### Names stay readable in a narrow window (01.01.2027)
- `NarrowColumns.Hidden` decides, `KeepNameReadable` applies it to each row and the header by their real width: the table gives up type, size, date in this order, the playlist size, date, length. The name keeps at least 220 and 200 px. The columns come back when the window grows. Hidden columns can still be sorted by in the box above the list.
- Verified: 496 tests; demo at 1280, 900 and 700 px, table and playlist, back to 1280 without opening the chat again. Left: at 700 px the name of the track in the player bar is very short.

### Covers from the internet (01.01.2027, research by Duet, asked for by the user)
- `OnlineCovers.cs`: when neither the file nor Telegram has a cover of at least 200 px, the big player asks MusicBrainz for the song and takes the front picture from the Cover Art Archive. The player bar shows only covers found before. Off by default: "Искать обложки в интернете" in the settings says what is sent. Lists never ask.
- Performer and title are sent, not the album as in the research: Telegram does not tell the album of a track.
- A plain search returns hundreds of concert recordings first. So the question leaves out `comment:live` and unofficial releases, and `Albums` drops collections, remixes, concerts and albums of others; the oldest album wins, then singles, then soundtracks.
- One request in 1.2 s (their limit is one a second). The server often answers 503 "busy": up to 6 attempts, and that is never remembered as "nothing found". "Nothing found" holds for 30 days. Pictures lie in `covers` in the data folder, at most 1000 files, named by a hash.
- Their rules ask for contact information in the User-Agent. It is `TG-Media/<version> ( address of the repository )`, allowed by the user on 01.01.2027.
- Last.fm, iTunes, Deezer, Discogs and Spotify are out: by the research their terms forbid it or need an account or a secret key. Those terms were not checked again here.
- In a debug build `TEXPLORER_COVERS_FEED` names a local server; the demo without it asks nobody.
- Verified: 490 tests; real answers of MusicBrainz for "Karma Police", "Группа крови" and "Bohemian Rhapsody" give OK Computer, Группа крови and A Night at the Opera; one real picture by redirect (curl); demo with a local server: nothing is sent while off or when Telegram has a cover, two "busy" answers, the cover in both players. Not verified: the program itself with the real sites, the user's own music.
- Seen once in the demo: right after the start an opened chat went back to "Обзор" (forward was possible). In the code only the button, Backspace, Alt+Left and the side button of the mouse go back, so most likely a real key reached the new window. It did not happen again.

### Big player: larger cover, every button once (01.01.2027, by the spec of Duet)
- The cover takes the free height of the big player, 120 to 360 px (`Covers.Fit`): 360 at 1440x900, 256 at 900x640, 224 there with the playlist open. In a very low window the line under the title goes first, then the cover. Without a picture a note of the same size.
- Sources, each only when it is larger than the one before: mini preview, the picture inside the complete file (`Covers.InFileAsync`, the shell of Windows), `album_cover_thumbnail`, and if the file has none, the widest of `external_album_covers` (`LargeCoverFileId`). Nothing is asked outside Telegram.
- Music has no second row of buttons any more: shuffle and repeat are in the player itself, "Сохранить как…" and "Открыть в Windows" in its menu "…", also at the bottom of the window. What became of them is written in the header (`_stageStatus`). The header names the chat, the track is named under the cover. Next to the playlist in a narrow window the timeline gets its own line: everything in one line left it about 60 px.
- The focus starts on play/pause, so the space bar pauses and no longer closes the player. Videos, documents and ads keep their buttons.
- Verified: 468 tests (sizes, widest cover, an MP3 with and without a picture), demo at 1440x900, 900x640, 900x520 and 900x430, back to the bar, a video with an ad over it. Not verified: real covers of Telegram and their sharpness at 150%, the space bar with a real keyboard, saving and opening from the new menu entries, a full-screen ad video.

### Queue: interface review by Duet (01.01.2027, not started)
Review of the 1.1.2 screenshots, sent by the user's helper in Claude Duet (channel `tg-media`) for the plan; no code yet. Checked against the code on the same day. Duet takes research, specs, texts and review; the code, the build and the checks stay here, and its results are verified before use.
1. Photos in the playlist: only the demo did that; fixed there.
2. "Обзор": done, see above.
3. Player bar and the "downloaded" mark: done, see above.
4. Big player (`MediaPlayerOverlay.cs`): done, see above.
5. The ad is the first thing in the feed. Telegram: in channels ads stand "below all other posts", past the last message (https://core.telegram.org/api/sponsored-messages). Here the newest post is first, so `Ads.Place` puts it above the newest one. It may be moved only within these rules, never hidden; decide after reading how `messages_between` is meant.
6. Playlist rows show size and date, which a listener rarely needs (`BuildTrackRow`); the type column says "Документ (PDF)", make it "PDF" (`BuildTableRow`, sorting by type must still work). Names in a narrow window: done, see above.
7. Playlist header: done, see above.

Order: item 6 with the small changes of the file list; item 5 after a decision of the user.

### Chat photos in the sidebar (01.01.2027)
- Rows show a 22 px photo of the chat, or one letter on a colour (`BuildRowAvatar`). Topics keep their icon. A photo is loaded when its row comes near the screen and is kept, because the list is built anew on every move.
- Verified: 523 tests; demo, dark and light; with 120 more chats 9 photos were loaded at the start, 26 after scrolling, none again after a move. Not verified: the real account.

### Adding the radio track to the profile (01.01.2027)
- On the radio card it is a chip with words, «В профиль» / «В профиле», between «Не нравится» and «Отправить в чат…» (`BuildMyAudioChip`, updated by `UpdateMyAudioButtons`). The chips wrap in a narrow window (`FlowPanel`).
- In lists and in the player bar the icon has the background of a usual round button; on the large player, among other plain buttons, it has none.
- Verified: 523 tests; demo: add, take away, 700 and 1280 px, dark and light, playlist and grid. Not verified: the real account, Narrator.

### Previews of files in the feed (01.01.2027)
- A document or a track that has a preview or a cover in Telegram shows it in the post, 56 px (`BuildFile` in `WorkspaceFeed.cs`). On a cover the play or pause sign stands in a circle. Without a preview, or when the file cannot be opened, the tile is as before.
- The demo gives every second document a preview.
- Verified: 523 tests; demo, dark and light: a document, a track with and without a cover, playing. Not verified: the real account, transparent previews.

### Tags of Saved Messages (01.01.2027)
- Above the menu of one file in Saved Messages: seven tags (those it has, then the most used, then what Telegram offers) and «Все метки…». A click sets a tag or takes it back. Only with Premium (`is_premium` of TDLib) and a connection; without them the row and the filter are left out. Requests go to Saved Messages only (`SetTagAsync`), never to another chat.
- Tags are shown on files in all views and in the feed, up to three and "+1". They follow updates from other devices. Names the user gave to tags are shown as written and never changed.
- A line of tags under the search is a filter in all four modes; the second click shows everything. Back and Forward keep it. `searchSavedMessages` takes no kind of file, so kinds are told apart here. The count is of messages, those without files too. «Скачать весь чат» ignores the filter.
- Several selected files: no row. An album: the tag goes to the message of the file that was clicked; how Telegram shows that is not checked.
- Code: `SavedTags.cs` (requests and answers, tested), `TelegramTags.cs`, `WorkspaceTags.cs`. Demo: `TEXPLORER_DEMO_PREMIUM=0` for an account without Premium; 😎 is refused.
- Verified: 528 tests; demo: set, take back, a refused tag, filter in the four modes, Back, all views, dark and light, 700 to 1280 px, without Premium. Real account (01.01.2027, with the consent of the user): the one tag there, a custom emoji, is shown, the filter finds its post; one test tag on a file without tags was set and taken back at once, and after a restart the list of tags was as before. Not verified: tags on albums, tags with names, many tags, Narrator.
- A custom emoji is named by the usual one it stands for (`KnownEmoji`), «свой значок» only when that is not known.

### Where sponsored messages stand (01.01.2027, rules checked at core.telegram.org/api/sponsored-messages)
- Bots: the bar is above the chat in every mode, with a blue mark before the title. Channels: as before, next to the newest post in the feed, under the list elsewhere. Moving it to the bottom of the feed is not an option: that would nearly hide it.
- Videos: the ads belong to the open viewer. The next video of the same channel asks for nothing new and keeps the timers and the view. They are asked for only when `can_get_video_advertisements` is true.
- Verified: 523 tests; demo: a bot in files and feed, three videos in a row (one request, one view), a new request after closing. Not verified: real advertisements.
- Left: links to subdomains of t.me and to telegram.dog ask for a confirmation the rules do not require.

### Planned: a song with links to streaming services (01.01.2027, the user's decision, no code yet)
- What: when a song is sent from TG-Media, it goes as one message: an ordinary track with a caption (title, artist, album, year) and buttons to the same track on Spotify, YouTube Music, Apple Music, Deezer, YouTube. The sample is the answer of @my_music_share_bot to `/now`, but with the small cover of a track. A rich message with a large cover was considered and not chosen: an ordinary track should stay in the music of the chat and in the playlist here.
- How: only bots may attach buttons (TDLib: `reply_markup` is "for bots only"), so the user's bot makes the message. The program gives the song to the bot, the bot finds the links and offers the track as an inline result with buttons, the program sends it with `sendInlineQueryResultMessage` (already used in `TelegramBots.cs`).
- To find out from the bot's files: whether it can search by artist and title (`/now` takes the track from Spotify or Last.fm), how it gets the links, how a file reaches an inline result, which services the user has switched on.
- Agree on before the code: a look at the card before sending with a way to leave it out; what happens when nothing is found, the bot does not answer, or the chat forbids inline bots (then the song goes alone).
- Spec by Duet: `duet-11-song-links.md` in the notes folder. Answers of the user to it (01.01.2027): register the program at Deezer (the user does it); no song.link; no field for an own YouTube key; "Кино" and "Kino" are different artists; in the caption only the names of the services, without "Слушать:"; the Spotify key of the bot may be used. That key stays in `.env` of the bot, never in this program: its code is public.
- Deezer, tried on 01.01.2027: search works without a key, but `artist:"…" track:"…"` found nothing, plain words did; `track/isrc:…` works.
- Waits for: the files of the bot. The current version is on the user's work PC (worked on there with Codex), do not look for it on this one. Without its token and keys.

### Posts in the search of all chats (01.01.2027, asked for by the user)
- The page "Поиск" threw away messages without a file. Now it has categories above the field: posts (the first and usual one), files, photos and videos, music (`Modes()` in `RenderExplorerWorkspaceAsync`, always opened with posts: the user's decision; only Back returns to the category that was left, `ChatModes.OfSearch`). Posts are a feed of the results (`SearchPostsAsync`), the name of the chat opens the chat.
- The search starts 0.6 s after typing stops, from 2 letters on: with Enter alone the user saw only chats and took it for a search without posts. Sponsored chats still come only after Enter.
- A file found by its name and without a caption is not among posts (`Feed.HasWords`). Posts are told apart by chat and number (`Key`): channels number their messages separately.
- Telegram looks for words, so a part of a word may find nothing. A click opens the chat, not the place of the post in it.
- Telegram sometimes answers a word with an empty list and finds about 100 messages by it a moment later (1 word of 10 on the user's account; the answer itself was not recorded). An empty first page is asked for once more after a second (`FirstPageTwiceIfEmptyAsync`), for posts and files.
- Verified: 540 tests (the request against the real `tdjson.dll`); demo: all categories, the link to the chat, Back, 1280 and 700 px. The user's account (01.01.2027, only reading, counts only): posts are found in channels, groups and private chats. Not verified: the second request on a real empty answer, Enter by hand.
- Later, the user's wish: the feed that Telegram gives to Premium users in the same design, better to read than in Telegram itself. Find out first what TDLib offers for it.

### Decisions of the user on the feed and ads (01.01.2027, passed on by Duet with the user's own words; no code yet)
Specs by Duet, outside the repository: notes folder of this group of sessions, `duet-*.md` (ads in the feed, song with links, text review, README). Check them before use.
1. Feed of a channel: old posts at the top, new ones at the bottom, as in Telegram (the user: "probably"). The ad then stands after the newest post, which is the place the rule names.
2. The official newsfeed of Telegram Premium is to be built, with reactions in it, instead of a feed of our own from several channels. Needs TDLib newer than 1.8.71, see "Feed and order of modes". Its ads have rules of their own: `getNewsfeedSponsoredMessages`, the first after `messages_before_first`, then `messages_between` and at least two screens.
3. Premium users need no ads: only by the official setting of the account (`toggleHasSponsoredMessagesEnabled`, known to 1.8.71), never by hiding ads in the program. Everyone else sees them as before.
- Done: corrections of the English and Ukrainian texts and README by Duet's review. Waiting for the user's choice: "sign out" or "log out", "ad" or "advertisement", "программа" or "приложение".

### Settings in groups and the screen before signing in (01.01.2027, by Duet's spec 09)
- `WorkspaceSettings.cs`: five tabs (account, view, music, storage, about). All cards are built at once and hidden by group, so signing in and updates keep writing to them. Not signed in: the account opens; signed in: the last group since the start, first the view. Deleting all data stands last in the storage, apart.
- Narrow: the other tabs are icons, fields and mode rows shrink, the two clean-up lists go one under the other, the mode and language tabs become lists.
- Before signing in: "Вы не вошли в Telegram" and "Нет связи с Telegram" are two different texts. Items that need the account are muted, a click says what to do. Leaving in the middle of signing in keeps the step ("Продолжить вход"). A renewed QR code no longer pulls the user back to the settings.
- Left out of the spec: a notice about no connection on the first screen (TDLib opens a saved session offline, and without one the sign-in page opens by itself), "Interface" for «Вид» in English ("View" was there already).
- Verified: 523 tests; demo and an empty profile at 1180, 900 and 700 px, dark and light, Russian and Ukrainian, signing out, deleting all data. Not verified: a real QR code, a real loss of connection, Narrator.

### Nothing is lost in a narrow window (01.01.2027, by Duet's spec 08)
- The size and the date stand under the name when their columns are hidden, the length after the performer. A tip shows the full name in the table and the playlist. `NarrowColumns.Filters`: the view box keeps only its icon, then the other two shrink and end in "…".
- Verified: 523 tests; demo at 1280, 900 and 700 px and back, table, grid, playlist, search, Russian and Ukrainian. Not verified: the tips by hand.
- Below about 700 px the header of the playlist overlaps and the player bar is cut off: so the window does not get narrower than 700 px (`LimitWindowWidth`, the user agreed on 01.01.2027; checked in the demo, another scale of the screen was not). Duet's other open points: the gaps of hidden columns (30 to 36 px), the grid with one column at 700 px.

### The lines under the track in the big player (01.01.2027)
- "Performer · Album", below it smaller the chat and the day. The length is only by the slider. The album is read from the complete file (`Covers.AlbumInFileAsync`), Telegram does not tell it: for a track that is still loading it appears later. An album named like the song is left out. In a low window the chat and day go first.
- Verified: 518 tests (the album from a real mp3 with Cyrillic), demo at 1280×860 and 900×640, with and without an album. Not verified: the user's own tracks.

### Tidy names of tracks without tags (01.01.2027)
- `ChatModes.ShownTrack` is what the user sees in the playlist, players, queue, feed, radio page and Windows: "Some_Band_-_Some_Song.mp3" is "Some Song" by "Some Band". The performer is a guess there, so the radio's memory, covers, duplicates and "my audio" still go by `TrackText`. "Files" keeps the real name.
- Verified: 513 tests, demo: playlist, player bar, files. Not verified: the user's own tracks; the big player, mini player, queue, feed and radio page by eye (they call the same function).
- From Duet's review, the user chose to begin with the names. Left: settings in groups with the removal of data apart, the screen before signing in ("Вы не вошли в Telegram").

### Favourite artists from a Spotify archive (01.01.2027, begun)
- `SpotifyImport.Read` takes the zip of "Download your data", reads it on this PC and returns artists, the most listened to first. Written by a helper session, 6 tests. Nothing in the program calls it yet.
- The format was written from memory: compare with the user's real archive when it comes (asked for, up to 5 days). The archive is private, never put it into the repository.
- Next: a button in the choice of artists. `Radio.NextToSearch` takes the latest favourite first, so add the chosen ones from the last to the first. Read outside the UI thread, texts through `Tr`.

### Telegram keys inside the program (01.01.2027, the user's decision)
- Users no longer get `api_id` and `api_hash` of their own: the build takes those of the program from `.env` (not in git, see `.env.example`) and writes them into the assembly (`AddTelegramKeys` in the csproj, `AppKeys.cs`). They can be taken out of the program by anyone who wants to; the user knows. `tools\release.ps1` stops without them. A build without `.env` asks for own keys as before.
- Own keys are entered in «О программе», not on the sign-in screen (on «Аккаунт» only in a build without keys). Own keys (`credentials.dat`) go first, so nothing changes for those who have them. «Вернуть ключи программы» goes back. The program connects by itself at the start only after a sign-in on this PC (`HasSession`).
- Terms checked at core.telegram.org/api/terms: 2.1 the developer gets the keys for the program; 2.2 the first screen says that it works through the Telegram API; on a breach Telegram writes to the account that owns the keys and gives 10 days.
- Verified: 532 tests; with made-up keys: the first screen, one click to the phone step, own keys and back; a build without keys. With the real keys, on empty data: Telegram gives the QR code. Not verified: a sign-in with them to the end.
- The sign-in screen was put in order: the steps stand beside the QR code (under it in a narrow window), "connecting" goes away once the next step is shown, empty messages take no room. In the demo: `TEXPLORER_DEMO_SIGNED_OUT=1`.
- Fixed: the program closed when Telegram asked to sign in before the window was shown (`panel.Parent` is null then).

### Newsfeed of Telegram, reactions, the ad setting (02.01.2027, by specs 10 and 12 of Duet)
- Page "Новости" (`WorkspaceNews.cs`, `TelegramNews.cs`, pure part `Newsfeed.cs`): tabs "Для вас" and "Мои каналы", search by topic, filter by kind, "Слушать", the line where reading stopped, topics, hidden channels, "Подписаться только для новостей" after a question. The button in the sidebar is there only while Telegram opens the newsfeed to the account.
- `getRecommendedNewsfeed` with refresh=false gives the next new portion every time; the block of topics is shown once and only while no topic is chosen.
- Ads stand by `Newsfeed.AdPlaces`: not before the first N posts, at least M posts and two screens apart, one at the end of a short feed. Heights are the lowest possible ones, so places do not move when posts are added.
- Reactions (`WorkspaceReactions.cs`, `TelegramReactions.cs`, `Reactions.cs`) stand under posts of every feed: add, remove, undo. Those of an album belong to its oldest message. Paid ones are only shown.
- "Показывать рекламу Telegram" in the settings, group "Аккаунт": the setting of the account itself (`toggleHasSponsoredMessagesEnabled`), only with Premium. The program hides nothing itself.
- `TEXPLORER_READONLY=1` (Debug): a look at a real account leaves no views, read marks or ad views. `TEXPLORER_DEMO_NEWS=0`: the demo without the newsfeed.
- Checked: 563 tests; the demo (both tabs, search, filter, back, reaction and undo, hiding a channel and undo, joining, topics, offline, ad switch, 700 to 1440 px); the user's account, only reading: both tabs load and go on, no errors. Not checked on the account: setting a reaction, joining, hiding a channel, the ad switch.
- Left out: a button for new posts, search inside "Мои каналы", view metrics (`sendNewsfeedEvent`), translation, the choice of a folder.
- Not done yet: the feed of one channel with old posts on top (the user's choice 1 below "Decisions of the user on the feed and ads").

### Next, planned by the user on 02.01.2027 (not started)
1. Reactions in the feed: fixed on 02.01.2027 after 1.4.0, pull request 1 by Duet, released in 1.4.1. TDLib learns what a channel allows only from its full info and loads that for channels of the newsfeed slowly in the background; until then it hides the reactions of posts and offers none, with no reason. Now a post on the screen loads the full info of its chat once (`LoadReactionsInChatAsync`), and where reactions are off there is no row.
   - Checked: 569 tests; the demo, which now behaves like TDLib here (`TEXPLORER_DEMO_REACTIONS=0`: reactions are off); the user's account, only reading (probe command `reactions`): of 30 recommended posts in 29 channels 8 had reactions on offer before and 28 after, the other 2 channels have them off; loading took 1 s; the flyout shows reactions. Not checked: setting one on the account, needs the user's consent and a chat they name.
2. The feed of one channel: old posts on top, as in Telegram, the ad after the newest post (see "Decisions of the user on the feed and ads").

### TDLib built by GitHub Actions (02.01.2027, agreed to by the user; workflow by Duet, spec 16)
- `.github/workflows/tdlib.yml`, started by hand, makes the DLLs and, with `release_tag`, a prerelease with them (the user agreed to publish them). The update check of the app reads `releases/latest`, which leaves prereleases out.
- First run started on 02.01.2027 with the tag `tdlib-1.8.73-ee3379b45`; its result is not checked yet. The project still uses the package made on this PC; it would need the C++ runtime next to the DLLs of Actions, too.

### Release 1.4.1 (02.01.2027)
- Reactions in the newsfeed. Verified: 569 tests; the published 1.4.0 in a trial folder updated to 1.4.1, a foreign file kept, both started. Not verified: setting a reaction on an account, a clean Windows, the restart button of an update.

### Release 1.4.0 (02.01.2027)
- The newsfeed, reactions, posts in the search of all chats, the ad setting of Premium, TDLib 1.8.73 of our own build, the C++ runtime inside the program.
- Verified: 563 tests; 1.3.1 (the published file) installed silently into a trial folder with Cyrillic and a space, updated to 1.4.0, a foreign file kept, both started, 1.4.0 got to the sign-in screen with its own TDLib and runtime; the copy behind the shortcut opened the user's account without a new sign-in. Not verified: a clean Windows, signing in to the end, the restart button of an update.

### Release 1.3.1 (01.01.2027)
- The section above is in it: keys inside the program and the sign-in screen. A release needs a filled-in `.env`.

### Release 1.3.0 (01.01.2027)
- Tags of Saved Messages, previews in the feed, chat photos in the sidebar, tidy track names, settings in groups, the new icon, a smallest window width of 700 px. `SpotifyImport` is inside but nothing calls it, so the notes do not name it.
- Verified: 528 tests; 1.2.0 installed silently into a trial folder with Cyrillic and a space in its name, updated to 1.3.0 by the installer, a foreign file kept, both started on the same data. Not verified: a clean Windows, the restart button of an update.

### Release 1.2.0 (01.01.2027)
- The big player with a large cover, covers from the internet (off by default), the calmer chat header and player bar, "Обзор" with sections, readable names in a narrow window. Notes by the template in `docs\release-notes.md`.
- Verified: 496 tests; 1.1.2 installed silently into a trial folder with Cyrillic and spaces in its name, updated to 1.2.0 by the installer, a foreign file kept, both started and closed on the same data. The user tried the copy behind the shortcut: "seems to work". After publishing, 1.1.2 found 1.2.0 on GitHub and downloaded it with the right checksum; that file updated the trial copy. In the first half minute GitHub still answered with the old release, so "У вас последняя версия" right after publishing is not an error. Not verified: a clean Windows, the restart button itself (it would have registered the trial folder in Windows).

### Release 1.1.2 (01.01.2027)
- Everything since 1.1.1: radio by taste and without repeats, favourite performers, queue, mini player, sleep timer, even volume, playback with the window closed, duplicates, one list of chats, official sponsored messages.
- Verified: 455 tests; 1.1.1 from GitHub installed into a trial folder with Cyrillic and spaces in its name, updated to 1.1.2 by the installer, both started and closed on the same data; an installed 1.1.1 found 1.1.2 on GitHub, downloaded it, restarted as 1.1.2 with its own button (two clicks: download, restart). The user listened to the new radio: "seems better". Not verified: a clean Windows, real sponsored messages.

### Radio: music that goes together, without repeats (01.01.2027)
- Seen by the user: "Scary Kids Scaring Kids/Kat Leon — Oblivion", "Scary Kids Scaring Kids — Oblivion", ".../Rat Park — Blackout" in a row. Cause: only "feat", "," and ";" were taken off a performer, so each company was another performer, and neither the rest of 15 songs nor the ban on the same song worked.
- `Performers.Voices`: everyone who is heard, known names are not taken apart. A song in `Recent` is now "a+b|title"; older entries are still read. Versions ("- Acoustic", "- Demo") count as the same song on the radio only, not in the search for duplicates, which deletes.
- `RadioSound.cs`: styles from `artists.tsv` and the genre. An artist who is not there (more than half of what the user heard) sounds like the known ones posted in the same channel (`Neighbours` in `radio.json`, at least 5 of them). A track is chosen by how it fits the chosen and liked performers, and by how it goes with the track before. The two first rounds take only what fits; when nothing new is left, songs of long ago come first and performers still rest; the same performer comes back only when nobody else is left, two tracks at a time (`Radio.WhenLittle`).
- Simulation (not in the repository): the user's 41 favorites, 30 made-up channels, 1200 tracks, before and after: same song 14 and 0, same performer within 10 tracks 15 and 0, foreign music 31% and 6%.
- Not verified: how it sounds on the user's account.

### One list of chats on the left (01.01.2027)
- The user chose one list: each chat stands once, in the order of Telegram. A button above it picks all chats, one kind (channels, groups and forums, private chats and bots) or a Telegram folder; the choice is kept as `chatList` in `view.preferences`. The folding sections are gone, and `foldedSections` with them.
- A search ignores the choice and looks through all chats and the archive ("(архив)" after the name). Saved messages have only their own button.
- `ChatLists.cs` decides (tests in `ChatListTests.cs`), `SidebarChats.cs` draws.

## 1. Verified Codebase Snapshot

- **Build & Native Runtime:**
  - `TG-Media.csproj` targets `net10.0-windows10.0.19041.0` (`win-x64`) and references `tdlib.native.win-x64` (1.8.71), `Microsoft.WindowsAppSDK` (2.7.0), `QRCoder` (1.6.0), and `System.Security.Cryptography.ProtectedData` (10.0.0).
  - (2026-12-26, build of 01:32) NuGet packages restored (`dotnet restore`), Release build verified (`0 warnings, 0 errors`), and self-contained publish updated in `publish\win-x64\` (`TExplorer.exe`, `TExplorer.dll`, `tdjson.dll`, `QRCoder.dll`).
  - `build.bat` restored in repo root and stale `TExplorer_Stage5_Source.zip` removed.
- **Post-Launch Fixes from Screenshot Feedback (2026-12-26):**
  - `TelegramService.cs`: fixed `ExtractFolderTitle` to read TDLib 1.8.32+ `chatFolderInfo.name` (`chatFolderName.text.text`) before falling back to legacy `title`, resolving `"Папка (N)"` folder labels.
  - `MainViewModel.cs`: added atomic `view.preferences` persistence (`ViewPreferences` via source-generated `TExplorerJsonContext`) for sort order and Explorer view mode.
  - `App.xaml` & `MainWindow.xaml.cs`: added global `ControlCornerRadius` (10) and `OverlayCornerRadius` (12), harmonized sidebar filter (`Height = 36`), toolbar row (`searchBox`, `searchBtn`, `typeFilter`, `sortBox`, `viewModeBox` all `Height = 38`, `CornerRadius = 10`, `ColumnSpacing = 8`), batch action buttons (`Height = 32`, `CornerRadius = 8`), row action buttons (`30×30`, `CornerRadius = 8`), and table/card corner radii.
  - `MainWindow.xaml.cs`: replaced the binary Table/Grid toggle with a persisted 4-mode `ComboBox` (`ExplorerViewMode`): **Таблица** (Details), **Список** (multi-column compact Windows Explorer list), **Ярлыки** (compact tiles with 50×50 thumbnail previews), and **Сетка** (large thumbnail cards), all backed by virtualized `ItemsRepeater`.
- **Stage 1 Audit Fixes Applied (2026-12-18):**
  - `TdJsonClient.cs`: deadlock-free FIFO ordering in `Start()`/`FlushQueuedUpdates()`, subscriber exception isolation keeping the receive loop alive, synchronized `SendNative`/`DisposeAsync` preventing native use-after-free, guaranteed `Native.Destroy` in `finally`, and direct `JsonObject` passthrough.
  - `TelegramService.cs`: replaced all broken C# verbatim `@type` anonymous objects (which serialized as `"type"` instead of `"@type"`) with `JsonObject` across email code auth, `chatListMain`/`chatListArchive`/`chatListFolder`, `searchChatMessages`, `searchMessages` (`chat_list: null` to include Archive), and `BuildSearchFilter`.
  - `TelegramService.cs`: `loadChats` now loops until TDLib returns error (`404`), `getChats` limit raised to `500`, `RefreshSourcesAsync` serialized via `SemaphoreSlim(1,1)`, `FLOOD_WAIT` regex updated to parse both `FLOOD_WAIT_X` and `retry after X`, dead retry line removed, `OnUpdateReceived` background tasks wrapped with error handling, `DownloadFileAsync` fixed with per-caller `WaitAsync(ct)` + waiter ref-counting + `can_be_downloaded` failure detection, MIME-based extension fallbacks added for unnamed media, and `OptimizeStorageAsync` now uses `immunity_delay = 60`.
  - `MainWindow.xaml.cs`: replaced `Closed += async` with deferred `AppWindow.Closing` shutdown, fixed 2 pre-existing compile errors (`("Источники", () => ShowConnect())` and `_quickLookOverlay` typed as `Grid?`), removed unused `System.Security.Cryptography` import, fixed `ShowTelegramError` to use a single `_authErrorText`, and hardened `DeleteLocalData` state/event cleanup.
- **Stage 2 Audit Fixes Applied (2026-12-18):**
  - `MainWindow.xaml.cs`: replaced `GetCollisionSafePath` + `File.Copy` with atomic async `CopyFileCollisionSafeAsync` (`FileMode.CreateNew` + partial-file cleanup on failure/cancel), eliminating TOCTOU races during concurrent exports and moving copy I/O off the UI thread.
  - `MainWindow.xaml.cs`: linked `batchExportCts` to the active workspace `CancellationToken`, disposed it safely in `finally`, and separated TDLib vs disk/permission error reporting.
  - `MainWindow.xaml.cs`: hardened `SanitizeFileName` against trailing dots/spaces and Windows reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1–9`, `LPT1–9`).
  - `MainWindow.xaml.cs`: added 2-minute timeout, live download progress, and UI-thread context preservation in `AttachOutboundDragHandler` (`DragStarting`); added download progress and background `Task.Run` file copy in `SaveFileAsAsync`.
  - `MainWindow.xaml.cs`: added `ContentDialog` confirmation before TDLib cache cleanup (`OptimizeStorageAsync`) and wrapped `LoadBytesIntoImageAsync` in `try/catch`.
- **Stage 3 Audit Fixes Applied (2026-12-18):**
  - `MainWindow.xaml` & `MainWindow.xaml.cs`: enabled true transparent `Root.Background` when `MicaBackdrop` is active (with translucent sidebar `#CCFFFFFF` / `#CC1E2027`) and added a dedicated 36px `SetTitleBar` drag row clear of Windows 11 caption buttons.
  - `MainWindow.xaml.cs`: eliminated `_mainScroll.ViewChanged` handler leak by wiring a single listener delegating to `_onScrollNearBottom`.
  - `MainWindow.xaml.cs`: fixed Quick Look arrow-key navigation to follow `_quickLookItems` (sorted view order), added `_quickLookCts` cancellation, overlay identity check, `ImageFailed` fallback, instant `MiniThumbnail` preview placeholder, backdrop click-to-close, `closeBtn` focus, and `quickStatus` `MaxWidth`/trimming.
  - `MainWindow.xaml.cs`: preserved `_activeWorkspace` across `SetTheme`, added horizontal scrolling for breadcrumbs, added explicit «Найти» button next to `searchBox`, hid `loadMoreBtn` when `hasMore == false`, improved empty-with-`hasMore` status messaging, added empty state for sidebar filter, stopped caching failed forum topic fetches as `[]`, and added saved DPAPI credentials notice in Settings.
- **Stage 4 WinUI 3 Guidelines & UX Polish Applied (2026-12-18):**
  - `App.xaml` & `MainWindow.xaml.cs`: defined `Light` / `Dark` / `HighContrast` `ThemeDictionaries` semantic brushes with `ThemeBrush(key)` helper honoring `AccessibilitySettings.HighContrast`.
  - `MainWindow.xaml.cs`: replaced emojis across navigation, source tree, toolbar, Table/Grid views, Quick Look, and hero badge with native `Segoe Fluent Icons` / `Segoe MDL2 Assets` `FontIcon` glyphs.
  - `MainWindow.xaml.cs`: added NavigationView-style active item highlight + 3px rounded left accent indicator pill across top nav and source tree (`_selectedNavKey`).
  - `MainWindow.xaml.cs`: replaced `StackPanel` file rendering with virtualized `ItemsRepeater` (`StackLayout` for Table View, responsive `UniformGridLayout` for Grid View) using a reusable `DelegateElementFactory : IElementFactory` and `ExplorerRowHolder` to avoid stacked event handlers.
  - `MainWindow.xaml.cs`: added bounded `_miniThumbCache` and `_thumbFilePathCache` with lazy `ThumbnailFileId` downloading, Table header Select-All tri-state `CheckBox`, clickable sort column headers with sort chevrons synced to `sortBox`, double-tap row Quick Look, `IsDownloaded` green checkmark badge, Grid card hover/actions/chat title, and `ProgressRing` indicators in Quick Look (properly stopped on error) and TDLib cache stats.
- **Complete QR Code Authentication (2026-12-18):**
  - `TelegramService.cs`: exposes `LastPasswordHint` on `authorizationStateWaitPassword`, notifies UI on `authorizationStateWaitRegistration`, and adds `LogOutAsync()` for clean cancellation from QR / code / 2FA back to phone number login.
  - `MainWindow.xaml.cs`: live QR refresh timestamp, step-by-step smartphone instructions, **«Скопировать ссылку входа»** (`tg://login`), **«Отменить QR и войти по номеру»** (clean TDLib `logOut` + client restart), `Enter` key submit across all auth inputs, 2FA password hint display after QR scan, and automatic navigation to **Избранное** on successful login.

## 2. Manual Runtime Verification Checklist

1. Launch `artifacts\step9\TG-Media.exe` (`publish\win-x64\TExplorer.exe` is the old build).
2. In **Настройки и данные**, verify saved DPAPI notice or enter `api_id` / `api_hash` and test **QR-code login** (including cancel-to-phone and 2FA hint if enabled) or phone login.
3. Verify that **Обзор** opens after login, left sidebar source tree (folders, channels, groups, forum topics, archive, empty filter state), **Глобальный поиск** (including Archive).
4. Test Table/Grid toggle (`ItemsRepeater` + responsive `UniformGridLayout` + `ThumbnailFileId` + `IsDownloaded` badge), clickable sort headers, tri-state Select-All checkbox, Quick Look (`Esc`, `←/→`, backdrop click, `ProgressRing`).
5. Test concurrent batch export, outbound Drag & Drop into Windows Explorer, **Тёмная тема** switch preserving active view, TDLib cache stats/cleanup confirmation dialog, and clean window close (`AppWindow.Closing`).
