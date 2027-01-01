using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TExplorer;

internal sealed partial class TelegramService : IAsyncDisposable
{
    private readonly MainViewModel _storage;
    private readonly TelegramCredentials _credentials;
    private readonly ITdClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<int, DownloadOperation> _downloads = new();
    private readonly ConcurrentDictionary<long, string> _chatTitleCache = new();
    private readonly ConcurrentDictionary<long, SupergroupMeta> _supergroupMeta = new();
    private readonly ConcurrentDictionary<long, bool> _isBot = new();
    private readonly ConcurrentDictionary<long, TelegramChat> _chatCache = new();
    private List<TelegramChatFolder> _folders = [];
    private readonly object _foldersLock = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private int _parametersInitialized;
    private int _databaseKeyChecked;
    private int _sourcesLoaded;

    public long? SavedMessagesChatId { get; private set; }
    public bool IsReady { get; private set; }
    public bool IsOffline { get; private set; }
    public string? LastPasswordHint { get; private set; }

    public event Action<string>? StatusChanged;
    public event Action<string>? AuthorizationInputRequired;
    public event Action<string>? QrCodeLinkUpdated;
    public event Action<TelegramSourceTree>? SourcesUpdated;
    public event Action<TelegramFileState>? FileStateUpdated;

    /// <summary>A chat got, changed or lost a message. True: lost.</summary>
    public event Action<long, bool>? ChatChanged;
    public event Action? ConnectionRestored;

    /// <summary>Files kept outside TDLib, by file id. They are used first, so they work without a connection.</summary>
    public ConcurrentDictionary<int, string> LocalCopies { get; } = new();

    private bool _isPreloadSkipped;
    private volatile bool _needsSignIn;
    public event Action<string>? ErrorOccurred;

    public TelegramService(MainViewModel storage, TelegramCredentials credentials, ITdClient? client = null)
    {
        _storage = storage;
        _credentials = credentials;
        _client = client ?? new TdJsonClient();
        _client.UpdateReceived += OnUpdateReceived;
    }

    public void Start()
    {
        StatusChanged?.Invoke(Tr("Подключаемся к Telegram…"));
        _client.Start();
    }

    private void OnUpdateReceived(string message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (!root.TryGetProperty("@type", out var typeProp))
                return;

            var type = typeProp.GetString();
            if (HandleTagUpdate(type, root))
                return;
            switch (type)
            {
                case "updateAuthorizationState" when root.TryGetProperty("authorization_state", out var state):
                    _ = HandleAuthorizationStateAsync(state.Clone());
                    break;

                case "updateConnectionState" when root.TryGetProperty("state", out var connection):
                    if (connection.TryGetProperty("@type", out var connType))
                    {
                        var wasOffline = IsOffline;
                        IsOffline = connType.GetString() is "connectionStateWaitingForNetwork" or "connectionStateConnectingToProxy" or "connectionStateConnecting";
                        if (wasOffline && !IsOffline)
                        {
                            if (_isPreloadSkipped)
                                _ = SafeRefreshSourcesAsync();
                            ConnectionRestored?.Invoke();
                        }
                        var label = connType.GetString() switch
                        {
                            "connectionStateWaitingForNetwork" => Tr("Нет связи с Telegram"),
                            "connectionStateConnectingToProxy" => Tr("Подключение к прокси…"),
                            "connectionStateConnecting" => Tr("Подключение к серверам Telegram…"),
                            "connectionStateUpdating" => Tr("Синхронизация данных…"),
                            "connectionStateReady" => _needsSignIn ? Tr("Вы не вошли в Telegram") : string.Empty, // Only trouble is worth a place on the screen.
                            _ => Tr("Состояние сети обновлено")
                        };
                        StatusChanged?.Invoke(label);
                    }
                    break;

                case "updateNewMessage" when root.TryGetProperty("message", out var newMessage) && newMessage.TryGetProperty("chat_id", out var inChat):
                    ChatChanged?.Invoke(inChat.GetInt64(), false);
                    break;

                case "updateMessageContent" when root.TryGetProperty("chat_id", out var changedChat): // Bots often send a stub first and put the track in later.
                    ChatChanged?.Invoke(changedChat.GetInt64(), false);
                    break;

                case "updateDeleteMessages" when root.TryGetProperty("chat_id", out var fromChat) &&
                                                 root.TryGetProperty("is_permanent", out var isPermanent) && isPermanent.GetBoolean():
                    ChatChanged?.Invoke(fromChat.GetInt64(), true);
                    break;

                case "updateFile" when root.TryGetProperty("file", out var file):
                    HandleUploadProgress(file);
                    HandleFileUpdate(file);
                    break;

                case "updateMessageSendSucceeded" or "updateMessageSendFailed":
                    HandleSendResult(root);
                    break;

                case "updateSupergroup" when root.TryGetProperty("supergroup", out var sg):
                    if (sg.TryGetProperty("id", out var sgIdEl) && sgIdEl.TryGetInt64(out var sgId))
                    {
                        var isChannel = sg.TryGetProperty("is_channel", out var chEl) && chEl.GetBoolean();
                        var isForum = sg.TryGetProperty("is_forum", out var fmEl) && fmEl.GetBoolean();
                        _supergroupMeta[sgId] = new SupergroupMeta(isChannel, isForum, TdlibChatApi.CanPost(sg));
                    }
                    break;

                case "updateChatFolders" when root.TryGetProperty("chat_folders", out var foldersEl) && foldersEl.ValueKind == JsonValueKind.Array:
                    var parsedFolders = new List<TelegramChatFolder>();
                    foreach (var folderEl in foldersEl.EnumerateArray())
                    {
                        if (!folderEl.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var folderId))
                            continue;
                        var title = ExtractFolderTitle(folderEl);
                        var icon = folderEl.TryGetProperty("icon", out var iconEl) && iconEl.TryGetProperty("name", out var iconNameEl)
                            ? iconNameEl.GetString() ?? string.Empty
                            : string.Empty;
                        parsedFolders.Add(new TelegramChatFolder(folderId, title, icon, []));
                    }
                    lock (_foldersLock)
                    {
                        _folders = parsedFolders;
                    }
                    if (IsReady)
                        _ = SafeRefreshSourcesAsync();
                    break;
            }
        }
        catch (JsonException)
        {
            ErrorOccurred?.Invoke(Tr("Telegram прислал данные в неожиданном виде."));
        }
    }

    private static string ExtractFolderTitle(JsonElement folderEl)
    {
        // TDLib 1.8.32+ chatFolderInfo uses "name" (chatFolderName { text: formattedText { text: "..." } }).
        // Fall back to legacy "title" for compatibility with older TDLib schemas.
        JsonElement nameEl;
        if (!folderEl.TryGetProperty("name", out nameEl) &&
            !folderEl.TryGetProperty("title", out nameEl))
        {
            return Tr("Папка");
        }

        string? extracted = null;
        if (nameEl.ValueKind == JsonValueKind.String)
        {
            extracted = nameEl.GetString();
        }
        else if (nameEl.ValueKind == JsonValueKind.Object &&
                 nameEl.TryGetProperty("text", out var formattedEl))
        {
            if (formattedEl.ValueKind == JsonValueKind.String)
            {
                extracted = formattedEl.GetString();
            }
            else if (formattedEl.ValueKind == JsonValueKind.Object &&
                     formattedEl.TryGetProperty("text", out var rawTextEl) &&
                     rawTextEl.ValueKind == JsonValueKind.String)
            {
                extracted = rawTextEl.GetString();
            }
        }

        return string.IsNullOrWhiteSpace(extracted) ? Tr("Папка") : extracted.Trim();
    }

    private async Task HandleAuthorizationStateAsync(JsonElement state)
    {
        if (!state.TryGetProperty("@type", out var stateTypeProperty))
            return;

        var stateType = stateTypeProperty.GetString() ?? string.Empty;
        _needsSignIn = stateType.StartsWith("authorizationStateWait", StringComparison.Ordinal) &&
                       stateType is not ("authorizationStateWaitTdlibParameters" or "authorizationStateWaitEncryptionKey");
        try
        {
            switch (stateType)
            {
                case "authorizationStateWaitTdlibParameters":
                    if (Interlocked.Exchange(ref _parametersInitialized, 1) == 0)
                        await InitializeParametersAsync().ConfigureAwait(false);
                    break;

                case "authorizationStateWaitEncryptionKey":
                    if (Interlocked.Exchange(ref _databaseKeyChecked, 1) == 0)
                        await CheckDatabaseKeyAsync().ConfigureAwait(false);
                    break;

                case "authorizationStateWaitPhoneNumber":
                    AuthorizationInputRequired?.Invoke("phone");
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;

                case "authorizationStateWaitOtherDeviceConfirmation":
                    if (state.TryGetProperty("link", out var linkElement) && linkElement.ValueKind == JsonValueKind.String)
                    {
                        var link = linkElement.GetString();
                        if (!string.IsNullOrWhiteSpace(link))
                        {
                            QrCodeLinkUpdated?.Invoke(link);
                            StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                        }
                    }
                    break;

                case "authorizationStateWaitCode":
                    AuthorizationInputRequired?.Invoke("code");
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;

                case "authorizationStateWaitPassword":
                    LastPasswordHint = state.TryGetProperty("password_hint", out var hintEl) && hintEl.ValueKind == JsonValueKind.String
                        ? hintEl.GetString()
                        : null;
                    AuthorizationInputRequired?.Invoke("password");
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;

                case "authorizationStateWaitEmailAddress":
                    AuthorizationInputRequired?.Invoke("email");
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;

                case "authorizationStateWaitEmailCode":
                    AuthorizationInputRequired?.Invoke("email_code");
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;

                case "authorizationStateWaitRegistration":
                    AuthorizationInputRequired?.Invoke("registration");
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;

                case "authorizationStateReady":
                    IsReady = true;
                    StatusChanged?.Invoke(string.Empty);
                    if (Interlocked.Exchange(ref _sourcesLoaded, 1) == 0)
                        await RefreshSourcesAsync().ConfigureAwait(false);
                    break;

                case "authorizationStateLoggingOut":
                    IsReady = false;
                    StatusChanged?.Invoke(Tr("Выходим из аккаунта…"));
                    break;

                case "authorizationStateClosing":
                    IsReady = false;
                    StatusChanged?.Invoke(Tr("Отключаемся от Telegram…"));
                    break;

                case "authorizationStateClosed":
                    IsReady = false;
                    StatusChanged?.Invoke(Tr("Вы не вошли в Telegram"));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException or JsonException or TimeoutException)
        {
            ErrorOccurred?.Invoke(Tr("Не удалось войти в Telegram. Проверьте настройки подключения и повторите попытку."));
        }
    }

    private async Task SafeRefreshSourcesAsync()
    {
        try
        {
            await RefreshSourcesAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            ErrorOccurred?.Invoke(Tr("Не удалось обновить список чатов и папок."));
        }
    }

    private async Task InitializeParametersAsync()
    {
        var databasePath = Path.Combine(_storage.DataDirectory, "tdlib", "database");
        var filesPath = Path.Combine(_storage.DataDirectory, "tdlib", "files");
        Directory.CreateDirectory(databasePath);
        Directory.CreateDirectory(filesPath);
        var encryptionKey = _storage.GetOrCreateDatabaseKey();
        try
        {
            var parameters = new
            {
                use_test_dc = false,
                database_directory = databasePath,
                files_directory = filesPath,
                database_encryption_key = Convert.ToBase64String(encryptionKey),
                use_file_database = true,
                use_chat_info_database = true,
                use_message_database = true,
                use_secret_chats = false,
                api_id = _credentials.ApiId,
                api_hash = _credentials.ApiHash,
                system_language_code = "ru",
                device_model = "Windows PC",
                system_version = Environment.OSVersion.VersionString,
                application_version = "1.0.0"
            };
            await SendAuthCheckedAsync("setTdlibParameters", parameters).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encryptionKey);
        }
    }

    private async Task CheckDatabaseKeyAsync()
    {
        var key = _storage.GetOrCreateDatabaseKey();
        try
        {
            await SendAuthCheckedAsync("checkDatabaseEncryptionKey", new
            {
                encryption_key = Convert.ToBase64String(key)
            }).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public Task SubmitPhoneAsync(string phone) =>
        SendAuthCheckedAsync("setAuthenticationPhoneNumber", new { phone_number = phone.Trim() });

    public Task RequestQrCodeAsync() =>
        SendAuthCheckedAsync("requestQrCodeAuthentication", new { other_user_ids = Array.Empty<long>() });

    public Task SubmitCodeAsync(string code) =>
        SendAuthCheckedAsync("checkAuthenticationCode", new { code = code.Trim() });

    public Task SubmitPasswordAsync(string password) =>
        SendAuthCheckedAsync("checkAuthenticationPassword", new { password });

    public Task SubmitEmailAsync(string email) =>
        SendAuthCheckedAsync("setAuthenticationEmailAddress", new { email_address = email.Trim() });

    public Task SubmitEmailCodeAsync(string code) =>
        SendAuthCheckedAsync("checkAuthenticationEmailCode", new JsonObject
        {
            ["code"] = new JsonObject
            {
                ["@type"] = "emailAddressAuthenticationCode",
                ["code"] = code.Trim()
            }
        });

    public Task<SignOutResult> SignOutAsync() => TdlibSignOut.RunAsync(_client, TimeSpan.FromSeconds(20), _lifetime.Token);

    public async Task LogOutAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await _client.SendAsync("logOut", null, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // Caller will dispose and recreate TelegramService either way.
        }
    }

    private async Task SendAuthCheckedAsync(string method, object parameters)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var response = await SendTdlibAsync(method, parameters, timeout.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        if (root.TryGetProperty("@type", out var type) && type.GetString() == "error")
        {
            var code = root.TryGetProperty("code", out var codeElement) ? codeElement.GetInt32() : 0;
            var description = root.TryGetProperty("message", out var messageElement) ? messageElement.GetString() : null;
            ErrorOccurred?.Invoke(SafeErrorText(code, description));
        }
    }

    private async Task<string> SendTdlibAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await _client.SendAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(response);
            var root = doc.RootElement;
            if (root.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
            {
                var code = root.TryGetProperty("code", out var codeEl) ? codeEl.GetInt32() : 0;
                var msg = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() ?? string.Empty : string.Empty;
                var retryAfter = ParseFloodWaitSeconds(code, msg, root);
                if (retryAfter > 0 && attempt < 2)
                {
                    StatusChanged?.Invoke(Tr($"Telegram просит подождать {retryAfter} сек…"));
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(retryAfter, 1, 120)), cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }
            return response;
        }

        throw new InvalidOperationException(Tr("Telegram не ответил после нескольких попыток."));
    }

    private static int ParseFloodWaitSeconds(int code, string message, JsonElement root)
    {
        if (root.TryGetProperty("retry_after", out var retryEl) && retryEl.TryGetInt32(out var retrySec) && retrySec > 0)
            return retrySec;

        if (code == 429 || message.Contains("FLOOD_WAIT", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("retry after", StringComparison.OrdinalIgnoreCase))
        {
            var match = FloodWaitRegex().Match(message);
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                return parsed;
            return 5;
        }

        return 0;
    }

    [GeneratedRegex(@"(?:FLOOD_WAIT[_\s:]*|retry\s+after\s+)(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex FloodWaitRegex();

    private static string SafeErrorText(int code, string? description)
    {
        if (description?.Contains("FLOOD_WAIT", StringComparison.OrdinalIgnoreCase) == true || code == 429)
            return Tr("Telegram временно ограничил запросы. Подождите и повторите попытку.");

        return code switch
        {
            400 => Tr("Telegram отклонил введённые данные или текущий шаг."),
            401 => Tr("Telegram не принял код подтверждения или пароль 2FA."),
            403 => Tr("Нет прав доступа к выбранному чату или каналу."),
            _ => Tr("Telegram не выполнил запрос. Проверьте подключение и повторите попытку.")
        };
    }

    public async Task RefreshSourcesAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        _isPreloadSkipped = false;
        try
        {
            var meResponse = await SendTdlibAsync("getMe", null, ct).ConfigureAwait(false);
            using var meDoc = JsonDocument.Parse(meResponse);
            var myId = meDoc.RootElement.TryGetProperty("id", out var myIdEl) && myIdEl.TryGetInt64(out var parsedMyId)
                ? parsedMyId
                : 0;

            if (myId != 0)
            {
                try
                {
                    var savedResp = await SendTdlibAsync("createPrivateChat", new JsonObject { ["user_id"] = myId, ["force"] = false }, ct).ConfigureAwait(false);
                    using var savedDoc = JsonDocument.Parse(savedResp);
                    if (savedDoc.RootElement.TryGetProperty("id", out var savedIdEl) && savedIdEl.TryGetInt64(out var savedId))
                    {
                        SavedMessagesChatId = savedId;
                        _chatTitleCache[savedId] = Tr("Избранное");
                    }
                }
                catch
                {
                    // Ignore if Saved Messages chat cannot be pre-created; fallback below still detects it.
                }
            }

            var mainChatList = new JsonObject { ["@type"] = "chatListMain" };
            var archiveChatList = new JsonObject { ["@type"] = "chatListArchive" };
            await PreloadChatListAsync(mainChatList, ct).ConfigureAwait(false);
            await PreloadChatListAsync(archiveChatList, ct).ConfigureAwait(false);

            var mainChatIds = await GetChatIdsAsync(mainChatList, ct).ConfigureAwait(false);
            var archiveChatIds = await GetChatIdsAsync(archiveChatList, ct).ConfigureAwait(false);

            var mainChats = new List<TelegramChat>();
            foreach (var chatId in mainChatIds)
            {
                var chat = await ResolveChatAsync(chatId, myId, isArchive: false, ct).ConfigureAwait(false);
                if (chat is not null)
                    mainChats.Add(chat);
            }

            var archiveChats = new List<TelegramChat>();
            foreach (var chatId in archiveChatIds)
            {
                var chat = await ResolveChatAsync(chatId, myId, isArchive: true, ct).ConfigureAwait(false);
                if (chat is not null)
                    archiveChats.Add(chat);
            }

            List<TelegramChatFolder> currentFolders;
            lock (_foldersLock)
            {
                currentFolders = [.. _folders];
            }

            var hydratedFolders = new List<TelegramChatFolder>(currentFolders.Count);
            foreach (var folder in currentFolders)
            {
                var folderList = new JsonObject
                {
                    ["@type"] = "chatListFolder",
                    ["chat_folder_id"] = folder.Id
                };
                await PreloadChatListAsync(folderList, ct).ConfigureAwait(false);
                var folderChatIds = await GetChatIdsAsync(folderList, ct).ConfigureAwait(false);
                foreach (var fChatId in folderChatIds)
                {
                    if (!_chatCache.ContainsKey(fChatId))
                        await ResolveChatAsync(fChatId, myId, isArchive: false, ct).ConfigureAwait(false);
                }
                hydratedFolders.Add(folder with { IncludedChatIds = folderChatIds });
            }

            SourcesUpdated?.Invoke(new TelegramSourceTree(
                mainChats,
                archiveChats,
                hydratedFolders,
                _chatCache.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)));
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Without a connection TDLib does not refuse a request but holds it back. False: do not wait for this one.</summary>
    public async Task<bool> AnswersAsync(Task request, CancellationToken ct)
    {
        var offline = 0;
        while (await Task.WhenAny(request, Task.Delay(500, ct)).ConfigureAwait(false) != request)
        {
            ct.ThrowIfCancellationRequested();
            offline = IsOffline ? offline + 1 : 0;
            if (offline >= 6)
                return false;
        }
        return true;
    }

    /// <summary>False only when Telegram says so; without an answer a message is taken as existing.</summary>
    public async Task<bool> MessageExistsAsync(long chatId, long messageId, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        using var doc = JsonDocument.Parse(await SendTdlibAsync("getMessage", TdlibMessageApi.BuildGetMessage(chatId, messageId), linked.Token).ConfigureAwait(false));
        return !(doc.RootElement.TryGetProperty("code", out var code) && code.TryGetInt32(out var number) && number == 404);
    }

    private TelegramFileState? LocalCopy(int fileId) =>
        LocalCopies.TryGetValue(fileId, out var path) && new FileInfo(path) is { Exists: true } file
            ? new TelegramFileState(fileId, path, file.Length, 0, file.Length, file.Length, false, true, true)
            : null;

    private async Task PreloadChatListAsync(JsonObject chatList, CancellationToken ct)
    {
        // Once one list has gone without an answer, the others would only add their own wait.
        for (var i = 0; i < 10 && !_isPreloadSkipped; i++)
        {
            var request = SendTdlibAsync("loadChats", new JsonObject
            {
                ["chat_list"] = chatList.DeepClone(),
                ["limit"] = 100
            }, ct);
            if (!await AnswersAsync(request, ct).ConfigureAwait(false))
            {
                _isPreloadSkipped = true; // The chats known from last time are enough until the connection is back.
                break;
            }
            var resp = await request.ConfigureAwait(false);

            using var doc = JsonDocument.Parse(resp);
            var root = doc.RootElement;
            if (root.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
                break;
        }
    }

    private async Task<IReadOnlyList<long>> GetChatIdsAsync(JsonObject chatList, CancellationToken ct)
    {
        var response = await SendTdlibAsync("getChats", new JsonObject
        {
            ["chat_list"] = chatList.DeepClone(),
            ["limit"] = 500
        }, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(response);
        var root = doc.RootElement;
        if (!root.TryGetProperty("chat_ids", out var idsEl) || idsEl.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<long>();
        foreach (var el in idsEl.EnumerateArray())
        {
            if (el.TryGetInt64(out var id))
                result.Add(id);
        }
        return result;
    }

    private async Task<TelegramChat?> ResolveChatAsync(long chatId, long myId, bool isArchive, CancellationToken ct)
    {
        var response = await SendTdlibAsync("getChat", new { chat_id = chatId }, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(response);
        var root = doc.RootElement;
        if (!root.TryGetProperty("@type", out var typeEl) || typeEl.GetString() != "chat")
            return null;

        var rawTitle = root.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String
            ? titleEl.GetString() ?? Tr("Без названия")
            : Tr("Без названия");
        var unreadCount = root.TryGetProperty("unread_count", out var unreadEl) && unreadEl.TryGetInt32(out var uc)
            ? uc
            : 0;

        var isSavedMessages = false;
        var isForum = false;
        var canPost = true;
        long supergroupId = 0;
        var isBot = false;
        var category = ChatCategory.PrivateOrBot;

        if (root.TryGetProperty("type", out var chatTypeObj) &&
            chatTypeObj.TryGetProperty("@type", out var tdChatTypeEl))
        {
            var tdChatType = tdChatTypeEl.GetString();
            switch (tdChatType)
            {
                case "chatTypePrivate":
                    if (chatTypeObj.TryGetProperty("user_id", out var userIdEl) &&
                        userIdEl.TryGetInt64(out var uid) &&
                        uid == myId)
                    {
                        isSavedMessages = true;
                        SavedMessagesChatId = chatId;
                        category = ChatCategory.SavedMessages;
                    }
                    else if (chatTypeObj.TryGetProperty("user_id", out var otherIdEl) && otherIdEl.TryGetInt64(out var otherId))
                    {
                        isBot = await IsBotAsync(otherId, ct).ConfigureAwait(false);
                    }
                    break;

                case "chatTypeBasicGroup":
                    category = ChatCategory.GroupOrForum;
                    break;

                case "chatTypeSupergroup":
                    if (chatTypeObj.TryGetProperty("supergroup_id", out var sgIdEl) && sgIdEl.TryGetInt64(out supergroupId))
                    {
                        var meta = await GetSupergroupMetaAsync(supergroupId, ct).ConfigureAwait(false);
                        isForum = meta.IsForum;
                        canPost = meta.CanPost;
                        category = meta.IsChannel ? ChatCategory.Channel : ChatCategory.GroupOrForum;
                    }
                    break;
            }
        }

        var title = isSavedMessages ? Tr("Избранное") : rawTitle;
        _chatTitleCache[chatId] = title;
        var (photoFileId, miniPhoto) = TdlibChatApi.ReadPhoto(root);
        var chat = new TelegramChat(chatId, title, category, isSavedMessages, isForum, supergroupId, unreadCount, photoFileId, miniPhoto, canPost, isBot);
        _chatCache[chatId] = chat;
        return chat;
    }

    private async Task<bool> IsBotAsync(long userId, CancellationToken ct)
    {
        if (_isBot.TryGetValue(userId, out var known))
            return known;
        using var doc = JsonDocument.Parse(await SendTdlibAsync("getUser", TdlibChatApi.BuildGetUser(userId), ct).ConfigureAwait(false));
        return _isBot[userId] = TdlibChatApi.IsBot(doc.RootElement);
    }

    private async Task<SupergroupMeta> GetSupergroupMetaAsync(long supergroupId, CancellationToken ct)
    {
        if (_supergroupMeta.TryGetValue(supergroupId, out var cached))
            return cached;

        var resp = await SendTdlibAsync("getSupergroup", new { supergroup_id = supergroupId }, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(resp);
        var root = doc.RootElement;
        var isChannel = root.TryGetProperty("is_channel", out var chEl) && chEl.GetBoolean();
        var isForum = root.TryGetProperty("is_forum", out var fmEl) && fmEl.GetBoolean();
        var meta = new SupergroupMeta(isChannel, isForum, TdlibChatApi.CanPost(root));
        _supergroupMeta[supergroupId] = meta;
        return meta;
    }

    public async Task<IReadOnlyList<TelegramForumTopic>> GetForumTopicsAsync(long chatId, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var resp = await SendTdlibAsync("getForumTopics", TdlibTopicApi.BuildGetForumTopics(chatId), linked.Token).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(resp);
        var root = doc.RootElement;
        if (root.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
            throw new InvalidOperationException(Tr("Не удалось загрузить темы форума."));

        return TdlibTopicApi.ParseForumTopics(chatId, root);
    }

    public async Task<TelegramMediaPage> SearchChatMediaAsync(
        long chatId,
        int forumTopicId,
        long fromMessageId,
        MediaFilterKind filterKind,
        string query,
        CancellationToken cancellationToken = default,
        SavedTag? tag = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;

        var collected = new List<TelegramMediaItem>();
        var cursor = fromMessageId;
        var hasMore = true;
        var chatTitle = await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);

        // When filterKind == All, TDLib returns text messages too; sweep up to 4 pages so files appear reliably.
        var maxSweeps = filterKind == MediaFilterKind.All || tag is not null ? 4 : 1;
        for (var sweep = 0; sweep < maxSweeps; sweep++)
        {
            var resp = await SendTdlibAsync(
                tag is null ? "searchChatMessages" : "searchSavedMessages",
                tag is null ? TdlibTopicApi.BuildSearchChatMessages(chatId, forumTopicId, cursor, query, BuildSearchFilter(filterKind)) : SavedTags.BuildSearch(tag, query, cursor),
                ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(resp);
            var root = doc.RootElement;
            if (root.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
            {
                var code = root.TryGetProperty("code", out var cEl) ? cEl.GetInt32() : 0;
                throw new InvalidOperationException(code == 403
                    ? Tr("Нет доступа к сообщениям этого чата.")
                    : Tr("Не удалось загрузить файлы чата."));
            }

            if (!root.TryGetProperty("messages", out var messagesEl) || messagesEl.ValueKind != JsonValueKind.Array)
            {
                hasMore = false;
                break;
            }

            var messageCount = messagesEl.GetArrayLength();
            if (messageCount == 0)
            {
                hasMore = false;
                break;
            }

            long oldestInBatch = cursor;
            foreach (var msg in messagesEl.EnumerateArray())
            {
                if (!msg.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var msgId))
                    continue;

                // Boundary deduplication when from_message_id != 0 and offset == 0
                if (cursor != 0 && msgId == cursor)
                    continue;

                oldestInBatch = oldestInBatch == 0 ? msgId : Math.Min(oldestInBatch, msgId);

                if (!msg.TryGetProperty("content", out var contentEl))
                    continue;

                NoteTags(chatId, msgId, msg);
                if (!TryParseMediaItem(chatId, chatTitle, msg, contentEl, out var item) || tag is not null && !Suits(item.Kind, filterKind))
                    continue;

                collected.Add(item);
            }

            if (oldestInBatch == cursor || oldestInBatch == 0)
            {
                hasMore = false;
                break;
            }

            cursor = oldestInBatch;
            if (collected.Count >= 30)
                break;
        }

        return new TelegramMediaPage(collected, cursor, string.Empty, hasMore);
    }

    public async Task<TelegramMediaPage> SearchGlobalMediaAsync(
        string nextOffset,
        MediaFilterKind filterKind,
        string query,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;

        var collected = new List<TelegramMediaItem>();
        var cursorOffset = nextOffset ?? string.Empty;
        var hasMore = true;

        var maxSweeps = filterKind == MediaFilterKind.All ? 4 : 2;
        for (var sweep = 0; sweep < maxSweeps; sweep++)
        {
            var resp = await SendTdlibAsync("searchMessages", new JsonObject
            {
                ["chat_list"] = null,
                ["query"] = query ?? string.Empty,
                ["offset"] = cursorOffset,
                ["limit"] = 100,
                ["filter"] = BuildSearchFilter(filterKind),
                ["min_date"] = 0,
                ["max_date"] = 0
            }, ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(resp);
            var root = doc.RootElement;
            if (root.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
                throw new InvalidOperationException(Tr("Не удалось выполнить глобальный поиск по чатам Telegram."));

            var nextCursor = root.TryGetProperty("next_offset", out var nextEl) && nextEl.ValueKind == JsonValueKind.String
                ? nextEl.GetString() ?? string.Empty
                : string.Empty;

            if (!root.TryGetProperty("messages", out var messagesEl) || messagesEl.ValueKind != JsonValueKind.Array || messagesEl.GetArrayLength() == 0)
            {
                cursorOffset = string.Empty;
                hasMore = false;
                break;
            }

            foreach (var msg in messagesEl.EnumerateArray())
            {
                var chatId = msg.TryGetProperty("chat_id", out var chatIdEl) && chatIdEl.TryGetInt64(out var cid) ? cid : 0;
                if (chatId == 0)
                    continue;

                if (!msg.TryGetProperty("content", out var contentEl))
                    continue;

                var chatTitle = await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);
                if (TryParseMediaItem(chatId, chatTitle, msg, contentEl, out var item))
                {
                    NoteTags(chatId, item.MessageId, msg);
                    collected.Add(item);
                }
            }

            cursorOffset = nextCursor;
            if (string.IsNullOrEmpty(cursorOffset))
            {
                hasMore = false;
                break;
            }

            if (collected.Count >= 30)
                break;
        }

        return new TelegramMediaPage(collected, 0, cursorOffset, hasMore && !string.IsNullOrEmpty(cursorOffset));
    }

    private async Task<string> ResolveChatTitleAsync(long chatId, CancellationToken ct)
    {
        if (_chatTitleCache.TryGetValue(chatId, out var cached))
            return cached;

        try
        {
            var resp = await SendTdlibAsync("getChat", new { chat_id = chatId }, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(resp);
            if (doc.RootElement.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String)
            {
                var title = titleEl.GetString() ?? Tr($"Чат {chatId}");
                _chatTitleCache[chatId] = title;
                return title;
            }
        }
        catch
        {
        }

        return Tr($"Чат {chatId}");
    }

    private static JsonObject BuildSearchFilter(MediaFilterKind filterKind) => new()
    {
        ["@type"] = filterKind switch
        {
            MediaFilterKind.Documents => "searchMessagesFilterDocument",
            MediaFilterKind.PhotosAndVideos => "searchMessagesFilterPhotoAndVideo",
            MediaFilterKind.Audio => "searchMessagesFilterAudio",
            _ => "searchMessagesFilterEmpty"
        }
    };

    private static bool TryParseMediaItem(
        long chatId,
        string chatTitle,
        JsonElement message,
        JsonElement content,
        out TelegramMediaItem item)
    {
        item = default!;
        if (!message.TryGetProperty("id", out var msgIdEl) || !msgIdEl.TryGetInt64(out var messageId))
            return false;

        var forumTopicId = TdlibTopicApi.ReadForumTopicId(message);

        if (!content.TryGetProperty("@type", out var typeEl))
            return false;

        var contentType = typeEl.GetString();
        JsonElement fileObj;
        string kind;
        string? rawName = null;
        string mimeType = string.Empty;
        int width = 0;
        int height = 0;
        int duration = 0;
        string performerOrTitle = string.Empty;
        var problem = string.Empty;
        int thumbFileId = 0;
        int largeCoverFileId = 0;
        string? miniThumbBase64 = null;

        switch (contentType)
        {
            case "messagePhoto":
                if (!content.TryGetProperty("photo", out var photo) ||
                    !photo.TryGetProperty("sizes", out var sizes) ||
                    sizes.ValueKind != JsonValueKind.Array ||
                    sizes.GetArrayLength() == 0)
                    return false;

                var preview = sizes[ChatModes.PreviewSize(sizes.EnumerateArray().Select(s => (ReadInt(s, "width"), ReadInt(s, "height"))).ToList())];
                if (preview.TryGetProperty("photo", out var smallFile) &&
                    smallFile.TryGetProperty("id", out var smallIdEl) &&
                    smallIdEl.TryGetInt32(out var parsedSmallId))
                {
                    thumbFileId = parsedSmallId;
                }

                var largest = sizes[sizes.GetArrayLength() - 1];
                if (!largest.TryGetProperty("photo", out fileObj))
                    return false;

                width = ReadInt(largest, "width");
                height = ReadInt(largest, "height");
                miniThumbBase64 = ReadMiniThumbnail(photo);
                kind = "Изображение";
                mimeType = "image/jpeg";
                rawName = $"photo_{messageId}.jpg";
                break;

            case "messageVideo":
                if (!content.TryGetProperty("video", out var video) || !video.TryGetProperty("video", out fileObj))
                    return false;
                kind = "Видео";
                rawName = ReadString(video, "file_name");
                mimeType = ReadString(video, "mime_type") ?? "video/mp4";
                width = ReadInt(video, "width");
                height = ReadInt(video, "height");
                duration = ReadInt(video, "duration");
                miniThumbBase64 = ReadMiniThumbnail(video);
                thumbFileId = ReadThumbnailFileId(video);
                break;

            case "messageAnimation":
                if (!content.TryGetProperty("animation", out var anim) || !anim.TryGetProperty("animation", out fileObj))
                    return false;
                kind = "Анимация";
                rawName = ReadString(anim, "file_name");
                mimeType = ReadString(anim, "mime_type") ?? "video/mp4";
                width = ReadInt(anim, "width");
                height = ReadInt(anim, "height");
                duration = ReadInt(anim, "duration");
                miniThumbBase64 = ReadMiniThumbnail(anim);
                thumbFileId = ReadThumbnailFileId(anim);
                break;

            case "messageAudio":
                if (!content.TryGetProperty("audio", out var audio) || !audio.TryGetProperty("audio", out fileObj))
                    return false;
                kind = "Аудио";
                rawName = ReadString(audio, "file_name");
                mimeType = ReadString(audio, "mime_type") ?? "audio/mpeg";
                duration = ReadInt(audio, "duration");
                var performer = ReadString(audio, "performer");
                var trackTitle = ReadString(audio, "title");
                performerOrTitle = string.Join(" — ", new[] { performer, trackTitle }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (MusicBots.StubProblem(content) is { } stub)
                {
                    var isLoading = stub.Length == 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ReadInt(message, "date") < 180;
                    problem = isLoading ? TelegramMediaItem.BotIsLoading : Tr($"Не загрузился: {(stub.Length > 0 ? stub : Tr("бот так и не прислал трек"))}.");
                    performerOrTitle = trackTitle ?? "";
                    rawName = $"{(string.IsNullOrWhiteSpace(trackTitle) ? Tr("Трек") : trackTitle)} ({(isLoading ? Tr("загружается") : Tr("не загрузился"))}).mp3";
                }
                miniThumbBase64 = ReadMiniThumbnail(audio, "album_cover_minithumbnail");
                thumbFileId = ReadThumbnailFileId(audio, "album_cover_thumbnail");
                largeCoverFileId = Covers.LargestFileId(audio);
                break;

            case "messageDocument":
                if (!content.TryGetProperty("document", out var doc) || !doc.TryGetProperty("document", out fileObj))
                    return false;
                kind = "Документ";
                rawName = ReadString(doc, "file_name");
                mimeType = ReadString(doc, "mime_type") ?? "application/octet-stream";
                miniThumbBase64 = ReadMiniThumbnail(doc);
                thumbFileId = ReadThumbnailFileId(doc);
                break;

            case "messageVoiceNote":
                if (!content.TryGetProperty("voice_note", out var voice) || !voice.TryGetProperty("voice", out fileObj))
                    return false;
                kind = "Голосовое";
                mimeType = ReadString(voice, "mime_type") ?? "audio/ogg";
                duration = ReadInt(voice, "duration");
                rawName = $"voice_{messageId}.ogg";
                break;

            case "messageVideoNote":
                if (!content.TryGetProperty("video_note", out var videoNote) || !videoNote.TryGetProperty("video", out fileObj))
                    return false;
                kind = "Видеокружок";
                mimeType = "video/mp4";
                duration = ReadInt(videoNote, "duration");
                width = ReadInt(videoNote, "length");
                height = width;
                miniThumbBase64 = ReadMiniThumbnail(videoNote);
                thumbFileId = ReadThumbnailFileId(videoNote);
                rawName = $"videonote_{messageId}.mp4";
                break;

            default:
                return false;
        }

        if (!fileObj.TryGetProperty("id", out var fileIdEl) || !fileIdEl.TryGetInt32(out var fileId))
            return false;

        var size = fileObj.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var parsedSize) && parsedSize > 0
            ? parsedSize
            : (fileObj.TryGetProperty("expected_size", out var expEl) && expEl.TryGetInt64(out var parsedExp) ? parsedExp : 0);

        var isDownloaded = false;
        string? localPath = null;
        if (fileObj.TryGetProperty("local", out var localEl))
        {
            isDownloaded = localEl.TryGetProperty("is_downloading_completed", out var compEl) && compEl.GetBoolean();
            if (isDownloaded && localEl.TryGetProperty("path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String)
                localPath = pathEl.GetString();
        }

        var name = string.IsNullOrWhiteSpace(rawName)
            ? $"{kind}_{messageId}{GuessExtensionFromMime(mimeType)}"
            : rawName;
        var extension = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(extension))
            extension = kind.ToUpperInvariant();

        var dateSeconds = message.TryGetProperty("date", out var dateEl) && dateEl.TryGetInt64(out var parsedDate) ? parsedDate : 0;
        var caption = content.TryGetProperty("caption", out var capObj) &&
                      capObj.TryGetProperty("text", out var capText) &&
                      capText.ValueKind == JsonValueKind.String
            ? capText.GetString() ?? string.Empty
            : string.Empty;

        item = new TelegramMediaItem(
            chatId,
            chatTitle,
            messageId,
            forumTopicId,
            fileId,
            name,
            kind,
            extension,
            mimeType,
            size,
            DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, dateSeconds)),
            caption,
            width,
            height,
            duration,
            performerOrTitle,
            thumbFileId,
            miniThumbBase64,
            isDownloaded,
            localPath,
            problem,
            largeCoverFileId);
        return true;
    }

    private static string? ReadMiniThumbnail(JsonElement container, string field = "minithumbnail")
    {
        if (container.TryGetProperty(field, out var mini) &&
            mini.ValueKind == JsonValueKind.Object &&
            mini.TryGetProperty("data", out var dataEl) &&
            dataEl.ValueKind == JsonValueKind.String)
        {
            return dataEl.GetString();
        }
        return null;
    }

    private static int ReadThumbnailFileId(JsonElement container, string field = "thumbnail")
    {
        if (container.TryGetProperty(field, out var thumb) &&
            thumb.ValueKind == JsonValueKind.Object &&
            thumb.TryGetProperty("file", out var fileEl) &&
            fileEl.TryGetProperty("id", out var idEl) &&
            idEl.TryGetInt32(out var id))
        {
            return id;
        }
        return 0;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed)
            ? parsed
            : 0;

    private static string GuessExtensionFromMime(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        "image/gif" => ".gif",
        "video/mp4" => ".mp4",
        "video/webm" => ".webm",
        "video/quicktime" => ".mov",
        "audio/mpeg" => ".mp3",
        "audio/ogg" => ".ogg",
        "audio/mp4" or "audio/m4a" => ".m4a",
        "audio/flac" => ".flac",
        "application/pdf" => ".pdf",
        "application/zip" => ".zip",
        _ => ".bin"
    };

    public async Task<string> DownloadFileAsync(
        int fileId,
        IProgress<TelegramDownloadProgress>? progress,
        CancellationToken cancellationToken,
        int priority = 16)
    {
        if (LocalCopy(fileId) is { } kept)
            return kept.LocalPath;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;

        DownloadOperation operation;
        while (true)
        {
            operation = _downloads.GetOrAdd(fileId, _ => new DownloadOperation());
            if (Interlocked.Increment(ref operation.Waiters) > 0 && !operation.Removed)
                break;

            // Operation is tearing down; retry getting/creating a fresh entry.
            Interlocked.Decrement(ref operation.Waiters);
        }

        if (progress is not null)
            operation.Subscribers.Add(progress);

        if (Interlocked.Exchange(ref operation.Started, 1) == 0)
        {
            _ = StartDownloadOperationAsync(fileId, priority, operation);
        }

        var cancelledByCaller = false;
        try
        {
            return await operation.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelledByCaller = true;
            throw;
        }
        finally
        {
            var remaining = Interlocked.Decrement(ref operation.Waiters);
            if (remaining <= 0 && (cancelledByCaller || operation.Completion.Task.IsCompleted))
            {
                operation.Removed = true;
                _downloads.TryRemove(new KeyValuePair<int, DownloadOperation>(fileId, operation));
                if (cancelledByCaller && !operation.Completion.Task.IsCompleted)
                {
                    try
                    {
                        await _client.SendAsync("cancelDownloadFile", new { file_id = fileId, only_if_pending = false }, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }

    private async Task StartDownloadOperationAsync(int fileId, int priority, DownloadOperation operation)
    {
        try
        {
            var response = await SendTdlibAsync("downloadFile", new JsonObject
            {
                ["file_id"] = fileId,
                ["priority"] = priority,
                ["offset"] = 0,
                ["limit"] = 0,
                ["synchronous"] = false
            }, _lifetime.Token).ConfigureAwait(false);

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            if (root.TryGetProperty("@type", out var type) && type.GetString() == "error")
            {
                operation.Completion.TrySetException(new InvalidOperationException(Tr("Telegram не разрешил скачивание этого файла.")));
                return;
            }

            if (root.TryGetProperty("local", out var local))
            {
                if (local.TryGetProperty("is_downloading_completed", out var completed) && completed.GetBoolean() &&
                    local.TryGetProperty("path", out var path) && !string.IsNullOrEmpty(path.GetString()))
                {
                    operation.Completion.TrySetResult(path.GetString()!);
                }
                else if (local.TryGetProperty("can_be_downloaded", out var canDl) && !canDl.GetBoolean())
                {
                    operation.Completion.TrySetException(new InvalidOperationException(Tr("Файл недоступен для скачивания.")));
                }
                else
                {
                    ReportProgress(root, operation);
                }
            }
        }
        catch (Exception ex)
        {
            operation.Completion.TrySetException(ex);
        }
    }

    private void HandleFileUpdate(JsonElement file)
    {
        var state = ParseFileState(file);
        if (state is null)
            return;

        try
        {
            FileStateUpdated?.Invoke(state);
        }
        catch
        {
            // Isolate streaming listener errors from TDLib receive loop.
        }

        if (!_downloads.TryGetValue(state.FileId, out var operation))
            return;

        var update = new TelegramDownloadProgress(state.DownloadedSize, state.TotalSize);
        foreach (var sub in operation.Subscribers)
            sub.Report(update);

        if (state.IsDownloadingCompleted && !string.IsNullOrEmpty(state.LocalPath))
        {
            operation.Completion.TrySetResult(state.LocalPath);
        }
        else if (state.IsDownloadingActive)
        {
            operation.SawActive = true;
        }
        else if (operation.SawActive && !state.CanBeDownloaded)
        {
            operation.Completion.TrySetException(new InvalidOperationException(Tr("Загрузка файла прервана.")));
        }
    }

    public async Task<TelegramFileState?> GetFileAsync(int fileId, CancellationToken cancellationToken = default)
    {
        if (LocalCopy(fileId) is { } kept)
            return kept;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var resp = await SendTdlibAsync("getFile", new JsonObject { ["file_id"] = fileId }, linked.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(resp);
        return ParseFileState(doc.RootElement);
    }

    public async Task<TelegramFileState?> RequestFileStreamAsync(
        int fileId,
        long offset,
        long limit,
        int priority = 32,
        CancellationToken cancellationToken = default)
    {
        if (LocalCopy(fileId) is { } kept)
            return kept;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var resp = await SendTdlibAsync("downloadFile", new JsonObject
        {
            ["file_id"] = fileId,
            ["priority"] = priority,
            ["offset"] = Math.Max(0, offset),
            ["limit"] = Math.Max(0, limit),
            ["synchronous"] = false
        }, linked.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(resp);
        return ParseFileState(doc.RootElement);
    }

    public async Task CancelFileDownloadAsync(int fileId)
    {
        try
        {
            await _client.SendAsync("cancelDownloadFile", new { file_id = fileId, only_if_pending = false }, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static TelegramFileState? ParseFileState(JsonElement file)
    {
        if (file.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
            return null;
        if (!file.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var fileId))
            return null;

        var totalSize = file.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var s) && s > 0
            ? s
            : (file.TryGetProperty("expected_size", out var expEl) && expEl.TryGetInt64(out var exp) ? exp : 0);

        string localPath = string.Empty;
        long downloadOffset = 0;
        long downloadedPrefix = 0;
        long downloadedSize = 0;
        var isActive = false;
        var isCompleted = false;
        var canBeDownloaded = true;

        if (file.TryGetProperty("local", out var local))
        {
            if (local.TryGetProperty("path", out var pEl) && pEl.ValueKind == JsonValueKind.String)
                localPath = pEl.GetString() ?? string.Empty;
            if (local.TryGetProperty("download_offset", out var doEl) && doEl.TryGetInt64(out var dOff))
                downloadOffset = dOff;
            if (local.TryGetProperty("downloaded_prefix_size", out var dpEl) && dpEl.TryGetInt64(out var dPref))
                downloadedPrefix = dPref;
            if (local.TryGetProperty("downloaded_size", out var dsEl) && dsEl.TryGetInt64(out var dSize))
                downloadedSize = dSize;
            if (local.TryGetProperty("is_downloading_active", out var actEl))
                isActive = actEl.GetBoolean();
            if (local.TryGetProperty("is_downloading_completed", out var cmpEl))
                isCompleted = cmpEl.GetBoolean();
            if (local.TryGetProperty("can_be_downloaded", out var cbdEl))
                canBeDownloaded = cbdEl.GetBoolean();
        }

        return new TelegramFileState(
            fileId,
            localPath,
            totalSize,
            downloadOffset,
            downloadedPrefix,
            downloadedSize,
            isActive,
            isCompleted,
            canBeDownloaded);
    }

    private static void ReportProgress(JsonElement file, DownloadOperation operation)
    {
        if (!file.TryGetProperty("local", out var local))
            return;

        var downloaded = local.TryGetProperty("downloaded_size", out var downloadedEl) && downloadedEl.TryGetInt64(out var d) ? d : 0;
        var total = file.TryGetProperty("expected_size", out var totalEl) && totalEl.TryGetInt64(out var t) ? t :
            file.TryGetProperty("size", out totalEl) && totalEl.TryGetInt64(out t) ? t : 0;

        var update = new TelegramDownloadProgress(downloaded, total);
        foreach (var sub in operation.Subscribers)
            sub.Report(update);
    }

    public async Task<TelegramStorageStats> GetStorageStatisticsAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;

        var resp = await SendTdlibAsync("getStorageStatistics", new { chat_limit = 25 }, ct).ConfigureAwait(false);
        return await ParseStorageStatsAsync(resp, ct).ConfigureAwait(false);
    }

    /// <summary>Quick and approximate: TDLib does not look at the disk for it.</summary>
    public async Task<long> GetDownloadedSizeAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        using var doc = JsonDocument.Parse(await SendTdlibAsync("getStorageStatisticsFast", null, linked.Token).ConfigureAwait(false));
        return CacheCleaning.ReadFilesSize(doc.RootElement) ?? throw new InvalidOperationException(Tr("Не удалось посчитать скачанные файлы."));
    }

    public async Task<TelegramStorageStats> OptimizeStorageAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;

        var resp = await SendTdlibAsync("optimizeStorage", CacheCleaning.BuildOptimizeStorage(), ct).ConfigureAwait(false);
        return await ParseStorageStatsAsync(resp, ct).ConfigureAwait(false);
    }

    private async Task<TelegramStorageStats> ParseStorageStatsAsync(string json, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("@type", out var typeEl) && typeEl.GetString() == "error")
            throw new InvalidOperationException(Tr("Не удалось посчитать скачанные файлы."));

        var totalSize = root.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var s) ? s : 0;
        var totalCount = root.TryGetProperty("count", out var countEl) && countEl.TryGetInt32(out var c) ? c : 0;

        var byChat = new List<TelegramChatCacheStat>();
        if (root.TryGetProperty("by_chat", out var byChatEl) && byChatEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in byChatEl.EnumerateArray())
            {
                var chatId = entry.TryGetProperty("chat_id", out var cidEl) && cidEl.TryGetInt64(out var cid) ? cid : 0;
                var chatSize = entry.TryGetProperty("size", out var csEl) && csEl.TryGetInt64(out var cs) ? cs : 0;
                var chatCount = entry.TryGetProperty("count", out var ccEl) && ccEl.TryGetInt32(out var cc) ? cc : 0;
                var title = chatId == 0
                    ? Tr("Служебные данные")
                    : await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);
                byChat.Add(new TelegramChatCacheStat(chatId, title, chatSize, chatCount));
            }
        }

        return new TelegramStorageStats(totalSize, totalCount, byChat.OrderByDescending(x => x.SizeBytes).ToList());
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        _client.UpdateReceived -= OnUpdateReceived;
        await _client.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _refreshLock.Dispose();
    }

    private readonly record struct SupergroupMeta(bool IsChannel, bool IsForum, bool CanPost);

    private sealed class DownloadOperation
    {
        public int Started;
        public int Waiters;
        public volatile bool Removed;
        public volatile bool SawActive;
        public TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentBag<IProgress<TelegramDownloadProgress>> Subscribers { get; } = [];
    }
}

internal enum MediaFilterKind
{
    All,
    Documents,
    PhotosAndVideos,
    Audio
}

internal sealed record TelegramMediaItem(
    long ChatId,
    string ChatTitle,
    long MessageId,
    int ForumTopicId,
    int FileId,
    string Name,
    string Kind,
    string Extension,
    string MimeType,
    long Size,
    DateTimeOffset Date,
    string Caption,
    int Width,
    int Height,
    int DurationSeconds,
    string PerformerOrTitle,
    int ThumbnailFileId,
    string? MiniThumbnailBase64,
    bool IsDownloaded,
    string? LocalPath,
    string Problem = "",
    int LargeCoverFileId = 0) : IFileListEntry, ISortableFile
{
    /// <summary>False for a stub a bot has left instead of a track; <see cref="Problem"/> says why.</summary>
    public bool IsPlayable => Problem.Length == 0;

    public bool IsStillLoading => Problem == BotIsLoading;

    public static string BotIsLoading => Tr("Бот ещё загружает этот трек.");

    public (long, long, int) Key => (ChatId, MessageId, FileId);
}

internal sealed record TelegramMediaPage(
    IReadOnlyList<TelegramMediaItem> Items,
    long NextFromMessageId,
    string NextSearchOffset,
    bool HasMore);

internal sealed record TelegramDownloadProgress(long DownloadedBytes, long TotalBytes);

internal sealed record TelegramFileState(
    int FileId,
    string LocalPath,
    long TotalSize,
    long DownloadOffset,
    long DownloadedPrefixSize,
    long DownloadedSize,
    bool IsDownloadingActive,
    bool IsDownloadingCompleted,
    bool CanBeDownloaded);

internal sealed record TelegramChatCacheStat(long ChatId, string ChatTitle, long SizeBytes, int FileCount);

internal sealed record TelegramStorageStats(long TotalSizeBytes, int TotalFileCount, IReadOnlyList<TelegramChatCacheStat> TopChats);
