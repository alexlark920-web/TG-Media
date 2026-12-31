# PROJECT_STATE.md — T-Explorer Live Status

Last verified against project files: **2026-12-26 (Post-Launch UI & TDLib Folder Name Fixes — Published win-x64)**

## 1. Verified Codebase Snapshot

- **Build & Native Runtime:**
  - `TExplorer.csproj` targets `net10.0-windows10.0.19041.0` (`win-x64`) and references `tdlib.native.win-x64` (1.8.71), `Microsoft.WindowsAppSDK` (2.7.0), `QRCoder` (1.6.0), and `System.Security.Cryptography.ProtectedData` (10.0.0).
  - NuGet packages restored (`dotnet restore`), Release build verified (`0 warnings, 0 errors`), and self-contained publish updated in `publish\win-x64\` (`TExplorer.exe`, `TExplorer.dll`, `tdjson.dll`, `QRCoder.dll`).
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

1. Launch `publish\win-x64\TExplorer.exe`.
2. In **Настройки и данные**, verify saved DPAPI notice or enter `api_id` / `api_hash` and test **QR-code login** (including cancel-to-phone and 2FA hint if enabled) or phone login.
3. Verify auto-navigation to **Избранное**, left sidebar source tree (folders, channels, groups, forum topics, archive, empty filter state), **Глобальный поиск** (including Archive).
4. Test Table/Grid toggle (`ItemsRepeater` + responsive `UniformGridLayout` + `ThumbnailFileId` + `IsDownloaded` badge), clickable sort headers, tri-state Select-All checkbox, Quick Look (`Esc`, `←/→`, backdrop click, `ProgressRing`).
5. Test concurrent batch export, outbound Drag & Drop into Windows Explorer, **Тёмная тема** switch preserving active view, TDLib cache stats/cleanup confirmation dialog, and clean window close (`AppWindow.Closing`).
