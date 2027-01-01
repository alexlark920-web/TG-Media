using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// "Download" of a whole playlist, album or chat, as in a music service: it is kept on this PC, follows the chat
// and opens without a connection.
public sealed partial class MainWindow
{
    private static readonly TimeSpan OfflineCheckEvery = TimeSpan.FromMinutes(15);
    private const long AskAbove = 5L << 30;

    private readonly DispatcherTimer _offlineClock = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly ConcurrentDictionary<long, bool> _changedChats = new(); // True: a message is gone, look through the whole chat.
    private readonly Dictionary<OfflineSet, DateTimeOffset> _offlineCheckedAt = [];
    private readonly Dictionary<OfflineSet, Transfer> _offlineTransfers = [];
    private readonly HashSet<(long, long)> _offlineFailed = []; // Not tried again by itself until the next start.
    private readonly Dictionary<(long, long), int> _fileIdOf = [];
    private readonly HashSet<long> _offlineTopicChats = [];
    private OfflineLibrary _offline = null!;
    private OfflineSet? _checkingSet;
    private int _nextLocalId = -1;
    private readonly CancellationTokenSource _workspaceLifetime = new();
    private Action? _onOfflineChanged;

    private void StartOffline()
    {
        _offline = new OfflineLibrary(_vm.OfflineDirectory);
        _offline.Load();
        _offlineClock.Tick += (_, _) => _ = CheckOfflineAsync();
        _offlineClock.Start();
    }

    private void ForgetOffline()
    {
        _offlineCheckedAt.Clear();
        _changedChats.Clear();
        _offlineFailed.Clear();
        _fileIdOf.Clear();
        _offlineTopicChats.Clear();
    }

    private void OnChatChanged(long chatId, bool isLoss) => _changedChats.AddOrUpdate(chatId, isLoss, (_, before) => before || isLoss);

    private void OnConnectionRestored() => DispatcherQueue.TryEnqueue(() =>
    {
        _offlineCheckedAt.Clear();
        foreach (var chatId in _offlineTopicChats)
            _forumTopicsCache.Remove(chatId); // Only the kept topics were known.
        _offlineTopicChats.Clear();
    });

    // ---- What a file looks like when it is kept here

    private static bool Suits(OfflineFile file, MediaFilterKind filter) => filter switch
    {
        MediaFilterKind.Audio => file.Kind == "Аудио",
        MediaFilterKind.PhotosAndVideos => file.Kind is "Изображение" or "Видео",
        MediaFilterKind.Documents => file.Kind is not ("Аудио" or "Изображение" or "Видео" or "Голосовое" or "Видеокружок" or "Анимация"),
        _ => true
    };

    /// <summary>File ids of TDLib live for one session only, so files shown without it get negative ones.</summary>
    private int LocalId((long, long) message, string path)
    {
        if (!_fileIdOf.TryGetValue(message, out var id))
            _fileIdOf[message] = id = _nextLocalId--;
        _telegramService!.LocalCopies[id] = path;
        return id;
    }

    private TelegramMediaItem FromOffline(OfflineSet set, OfflineFile file)
    {
        var path = set.PathOf(file);
        var id = LocalId((set.ChatId, file.MessageId), path);
        var preview = set.CoverOf(file) is { } cover && File.Exists(cover) ? LocalId((set.ChatId, -file.MessageId), cover)
            : file.Kind == "Изображение" ? id : 0;
        return new TelegramMediaItem(set.ChatId, set.Title, file.MessageId, file.TopicId, id, file.Name, file.Kind, file.Extension, file.MimeType,
            file.Size, file.Date, file.Caption, file.Width, file.Height, file.DurationSeconds, file.PerformerOrTitle, preview, file.MiniThumbnail, true, path);
    }

    /// <summary>A file from Telegram that is also kept here opens from here.</summary>
    private TelegramMediaItem WithLocalCopy(TelegramMediaItem item)
    {
        if (_offline.FindFile(item.ChatId, item.MessageId) is not { } kept)
            return item;
        var path = kept.Set.PathOf(kept.File);
        _fileIdOf[(item.ChatId, item.MessageId)] = item.FileId;
        _telegramService!.LocalCopies[item.FileId] = path;
        return item with { IsDownloaded = true, LocalPath = path };
    }

    private bool IsKept(TelegramMediaItem item) => _offline.FindFile(item.ChatId, item.MessageId) is not null;

    private List<TelegramMediaItem> OfflineItems(long chatId, int topicId, MediaFilterKind filter, string query) => _offline.FilesOf(chatId, topicId)
        .Where(x => Suits(x.File, filter))
        .Where(x => new[] { x.File.Name, x.File.Caption, x.File.PerformerOrTitle }.Any(t => t.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
        .Select(x => FromOffline(x.Set, x.File))
        .ToList();

    // ---- The button on the page of a chat

    /// <param name="room">0: only the icon, 1: one word, 2: what exactly is downloaded.</param>
    /// <param name="relabel">For a change of the room.</param>
    private Button BuildOfflineButton(FilePage page, Func<MediaFilterKind> filter, Func<int> room, out Action relabel)
    {
        var chat = page.Chat!;
        var topicId = page.Topic?.ForumTopicId ?? 0;
        var icon = Icon("\uE896", 14);
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var button = Quiet(new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { icon, label } },
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10, 0, 10, 0),
            BorderThickness = new Thickness(0)
        });
        OfflineSet? Current() => _offline.Find(chat.Id, topicId, (int)filter());

        var lastRefresh = 0L;
        void Relabel()
        {
            var set = Current();
            var transfer = set is null ? null : _offlineTransfers.GetValueOrDefault(set);
            icon.Glyph = transfer is null && set is { IsPaused: true } ? "\uE769" : "\uE896";
            icon.Foreground = ThemeBrush(set is null ? "MutedBrush" : "AccentBrush");
            var isShort = room() < 2;
            var state = set is null ? ""
                : transfer is not null ? (transfer.Fraction is { } part ? Tr($"Скачиваем {part:P0}") : Tr("Скачиваем"))
                : set.IsPaused ? Tr("Приостановлено")
                : set.IsComplete ? Tr("Скачано") : Tr($"Скачано: {set.Files.Count}");
            label.Visibility = room() == 0 ? Visibility.Collapsed : Visibility.Visible;
            label.Text = set is null
                ? isShort ? Tr("Скачать") : filter() switch
                {
                    MediaFilterKind.Audio => Tr("Скачать всю музыку"),
                    MediaFilterKind.PhotosAndVideos => Tr("Скачать все фото и видео"),
                    _ => topicId == 0 ? Tr("Скачать весь чат") : Tr("Скачать весь топик")
                }
                : !isShort ? state
                : transfer is not null ? (transfer.Fraction is { } done ? $"{done:P0}" : state)
                : set.IsPaused ? Tr("На паузе") : Tr("Скачано");
            var what = filter() switch { MediaFilterKind.Audio => Tr("всю музыку"), MediaFilterKind.PhotosAndVideos => Tr("все фото и видео"), _ => Tr("все файлы") };
            ToolTipService.SetToolTip(button, set is null
                ? Tr($"Скачать {what} и слушать или смотреть без интернета. Новое докачается само.")
                : Tr($"{transfer?.Text ?? state}\nФайлов на компьютере: {set.Files.Count}, {FormatSize(set.Size)}"));
            AutomationProperties.SetName(button, set is null ? Tr("Скачать для доступа без интернета") : Tr($"Доступ без интернета: {state}"));
        }

        void Update()
        {
            Relabel();
            // The marks on the files, but not on every percent.
            if (Environment.TickCount64 - lastRefresh > 1500 || Current() is not { } set || !_offlineTransfers.ContainsKey(set))
            {
                lastRefresh = Environment.TickCount64;
                _fileList?.RefreshItems();
            }
        }

        button.Click += (_, _) =>
        {
            if (Current() is not { } set)
            {
                var title = page.Topic?.Name ?? chat.Title;
                try
                {
                    set = _offline.Add(chat.Id, topicId, (int)filter(), chat.Title, page.Topic?.Name, SanitizeFileName(title));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    page.Info.Text = Tr("Не удалось создать папку для скачанного.");
                    return;
                }
                RenderSourceTree();
                StartOfflineDownload(set);
                return;
            }
            BuildOfflineMenu(set).ShowAt(button);
        };
        _onOfflineChanged = Update;
        relabel = Relabel;
        Update();
        return button;
    }

    private MenuFlyout BuildOfflineMenu(OfflineSet set)
    {
        var menu = new MenuFlyout();
        void Add(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        menu.Items.Add(new MenuFlyoutItem { Text = Tr($"На компьютере: {set.Files.Count}, {FormatSize(set.Size)}"), IsEnabled = false });
        menu.Items.Add(new MenuFlyoutSeparator());
        if (_offlineTransfers.TryGetValue(set, out var transfer))
            Add(Tr("Приостановить"), transfer.Cancel);
        else
            Add(set.IsPaused ? Tr("Продолжить скачивание") : Tr("Проверить новые"), () => StartOfflineDownload(set));
        Add(Tr("Открыть папку"), () =>
        {
            if (Directory.Exists(set.FilesPath))
                Process.Start(new ProcessStartInfo(set.FilesPath) { UseShellExecute = true });
        });
        Add(Tr("Удалить с компьютера…"), () => _ = RemoveOfflineAsync(set));
        return menu;
    }

    private async Task RemoveOfflineAsync(OfflineSet set)
    {
        var text = Tr($"Файлов: {set.Files.Count}, {FormatSize(set.Size)}. Они исчезнут с этого компьютера и перестанут докачиваться. В Telegram всё останется.");
        if (!await AskAsync(Tr("Удалить скачанное?"), new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 }, Tr("Удалить"), dangerous: true))
            return;
        if (_offlineTransfers.TryGetValue(set, out var transfer))
        {
            transfer.Cancel();
            await transfer.Completion;
        }
        set.IsPaused = true; // Should a file be in use, the rest must not be downloaded again.
        var isDeleted = _offline.Delete(set);
        if (!isDeleted)
            _status.Text = Tr("Часть файлов занята другой программой. Закройте её и удалите снова.");
        RenderSourceTree();
        _onOfflineChanged?.Invoke();
    }

    // ---- Following the chat

    private async Task CheckOfflineAsync()
    {
        if (_checkingSet is not null || _isClosing || _isSigningOut || !IsConnected || _telegramService is not { IsOffline: false } service)
            return;
        var now = DateTimeOffset.Now;
        var set = _offline.Sets.FirstOrDefault(s => !s.IsPaused && !_offlineTransfers.ContainsKey(s) &&
            (_changedChats.ContainsKey(s.ChatId) || now - _offlineCheckedAt.GetValueOrDefault(s) > OfflineCheckEvery));
        if (set is null)
        {
            _changedChats.Clear(); // Whoever is left is not kept here.
            return;
        }

        _checkingSet = set;
        try
        {
            var isLoss = _changedChats.GetValueOrDefault(set.ChatId);
            var isFull = isLoss || OfflineRules.NeedsFullScan(set, now);
            _offlineCheckedAt[set] = now;
            if (!_offline.Sets.Any(s => s != set && s.ChatId == set.ChatId && !s.IsPaused && _offlineCheckedAt.GetValueOrDefault(s) != now))
                _changedChats.TryRemove(set.ChatId, out _);
            // Quietly: nobody needs to see that there is nothing new.
            var scan = await ScanOfflineAsync(service, set, isFull, null, _workspaceLifetime.Token);
            await FinishScanAsync(service, set, scan, _workspaceLifetime.Token);
            if (scan.Fresh.Count > 0 && !set.IsDeleted && !set.IsPaused && !_offlineTransfers.ContainsKey(set))
                await StartOfflineDownload(set, scan).Completion;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // The next check tries again.
        }
        finally
        {
            _checkingSet = null;
        }
    }

    private async Task<OfflineScan<TelegramMediaItem>> ScanOfflineAsync(TelegramService service, OfflineSet set, bool full, Action<int>? report, CancellationToken ct) =>
        await OfflineRules.ScanAsync(
            async from =>
            {
                var page = await service.SearchChatMediaAsync(set.ChatId, set.TopicId, from, (MediaFilterKind)set.Filter, "", ct);
                return ((IReadOnlyList<TelegramMediaItem>)page.Items.Where(i => i.IsPlayable).ToList(), page.NextFromMessageId, page.HasMore);
            },
            i => i.MessageId,
            i => set.Find(i.MessageId) is not null || report is null && _offlineFailed.Contains((i.ChatId, i.MessageId)),
            full, report);

    /// <summary>Files whose messages were deleted leave the playlist here too. Telegram is asked about each one first.</summary>
    private async Task FinishScanAsync(TelegramService service, OfflineSet set, OfflineScan<TelegramMediaItem> scan, CancellationToken ct)
    {
        if (!scan.ReachedEnd)
            return;
        var isChanged = false;
        foreach (var id in set.Files.Select(f => f.MessageId).Where(id => !scan.Seen.Contains(id)).ToList())
        {
            if (_queue.Current is { } playing && (playing.ChatId, playing.MessageId) == (set.ChatId, id) || await service.MessageExistsAsync(set.ChatId, id, ct))
                continue;
            _offline.Drop(set, id);
            isChanged = true;
        }
        set.FullCheckAt = DateTimeOffset.Now;
        set.IsComplete = scan.Fresh.Count == 0;
        _offline.Save(set);
        if (isChanged)
            _onOfflineChanged?.Invoke();
    }

    private Transfer StartOfflineDownload(OfflineSet set, OfflineScan<TelegramMediaItem>? known = null)
    {
        if (_offlineTransfers.TryGetValue(set, out var running))
            return running;
        set.IsPaused = false;
        var isFirst = set.Files.Count == 0;
        var transfer = _transfers.Add(TransferKind.Download, Tr($"Скачивание «{set.TopicName ?? set.Title}»"), async (transfer, ct) =>
        {
            try
            {
                return await DownloadOfflineAsync(set, known, isFirst, transfer, ct);
            }
            catch (OperationCanceledException)
            {
                // Closing the app is not a wish to stop: it goes on after the next start.
                set.IsPaused = !_transfers.IsCancellingAll;
                return new TransferResult(Tr("Скачивание приостановлено. Продолжить можно той же кнопкой в чате."));
            }
            finally
            {
                _offline.Save(set);
                _offlineTransfers.Remove(set);
                _offlineCheckedAt[set] = DateTimeOffset.Now;
                _onOfflineChanged?.Invoke();
            }
        }, keep: known is null);
        if (transfer.IsActive)
            _offlineTransfers[set] = transfer;
        _onOfflineChanged?.Invoke();
        return transfer;
    }

    private async Task<TransferResult> DownloadOfflineAsync(
        OfflineSet set, OfflineScan<TelegramMediaItem>? scan, bool isFirst, Transfer transfer, CancellationToken ct)
    {
        await Task.Yield(); // So that the transfer is registered before it can end.
        if (_telegramService is not { IsReady: true } service || service.IsOffline)
            return new TransferResult(Tr("Нет связи с Telegram. Скачаем, когда она появится."), HasProblem: true);
        if (scan is null)
        {
            var search = ScanOfflineAsync(service, set, full: true, count => transfer.Report(Tr($"Ищем файлы: {count}…")), ct);
            if (!await service.AnswersAsync(search, ct))
                return new TransferResult(Tr("Связь с Telegram пропала. Скачаем, когда она появится."), HasProblem: true);
            scan = await search;
            await FinishScanAsync(service, set, scan, ct);
        }

        var files = scan.Fresh;
        if (files.Count == 0)
            return new TransferResult(set.Files.Count == 0 ? Tr("Скачивать пока нечего. Новое докачается само.") : Tr($"Всё скачано, файлов: {set.Files.Count}."));
        var needed = files.Where(i => !i.IsDownloaded).Sum(i => Math.Max(0, i.Size));
        var free = new DriveInfo(Path.GetPathRoot(_vm.DataDirectory)!).AvailableFreeSpace;
        if (!OfflineRules.Fits(needed, free))
        {
            set.IsPaused = true;
            return new TransferResult(Tr($"Мало места на диске: нужно {FormatSize(needed)}, свободно {FormatSize(free)}."), HasProblem: true);
        }
        if (isFirst && needed > AskAbove &&
            !await AskAsync(Tr("Скачать всё?"), new TextBlock { Text = Tr($"Файлов: {files.Count}, {FormatSize(needed)}. Свободно на диске: {FormatSize(free)}."), TextWrapping = TextWrapping.Wrap }, Tr("Скачать")))
        {
            _offline.Delete(set);
            RenderSourceTree();
            return new TransferResult(Tr("Скачивание отменено."));
        }

        var saved = new List<TelegramMediaItem>();
        var lastSave = Environment.TickCount64;
        await DownloadAllAsync(service, files, async (i, path) =>
        {
            var item = files[i];
            string? cover = null;
            if (item.ThumbnailFileId > 0 && item.Kind != "Изображение")
            {
                try { cover = await service.DownloadFileAsync(item.ThumbnailFileId, null, ct, priority: 10); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { } // The file matters more.
            }
            await _offline.PutAsync(set, new OfflineFile(item.MessageId, item.ForumTopicId, "", item.Name, item.Kind, item.Extension, item.MimeType, item.Size,
                item.Date, item.Caption, item.Width, item.Height, item.DurationSeconds, item.PerformerOrTitle, item.MiniThumbnailBase64), path, SanitizeFileName(item.Name), cover);
            saved.Add(item);
            if (Environment.TickCount64 - lastSave > 3000)
            {
                lastSave = Environment.TickCount64;
                _offline.Save(set);
            }
        }, (text, part) =>
        {
            transfer.Report(text, part);
            _onOfflineChanged?.Invoke();
        }, ct);
        ct.ThrowIfCancellationRequested();

        foreach (var item in files.Except(saved))
            _offlineFailed.Add((item.ChatId, item.MessageId));
        set.IsComplete = set.IsComplete || scan.ReachedEnd && saved.Count == files.Count;
        // A track that a bot has just put into the chat appears in the open playlist.
        if (_filePage is { Chat: { } chat } page && chat.Id == set.ChatId && (page.Topic?.ForumTopicId ?? 0) == set.TopicId && page.IsPlaylist())
            page.AddItems(saved);
        return WithFailures(Tr($"Доступно без интернета, файлов: {set.Files.Count}."), files.Count - saved.Count);
    }

    /// <summary>Topics that can be opened without a connection: those with files here.</summary>
    private List<TelegramForumTopic> OfflineTopics(long chatId) => _offline.Sets
        .Where(s => s.ChatId == chatId && s.TopicId != 0)
        .DistinctBy(s => s.TopicId)
        .Select(s => new TelegramForumTopic(chatId, s.TopicId, s.TopicName ?? Tr("Топик"), 0))
        .ToList();
}
