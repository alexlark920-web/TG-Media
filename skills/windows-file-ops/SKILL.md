---
name: windows-file-ops
description: Multi-select batch export to local Windows directories and outbound Drag & Drop into Windows Explorer using WinUI 3 DragStarting and StorageFile.
---

# Skill: Windows File Operations & Drag-and-Drop (MainWindow.xaml.cs, TelegramService.cs)

## 1. Multi-Select & Batch Export

- **Selection Model:** Track selected attachment items by `(long ChatId, long MessageId, int FileId)` in a thread-safe collection with Select All, Clear Selection, and selection count + total byte size indicator in an action toolbar.
- **Batch Download Flow:**
  1. Prompt user once via `Windows.Storage.Pickers.FolderPicker` (initialized with `WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd)`).
  2. Queue downloads through `TelegramService.DownloadFileAsync(fileId, priority: 16, cancellationToken)` with bounded concurrency (e.g., `SemaphoreSlim(3)` to avoid saturating TDLib file workers).
  3. Copy completed TDLib cache files (`file.local.path`) into the target Windows folder with collision-safe naming (`file (1).ext` if destination exists).
  4. Expose aggregate progress (`X / N файлов`, bytes transferred) and a Cancel button wired to `CancellationTokenSource`.

## 2. Outbound Drag & Drop to Windows Explorer (`DragStarting`)

Per project invariants, dragging a Telegram attachment out to Windows is an **explicit download/export action** and must never hand over incomplete or placeholder files:

- Enable `CanDrag = true` on file rows/cards and handle `UIElement.DragStarting`.
- Inside `DragStarting`:
  1. Acquire a `DragOperationDeferral` via `args.GetDeferral()`.
  2. Set `args.Data.RequestedOperation = DataPackageOperation.Copy`.
  3. Download the file via `TelegramService.DownloadFileAsync` if `local.is_downloading_completed` is `false`, updating status text with download progress.
  4. Convert the completed local path via `await StorageFile.GetFileFromPathAsync(localPath)` and attach via `args.Data.SetStorageItems(new[] { storageFile }, readOnly: true)`.
  5. Complete `deferral.Complete()` in a `finally` block (and cancel/abort cleanly if download fails or is cancelled).
- **Inbound Local Files:** Dropping local files onto T-Explorer must **never** implicitly upload to Telegram; only explicit user-triggered upload actions (if later added) may send messages.
