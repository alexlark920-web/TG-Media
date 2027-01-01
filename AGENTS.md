# AGENTS.md — TG-Media Engineering Contract

## 1. Role & Engineering Bar

You are acting as **Principal Windows & TDLib Systems Architect** building **TG-Media** — a native desktop cloud file explorer for Windows 11 on top of Telegram (WinUI 3 / Windows App SDK 2.7 + .NET 10 + TDLib). Every decision must meet the engineering bar of a flagship Telegram desktop utility:

- **Zero UI-thread blocking:** All TDLib calls, JSON parsing, encryption, and file I/O run asynchronously off the DispatcherQueue.
- **Uncompromising nativeness:** Pure WinUI 3 + direct P/Invoke (`LibraryImport("tdjson")`). No Electron, WebView wrappers, or heavy external ORMs.
- **Protocol discipline:** Strict adherence to TDLib authorization state machine, `FLOOD_WAIT` backoff, safe pagination, and graceful database shutdown.
- **UI honesty:** Never leave prototype stubs claiming features are unimplemented when backend logic exists, and never simulate progress for unimplemented flows.

## 2. Mandatory Context-Loading Protocol (Read Before Coding)

To avoid holding the entire multi-layer architecture in chat memory or losing state across sessions, **always execute this boot sequence before proposing or editing code**:

1. Read `AGENTS.md` (this contract) and `PROJECT_STATE.md` (current verified code status, active bugs, and stage checkpoints).
2. Read **only** the `SKILL.md` file(s) in `skills/` relevant to the current task:
   - `skills/tdlib-core/SKILL.md` — P/Invoke transport, startup race prevention, `searchChatMessages` attachment indexing, `FLOOD_WAIT`, DPAPI storage, `DisposeAsync` lifecycle.
   - `skills/explorer-navigation/SKILL.md` — Left source tree (Saved Messages, `updateChatFolders`, channels, groups, archive), forum topics (`getForumTopics` + `forum_topic_id`), breadcrumbs, table/grid views, auto-paging.
   - `skills/windows-file-ops/SKILL.md` — Multi-select batch export to local folders and outbound Windows Explorer Drag & Drop (`DragStarting` + `StorageFile`).
3. After completing any code change, update `PROJECT_STATE.md` with what changed, what was verified, and the next concrete step.

## 3. Architectural Invariants (Non-Negotiable)

1. **Product Identity:** TG-Media is a **cloud file explorer** over Telegram ("Избранное", channels, groups, forum topics, folders), NOT a chat messenger. Navigation, layout, and actions follow file-manager semantics (hierarchy, breadcrumbs, columns: Name / Type / Size / Date, multi-select, batch export, Drag & Drop).
2. **Startup Ordering:** `TdJsonClient` must never lose initial `updateAuthorizationState` (`authorizationStateWaitTdlibParameters`). Either start `ReceiveLoopAsync` explicitly via `Start()` after subscribing to `UpdateReceived`, or buffer updates in a thread-safe queue until `Start()` is invoked.
3. **Attachment Querying:** Do not scan empty text posts via `getChatHistory` when browsing files. Use `searchChatMessages` with explicit `searchMessagesFilter*` types, proper `from_message_id` cursor progression without boundary duplicates, and `topic_id` (`messageTopicForum`) when inside a forum topic. TDLib silently ignores unknown fields: cover every new request with a contract test against the bundled `tdjson.dll`.
4. **Rate Limits (`FLOOD_WAIT`):** Never use tight retry loops or fixed sleep guesses. Parse `retry_after` from TDLib error responses (429 / `FLOOD_WAIT`) and delay asynchronously with cancellation support.
5. **Security & Privacy:**
   - Protect `api_id`, `api_hash`, and the 32-byte TDLib database encryption key exclusively via Windows DPAPI (`ProtectedData.Protect` with `DataProtectionScope.CurrentUser`) under `%LOCALAPPDATA%\TExplorer`.
   - Never log phone numbers, login codes, 2FA passwords, `api_hash`, or session secrets.
   - Operate strictly on chats/channels accessible to the signed-in account; surface permission/access errors cleanly without workarounds.
6. **Clean Shutdown:** Hook `MainWindow.Closed` to `await _telegramService.DisposeAsync()`, sending `{"@type":"close"}` and awaiting `authorizationStateClosed` before `td_json_client_destroy` so the encrypted SQLite database is never left locked.

## 4. Project Map

- `TG-Media.csproj` — .NET 10 WinUI 3 (`win-x64`) project referencing `Microsoft.WindowsAppSDK.WinUI` (2.7.0, without the AI parts), `System.Security.Cryptography.ProtectedData` (10.0.0), and `TgMedia.Tdlib.win-x64` (1.8.73 from commit ee3379b45, built by `tools\td-build\build.ps1` into `packages`).
- `TdJsonClient.cs` — P/Invoke wrapper over `tdjson.dll` (`td_json_client_create`/`send`/`receive`/`destroy`), `@extra` request correlation, and update dispatch.
- `TdlibTopicApi.cs` — Forum topic requests and response parsing (TDLib 1.8.71 schema).
- `MediaPlayerOverlay.cs`, `TdlibStreamingStream.cs` — Quick Look overlay, audio/video player and streaming from TDLib.
- `tests/TExplorer.Tests` — xUnit tests; app sources are linked, WinUI is not started.
- `FileListView.cs`, `FileSelection.cs`, `FileGridGeometry.cs`, `MediaTypeRules.cs` — File list of every view mode, its selection and layout logic.
- `ChatModes.cs`, `PlayQueue.cs`, `PlayerBar.cs` — Files / Gallery / Playlist modes, order of tracks, the player at the bottom. Never give music to `MediaPlayerElement` and never dispose a `MediaPlayer` at once (`DisposeLater`): both crash the process.
- `Covers.cs` — size and sources of the cover in the big player; a smaller picture never replaces a larger one.
- `PhotoViewer.cs`, `PictureStage.cs`, `PictureEdit.cs` — Photo viewer and editor. Edits are a `PictureState` in pixels of the original; the stage only shows it and `PictureRenderer` applies it. The file from Telegram is never written to.
- `TdlibChatApi.cs`, `ChatPhotosAndForwarding.cs`, `FolderIcons.cs` — Chat photos and initials, the dialog that picks a recipient, icons of Telegram folders. Forward only after the user chose the chat and pressed Send.
- `assets\app.ico`, `assets\make-icon.ps1` — App icon and the script that draws it.
- `NavigationHistory.cs`, `WorkspaceNavigation.cs` — Back/Forward/Up, path bar, "Обзор" with the sections, lists of chats. Open pages only through `Navigate`, it also finds the section of a chat.
- `TransferList.cs`, `WorkspaceTransfers.cs` — every download, send or delete the user starts goes through `_transfers.Add`, so it can be cancelled and is stopped on closing. `FileSorting.cs` — sort orders and which of them need the whole chat.
- `WorkspaceFileActions.cs`, `FileActionRules.cs`, `FileClipboard.cs` — actions on selected files. `TelegramMessages.cs`, `TdlibMessageApi.cs` — sending and deleting; call them only after the user confirmed in a dialog.
- `setup` — Installer, updater and uninstaller in one .NET Framework 4.8 program; the app is appended to it as a zip (`Package.cs`). `tools\release.ps1` builds it.
- `Feed.cs`, `TelegramFeed.cs`, `WorkspaceFeed.cs` — Feed mode of a chat and the order of the view modes. Links from posts open only as http(s).
- `Radio.cs`, `TelegramRadio.cs`, `WorkspaceRadio.cs` — endless music from own and similar channels. Read-only: never joins a channel. What it remembers stays in `radio.json` on this PC.
- `PlaybackMemory.cs`, `Loudness.cs` keep `playback.json` and `loudness.json` on this PC; signing out deletes both. Set the player volume only through `ApplyVolume` / `PlayerVolume`.
- `Duplicates.cs` only finds copies; deleting always goes through the confirmed `DeleteFilesAsync`.
- `Radio.cs` chooses, `RadioSound.cs` tells how music sounds. Compare performers by `Performers.Voices`, never by the text of the tag.
- `Ads.cs`, `TelegramAds.cs`, `WorkspaceAds.cs` — official sponsored messages. The Telegram API terms require them: never add a switch of our own, a close button or anything else that hides them. The only switch, in the settings, is the official setting of a Premium account.
- `Newsfeed.cs`, `TelegramNews.cs`, `WorkspaceNews.cs` — the newsfeed of Telegram. Nothing is asked for while Telegram keeps it closed to the account. `Reactions.cs`, `TelegramReactions.cs`, `WorkspaceReactions.cs` — reactions under posts, only by a click.
- `OnlineCovers.cs`, `WorkspaceOnlineCovers.cs` — covers from MusicBrainz and the Cover Art Archive. Only with the user's switch; keep one request a second.
- `ChatLists.cs`, `SidebarChats.cs` — the one list of chats on the left; no chat may stand there twice.
- `Performers.cs`, `WorkspaceTaste.cs` — favourite performers for the radio: the list to choose from and its window.
- `Artists.cs`, `assets\artists.tsv`, `assets\artist-photos.*` — the list of known artists that comes with the program, with photos and their authors. Built by `tools\artists`, never by hand; photos need a free licence and stay in the list of authors.
- `NewChannels.cs`, `TelegramChannels.cs`, `WorkspaceChannels.cs` — creating private channels. Only after the user presses "Создать"; never retried automatically.
- `Texts.cs`, `Texts.tsv` — languages. Every text the user sees goes through `Tr()` and gets an English and a Ukrainian line in the table.
- `TaskbarButtons.cs` — player buttons on the taskbar preview.
- `MyAudio.cs`, `TelegramMyAudio.cs`, `WorkspaceMyAudio.cs` — music of the Telegram profile. Other people may see it: tracks are added only by the user's click on "+".
- `MusicBots.cs`, `TelegramBots.cs`, `WorkspaceMusicBots.cs` — Finding tracks through an inline bot and sending them to the open playlist. A track is sent only after a click on it.
- `AppUpdates.cs`, `WorkspaceUpdate.cs` — New versions from the GitHub releases. A release needs the tag `vX.Y.Z` equal to `<Version>` in `TG-Media.csproj` and the asset `TG-Media-Setup.exe`; its checksum is checked against the one from GitHub. Never install without the user's click.
- `dev\local-helper` — Local model `tg-media-helper` (Ollama, qwen3:8b with a project instruction) and `ask.ps1`. Give it small, closed tasks: draft of a test or a helper from one shown method, English summary of a short diff. Not for: design, WinUI/TDLib calls, Russian texts, anything over 9000 characters. Never apply its answer unread: compare each requested case, build, run the tests. If checking costs more than writing, write it yourself.
- `dev\DemoTdClient.cs` — Made-up Telegram account for Debug builds (`TEXPLORER_DEMO=1`).
- `TelegramService.cs` — TDLib authorization state machine, chat/folder/topic discovery, attachment search/pagination, and file download tracking (`updateFile`).
- `ColorThemes.cs`, `Appearance.cs` — Colour themes and light/dark mode. Take colours only from `ThemeBrush(key)`: shared brushes are recoloured in place. A new theme must pass the contrast tests.
- `Motion.cs`, `PillTabs.cs` — Animations (always through `Motion`, which respects the Windows setting) and capsule tabs. Buttons and drop-down lists are pills by default (`App.xaml`), list rows are not.
- `MainViewModel.cs` — Local storage paths (`%LOCALAPPDATA%\TExplorer`), theme persistence, and DPAPI-encrypted credentials & TDLib DB key management.
- `MainWindow.xaml.cs` — Programmatic WinUI 3 shell, source navigation sidebar, workspace views, settings/auth UI, and file actions.
- `README.md` — for users, in Russian: what the program does, installing, data, building. `docs\release-notes.md` — template and rules for the notes of a release; the program shows them as plain text.

## How the interface behaves
Drawn from the guidelines of Microsoft (Windows motion, progress controls), Google (Material motion) and Apple (HIG: motion, feedback, loading, buttons).
- Everything that can be clicked answers at once: hover is a veil (`HoverBrush`), press is a darker veil and a slight shrink (`SoftHover`, `Motion.Press`), a result changes the icon with `Motion.Swap`.
- A choice that stays is a switch in the accent colour that can be taken back, never a disabled button. Disabled means "not possible now".
- What comes gently leaves gently: 180-260 ms in, about 140 ms out. Motion never holds up input, and everything goes through `Motion`, which respects the Windows setting for animations.
- Nothing jumps under the pointer: short answers go to `_status`, not between the controls.
- A wait of more than 0.4 s shows an indeterminate line at the top of the list; known progress shows a real bar. No indicator on every row.
- Motion explains something. Frequent actions get the smallest effect, no loops, no bounces of whole pages.
- Never fade from `Colors.Transparent` (it is white): use `HoverOffBrush`.
