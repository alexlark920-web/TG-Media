using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace TExplorer;

// What can be done with the selected files: copy, save, drag out, delete, and sending local files to the open chat.
public sealed partial class MainWindow
{
    private const string OwnDataMark = "TExplorer.Files";

    private readonly TextBlock _workText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 };
    private readonly Button _workButton = new() { FontSize = 12, Padding = new Thickness(10, 4, 10, 5) };
    private readonly StackPanel _workBar = new() { Orientation = Orientation.Horizontal, Spacing = 10, Visibility = Visibility.Collapsed };
    private CancellationTokenSource? _work;
    private FilePage? _filePage;
    private bool _isAsking;

    /// <summary>The page with files that is open now. Work started on it may outlive it.</summary>
    private sealed record FilePage(
        TelegramChat? Chat,
        TelegramForumTopic? Topic,
        TextBlock Info,
        Func<List<TelegramMediaItem>> Selected,
        Action<IReadOnlySet<(long, long)>> RemoveMessages,
        Action Refresh)
    {
        public string Target => Topic is null ? $"«{Chat?.Title}»" : $"«{Chat?.Title}», топик «{Topic.Name}»";
    }

    // ---- One long action at a time. It goes on when another chat is opened; its text stays until it is closed.

    private FrameworkElement BuildWorkBar()
    {
        AutomationProperties.SetAutomationId(_workText, "WorkText");
        AutomationProperties.SetLiveSetting(_workText, AutomationLiveSetting.Polite);
        _workBar.Children.Add(_workText);
        _workBar.Children.Add(_workButton);
        _workButton.Click += (_, _) =>
        {
            if (_work is not null)
                _work.Cancel();
            else
            {
                _fileList?.Focus(FocusState.Programmatic); // The button is about to disappear with the focus.
                SetWorkBarVisible(false);
            }
        };
        return _workBar;
    }

    private void SetWorkBarVisible(bool visible)
    {
        _workBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _status.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowWork(string text)
    {
        _workText.Text = text;
        ToolTipService.SetToolTip(_workText, text);
    }

    private bool IsBusy()
    {
        if (_work is null)
            return false;
        if (_filePage is not null)
            _filePage.Info.Text = "Сначала дождитесь окончания текущего действия или отмените его вверху.";
        return true;
    }

    /// <param name="work">Gets a way to report progress; returns the closing text.</param>
    private async Task RunWorkAsync(Func<Action<string>, CancellationToken, Task<string>> work)
    {
        if (IsBusy())
            return;

        using var source = new CancellationTokenSource();
        _work = source;
        ShowWork("Начинаем…");
        _workButton.Content = "Отменить";
        SetWorkBarVisible(true);
        string result;
        try
        {
            result = await work(text =>
            {
                if (_work == source) // A late progress report must not replace the result.
                    ShowWork(text);
            }, source.Token);
        }
        catch (OperationCanceledException)
        {
            result = "Отменено.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException or COMException)
        {
            result = $"Не получилось: {ex.Message}";
        }
        finally
        {
            _work = null;
        }
        ShowWork(result);
        _workButton.Content = "Закрыть";
    }

    private async Task<bool> AskAsync(string title, UIElement content, string action, bool dangerous = false)
    {
        if (_isAsking)
            return false;
        _isAsking = true;
        try
        {
            return await new ContentDialog
            {
                Title = title,
                Content = content,
                PrimaryButtonText = action,
                CloseButtonText = "Отмена",
                DefaultButton = dangerous ? ContentDialogButton.Close : ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme
            }.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _isAsking = false;
        }
    }

    // ---- Keys and menu

    private bool OnFileShortcut(VirtualKey key, bool ctrl)
    {
        if (_filePage is not { } page || _isAsking)
            return false;
        switch (key)
        {
            case VirtualKey.C when ctrl && page.Selected() is { Count: > 0 } items:
                _ = CopyFilesAsync(items);
                return true;
            case VirtualKey.Delete when page.Selected() is { Count: > 0 } items:
                _ = DeleteFilesAsync(page, items);
                return true;
            case VirtualKey.V when ctrl && page.Chat is not null:
                _ = PasteFilesAsync(page);
                return true;
            default:
                return false;
        }
    }

    private MenuFlyout BuildFileMenu(FilePage page, IReadOnlyList<TelegramMediaItem> shown, int index)
    {
        var menu = new MenuFlyout();
        void Add(string text, Action action, string? keys = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (keys is not null)
                item.KeyboardAcceleratorTextOverride = keys;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        var items = page.Selected();
        var single = items.Count == 1 ? items[0] : null;
        if (single is not null)
        {
            Add("Открыть", () => OpenItem(shown, index, page.Info), "Enter");
            Add("Быстрый просмотр", () => _ = ShowQuickLookAsync(shown, index), "Пробел");
            Add("Открыть в программе Windows", () => _ = DownloadAndOpenAsync(single, page.Info));
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        Add(single is null ? $"Копировать файлы ({items.Count})" : "Копировать", () => _ = CopyFilesAsync(items), "Ctrl+C");
        if (single is null)
        {
            Add("Сохранить в папку…", () => _ = ExportFilesAsync(items));
        }
        else
        {
            Add("Сохранить как…", () => _ = SaveFileAsAsync(single, page.Info));
            Add("Показать в Проводнике", () => _ = RevealInExplorerAsync(single, page.Info));
        }
        Add(single is null ? "Копировать имена" : "Копировать имя", () =>
        {
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, items.Select(i => i.Name)));
            Clipboard.SetContent(data);
            page.Info.Text = $"Скопировано имён: {items.Count}.";
        });
        if (single is not null && page.Chat is null && FindChat(single.ChatId) is { } source)
            Add($"Перейти в чат «{source.Title}»", () => Navigate(new NavLocation(NavKind.Chat, ChatId: source.Id)));

        menu.Items.Add(new MenuFlyoutSeparator());
        Add(single is null ? $"Удалить файлы ({items.Count})…" : "Удалить…", () => _ = DeleteFilesAsync(page, items), "Del");
        return menu;
    }

    // ---- Out of Telegram

    /// <summary>Downloads the files, three at a time, and passes each one on. One bad file does not stop the others.</summary>
    /// <returns>How many files failed.</returns>
    private static async Task<int> DownloadAllAsync(
        TelegramService service,
        IReadOnlyList<TelegramMediaItem> items,
        Func<int, string, Task> onReady,
        Action<string> report,
        CancellationToken ct)
    {
        var received = new long[items.Count];
        var total = items.Sum(i => Math.Max(0, i.Size));
        var done = 0;
        var failed = 0;
        void Report() => report($"Скачиваем: {done} из {items.Count} · {FormatSize(Math.Min(received.Sum(), total))} из {FormatSize(total)}");

        using var slots = new SemaphoreSlim(3);
        async Task LoadAsync(int i)
        {
            await slots.WaitAsync(ct);
            try
            {
                var progress = new Progress<TelegramDownloadProgress>(p =>
                {
                    received[i] = p.DownloadedBytes;
                    Report();
                });
                var path = await service.DownloadFileAsync(items[i].FileId, progress, ct, priority: 20);
                await onReady(i, path);
                received[i] = Math.Max(0, items[i].Size);
                done++;
                Report();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                failed++;
            }
            finally
            {
                slots.Release();
            }
        }

        Report();
        await Task.WhenAll(Enumerable.Range(0, items.Count).Select(LoadAsync));
        return failed;
    }

    /// <summary>
    /// Downloads files to hand them to another program under the names shown in the list. TDLib may have stored
    /// them under other names, then the file gets a second name in the outbox folder, without a second copy.
    /// </summary>
    private async Task<(List<string> Files, int Failed)> PrepareFilesAsync(
        TelegramService service, IReadOnlyList<TelegramMediaItem> items, Action<string> report, CancellationToken ct)
    {
        var names = FileNames.MakeUnique(items.Select(i => SanitizeFileName(i.Name)));
        var paths = new string?[items.Count];
        var folder = Path.Combine(_vm.DataDirectory, "outbox", Guid.NewGuid().ToString("N"));
        var failed = await DownloadAllAsync(service, items, async (i, path) =>
        {
            if (!string.Equals(Path.GetFileName(path), names[i], StringComparison.OrdinalIgnoreCase))
            {
                var named = Path.Combine(folder, names[i]);
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    if (!CreateHardLink(named, path, 0))
                        File.Copy(path, named);
                }, ct);
                path = named;
            }
            paths[i] = path;
        }, report, ct);

        return (paths.OfType<string>().ToList(), failed);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newName, string existingFile, nint securityAttributes);

    /// <summary>Names handed out a day ago are no longer on the clipboard or in a drag.</summary>
    private void CleanOutbox()
    {
        try
        {
            var outbox = new DirectoryInfo(Path.Combine(_vm.DataDirectory, "outbox"));
            if (!outbox.Exists)
                return;
            foreach (var folder in outbox.EnumerateDirectories().Where(d => d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)))
                folder.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use by another program; the next start tries again.
        }
    }

    private static string WithFailures(string text, int failed) => failed == 0 ? text : $"{text} Не удалось: {failed}.";

    private Task CopyFilesAsync(IReadOnlyList<TelegramMediaItem> items) => _telegramService is not { } service
        ? Task.CompletedTask
        : RunWorkAsync(async (report, ct) =>
        {
            var (files, failed) = await PrepareFilesAsync(service, items, report, ct);
            ct.ThrowIfCancellationRequested();
            if (files.Count == 0)
                return "Файлы скачать не удалось, буфер обмена не изменён.";
            await FileClipboard.SetFilesAsync(files, WinRT.Interop.WindowNative.GetWindowHandle(this));
            return WithFailures($"Скопировано файлов: {files.Count}. Вставьте их в папку: Ctrl+V.", failed);
        });

    private async Task ExportFilesAsync(IReadOnlyList<TelegramMediaItem> items)
    {
        if (items.Count == 0 || _telegramService is not { } service || IsBusy())
            return;

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFolderAsync() is not { } folder)
            return;

        await RunWorkAsync(async (report, ct) =>
        {
            var saved = 0;
            try
            {
                var failed = await DownloadAllAsync(service, items, async (i, path) =>
                {
                    await CopyFileCollisionSafeAsync(path, folder.Path, SanitizeFileName(items[i].Name), ct);
                    Interlocked.Increment(ref saved);
                }, report, ct);
                return WithFailures($"Сохранено файлов: {saved} в «{folder.Path}».", failed);
            }
            catch (OperationCanceledException)
            {
                return $"Сохранение отменено. Уже сохранено: {saved} из {items.Count}.";
            }
        });
    }

    private async Task HandleOutboundDragStartingAsync(DragStartingEventArgs args, IReadOnlyList<TelegramMediaItem> items, TextBlock info)
    {
        if (_telegramService is not { } service)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            args.Data.Properties[OwnDataMark] = true;
            var (files, failed) = await PrepareFilesAsync(service, items, text => info.Text = text, timeout.Token);
            if (failed > 0)
            {
                args.Cancel = true;
                info.Text = $"Перетаскивание отменено: не удалось скачать файлов: {failed}.";
                return;
            }
            var dragged = new List<IStorageItem>();
            foreach (var path in files)
                dragged.Add(await StorageFile.GetFileFromPathAsync(path));
            args.Data.SetStorageItems(dragged, readOnly: true);
            info.Text = $"Перетаскиваем файлов: {files.Count}.";
        }
        catch (OperationCanceledException)
        {
            args.Cancel = true;
            info.Text = "Файлы скачиваются слишком долго для перетаскивания. Скопируйте их: Ctrl+C.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            args.Cancel = true;
            info.Text = "Не удалось подготовить файлы для перетаскивания.";
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ---- Delete

    private async Task DeleteFilesAsync(FilePage page, IReadOnlyList<TelegramMediaItem> items)
    {
        if (_telegramService is not { } service || IsBusy())
            return;

        DeletePlan<TelegramMediaItem> plan;
        try
        {
            page.Info.Text = "Проверяем, что можно удалить…";
            var rights = new List<(TelegramMediaItem, DeleteRights)>();
            foreach (var group in items.DistinctBy(i => (i.ChatId, i.MessageId)).Chunk(50))
            {
                rights.AddRange(await Task.WhenAll(group.Select(async i =>
                    (i, await service.GetDeleteRightsAsync(i.ChatId, i.MessageId, CancellationToken.None)))));
            }
            plan = new DeletePlan<TelegramMediaItem>(rights);
            page.Info.Text = string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException or IOException)
        {
            page.Info.Text = "Не удалось проверить права на удаление.";
            return;
        }

        if (plan.DeletableCount == 0)
        {
            page.Info.Text = "Нет права удалять эти файлы.";
            return;
        }

        var text = new StackPanel { Spacing = 12, MaxWidth = 460 };
        void AddText(string line) => text.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        AddText("Из чата исчезнет всё сообщение: файл и подпись к нему. Вернуть его будет нельзя.");
        if (plan.AlwaysForEveryoneCount > 0)
            AddText($"Исчезнет у всех участников, иначе здесь удалить нельзя: {plan.AlwaysForEveryoneCount}.");
        if (plan.LockedCount > 0)
            AddText($"Останется, нет права на удаление: {plan.LockedCount}.");
        var everyone = new CheckBox { Content = "Удалить и у собеседников", Visibility = plan.CanChoose ? Visibility.Visible : Visibility.Collapsed };
        text.Children.Add(everyone);

        var title = plan.DeletableCount == 1
            ? $"Удалить «{plan.Resolve(false).First().Item.Name}»?"
            : $"Удалить файлы ({plan.DeletableCount})?";
        if (!await AskAsync(title, text, "Удалить", dangerous: true))
            return;

        var forEveryone = everyone.IsChecked == true;
        await RunWorkAsync(async (report, ct) =>
        {
            var removed = new HashSet<(long, long)>();
            var failed = 0;
            foreach (var group in plan.Resolve(forEveryone).GroupBy(i => (i.Item.ChatId, i.ForEveryone)))
            {
                foreach (var part in group.Select(i => i.Item.MessageId).Chunk(100))
                {
                    if (ct.IsCancellationRequested)
                        break;
                    try
                    {
                        await service.DeleteMessagesAsync(group.Key.ChatId, part, group.Key.ForEveryone, CancellationToken.None);
                        removed.UnionWith(part.Select(id => (group.Key.ChatId, id)));
                        report($"Удаляем: {removed.Count} из {plan.DeletableCount}");
                    }
                    catch (InvalidOperationException)
                    {
                        failed += part.Length;
                    }
                }
            }
            page.RemoveMessages(removed);
            var result = WithFailures($"Удалено файлов: {removed.Count}.", failed);
            return ct.IsCancellationRequested ? $"Удаление остановлено. {result}" : result;
        });
    }

    // ---- Into Telegram. Every way in ends with the same question; nothing is sent without it.

    private void AttachFileDrop(FrameworkElement target, FilePage page)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            var accepts = _work is null && !_isAsking && _quickLookOverlay is null &&
                          e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Properties.ContainsKey(OwnDataMark);
            e.AcceptedOperation = accepts ? DataPackageOperation.Copy : DataPackageOperation.None;
            if (accepts)
                e.DragUIOverride.Caption = $"Отправить в {page.Target}";
            e.Handled = true;
        };
        target.Drop += async (_, e) =>
        {
            e.Handled = true;
            var deferral = e.GetDeferral();
            IReadOnlyList<IStorageItem> dropped;
            try
            {
                dropped = await e.DataView.GetStorageItemsAsync();
            }
            catch (COMException)
            {
                page.Info.Text = "Windows не передала файлы.";
                return;
            }
            finally
            {
                deferral.Complete(); // The program the files come from must not wait for the answer.
            }
            await SendFilesAsync(page, dropped);
        };
    }

    private async Task PasteFilesAsync(FilePage page)
    {
        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.StorageItems))
                await SendFilesAsync(page, await data.GetStorageItemsAsync());
            else
                page.Info.Text = "В буфере обмена нет файлов.";
        }
        catch (COMException)
        {
            page.Info.Text = "Буфер обмена занят другой программой, повторите.";
        }
    }

    private async Task PickAndSendFilesAsync(FilePage page)
    {
        if (IsBusy())
            return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0)
            await SendFilesAsync(page, files);
    }

    private async Task SendFilesAsync(FilePage page, IReadOnlyList<IStorageItem> chosen)
    {
        if (page.Chat is not { } chat || _telegramService is not { } service || IsBusy())
            return;

        var files = chosen.OfType<StorageFile>().Select(f => f.Path).Where(File.Exists).Select(p => new FileInfo(p)).ToList();
        var skipped = chosen.Count - files.Count;
        if (files.Count == 0)
        {
            page.Info.Text = "Папки отправить нельзя, выберите файлы.";
            return;
        }

        var text = new StackPanel { Spacing = 12, MaxWidth = 460 };
        void AddText(string line, string? brush = null)
        {
            var block = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap };
            if (brush is not null)
                block.Foreground = ThemeBrush(brush);
            text.Children.Add(block);
        }
        AddText($"Куда: {page.Target}" + (chat.IsForum && page.Topic is null ? ", общий топик" : ""));
        AddText(string.Join('\n', files.Take(6).Select(f => $"{f.Name} · {FormatSize(f.Length)}")) +
                (files.Count > 6 ? $"\nи ещё файлов: {files.Count - 6}" : ""));
        AddText("Уйдут без сжатия, каждый отдельным сообщением." + (chat.IsSavedMessages ? "" : " Их увидят участники чата."), "MutedBrush");
        if (skipped > 0)
            AddText($"Папки и недоступные файлы не отправятся: {skipped}.", "MutedBrush");
        if (!await AskAsync(files.Count == 1 ? "Отправить файл?" : $"Отправить файлы ({files.Count})?", text, "Отправить"))
            return;

        await RunWorkAsync(async (report, ct) =>
        {
            var sent = 0;
            var errors = new List<string>();
            try
            {
                for (var i = 0; i < files.Count; i++)
                {
                    var (file, number) = (files[i], i + 1);
                    void Report(long bytes) => report($"Отправляем {number} из {files.Count}: {file.Name} · {FormatSize(bytes)} из {FormatSize(file.Length)}");
                    Report(0);
                    try
                    {
                        await service.SendFileAsync(chat.Id, page.Topic?.ForumTopicId ?? 0, file.FullName, new Progress<long>(Report), ct);
                        sent++;
                    }
                    catch (InvalidOperationException ex)
                    {
                        errors.Add($"{file.Name}: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return $"Отправка отменена. Уже отправлено: {sent} из {files.Count}.";
            }
            finally
            {
                if (sent > 0 && _filePage == page)
                    page.Refresh();
            }
            return errors.Count == 0
                ? $"Отправлено файлов: {sent} в {page.Target}."
                : $"Отправлено: {sent} из {files.Count}. Не отправлено: {string.Join("; ", errors)}.";
        });
    }
}
