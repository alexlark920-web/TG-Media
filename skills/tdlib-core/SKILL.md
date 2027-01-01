---
name: tdlib-core
description: TDLib P/Invoke transport, startup synchronization, attachment search/pagination, FLOOD_WAIT handling, DPAPI encryption, and graceful shutdown for TG-Media.
---

# Skill: TDLib Core & Lifecycle (TdJsonClient.cs, TelegramService.cs, MainViewModel.cs)

## 1. Native Transport & Startup Ordering (`TdJsonClient.cs`)

- **Library binding:** `[LibraryImport("tdjson", EntryPoint = "td_json_client_*")]` targeting the package `TgMedia.Tdlib.win-x64` (1.8.73, commit ee3379b45, built by `tools\td-build\build.ps1`).
- **Missing DLL diagnostics:** Wrap `Native.Create()` in `try/catch (DllNotFoundException)` and throw a clear diagnostic message naming `tdjson.dll` and native runtime dependencies in the application output directory.
- **No startup race condition:**
  - Do **not** drop updates emitted immediately after `td_json_client_create()` (`authorizationStateWaitTdlibParameters`).
  - Either start `Task.Run(ReceiveLoopAsync)` inside an explicit `Start()` method called **after** `TelegramService` subscribes to `UpdateReceived`, or queue incoming updates in a `ConcurrentQueue<string>` and flush them when `Start()` is called.
- **Buffer safety:** `td_json_client_receive` owns the returned UTF-8 pointer until the next receive call on that client. Always copy via `Marshal.PtrToStringUTF8(value)` immediately before parsing or continuing the loop.

## 2. Attachment Indexing Without Empty-Post Scanning (`TelegramService.cs`)

- **Prefer `searchChatMessages` over `getChatHistory` when browsing files:**
  - Method `@type`: `"searchChatMessages"`
  - Fields:
    - `"chat_id"`: `long`
    - `"query"`: `string` (empty `""` for all matching attachments, or user search text)
    - `"sender_id"`: `null`
    - `"from_message_id"`: `long` (`0` for first page; `oldestMessageId` for subsequent pages)
    - `"offset"`: `0`
    - `"limit"`: `100` (TDLib max; TDLib may return fewer items even when more exist — stop paging only when `messages.Length == 0`)
    - `"filter"`: `{ "@type": "searchMessagesFilterDocument" }` (or `"searchMessagesFilterPhotoAndVideo"`, `"searchMessagesFilterAudio"`, `"searchMessagesFilterVoiceNote"`)
    - `"topic_id"`: `null` for the whole chat, or `{ "@type": "messageTopicForum", "forum_topic_id": int }` inside a topic (build it with `TdlibTopicApi`; the older `message_thread_id` field is silently ignored by 1.8.71)
- **Boundary deduplication:** When `from_message_id != 0` and `offset == 0`, TDLib can return the boundary message `from_message_id` again. Always skip `message.id == fromMessageId` while advancing `oldestMessageId = Math.Min(oldestMessageId, message.id)`.

## 3. Rate Limits & Error Handling

- Inspect returned `{"@type":"error","code":429,"message":"FLOOD_WAIT_X"}` (or `retry_after` field when present).
- Parse the integer delay `X` seconds and `await Task.Delay(TimeSpan.FromSeconds(X), cancellationToken)`.
- Surface inaccessible/deleted chat errors (`400` / `403`) to the UI cleanly; never attempt access-control workarounds.

## 4. Security & Graceful Shutdown

- Keep `credentials.dat` and `tdlib.key` DPAPI-encrypted (`DataProtectionScope.CurrentUser`) in `%LOCALAPPDATA%\TExplorer`, zeroing plaintext byte arrays via `CryptographicOperations.ZeroMemory`.
- Never log phone numbers, auth codes, 2FA passwords, or `api_hash`.
- On window close (`MainWindow.Closed`), `await _telegramService.DisposeAsync()`, which sends `{"@type":"close"}`, waits up to 5s for `authorizationStateClosed`, cancels the receive loop, and calls `td_json_client_destroy`.
