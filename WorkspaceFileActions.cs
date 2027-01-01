using Microsoft.UI.Xaml;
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

    private Transfer? _copy;
    private FilePage? _filePage;
    private bool _isAsking;

    /// <summary>The page with files that is open now. Work started on it may outlive it.</summary>
    private sealed record FilePage(
        TelegramChat? Chat,
        TelegramForumTopic? Topic,
        TextBlock Info,
        Func<List<TelegramMediaItem>> Selected,
        Action<IReadOnlySet<(long, long)>> RemoveMessages,
        Action Refresh,
        Action<int> Open,
        Func<bool> IsPlaylist,
        Action<IReadOnlyList<TelegramMediaItem>> AddItems)
    {
        public string Target => Topic is null ? Tr($"«{Chat?.Title}»") : Tr($"«{Chat?.Title}», топик «{Topic.Name}»");
    }

    private async Task<bool> AskAsync(string title, UIElement content, string action, bool dangerous = false, Action<ContentDialog>? configure = null)
    {
        if (_isAsking)
            return false;
        _isAsking = true;
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                PrimaryButtonText = action,
                CloseButtonText = Tr("Отмена"),
                DefaultButton = dangerous ? ContentDialogButton.Close : ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme
            };
            configure?.Invoke(dialog);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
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
                CopyFiles(items);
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
            AddTagRow(menu, page, single);
            Add(page.IsPlaylist() ? Tr("Слушать") : Tr("Открыть"), () => page.Open(index), "Enter");
            if (!page.IsPlaylist())
                Add(Tr("Быстрый просмотр"), () => _ = ShowQuickLookAsync(shown, index), Tr("Пробел"));
            Add(Tr("Открыть в программе Windows"), () => _ = DownloadAndOpenAsync(single, page.Info));
        }
        AddQueueItems(menu.Items, items);
        if (menu.Items.Count > 0)
            menu.Items.Add(new MenuFlyoutSeparator());

        Add(single is null ? Tr($"Копировать файлы ({items.Count})") : Tr("Копировать"), () => CopyFiles(items), "Ctrl+C");
        if (single is null)
        {
            Add(Tr("Сохранить в папку…"), () => _ = ExportFilesAsync(items));
        }
        else
        {
            Add(Tr("Сохранить как…"), () => _ = SaveFileAsAsync(single, page.Info));
            Add(Tr("Показать в Проводнике"), () => _ = RevealInExplorerAsync(single, page.Info));
        }
        Add(single is null ? Tr($"Отправить в чат ({items.Count})…") : Tr("Отправить в чат…"), () => _ = ForwardFilesAsync(page, items));
        Add(single is null ? Tr("Копировать имена") : Tr("Копировать имя"), () =>
        {
            var data = new DataPackage();
            data.SetText(string.Join(Environment.NewLine, items.Select(i => i.Name)));
            Clipboard.SetContent(data);
            page.Info.Text = Tr($"Скопировано имён: {items.Count}.");
        });
        if (single is not null && page.Chat is null && FindChat(single.ChatId) is { } source)
            Add(Tr($"Перейти в чат «{source.Title}»"), () => Navigate(new NavLocation(NavKind.Chat, ChatId: source.Id)));

        if (single is not null && HasLink(single))
            Add(Tr("Показать в Telegram"), () => _ = ShowInTelegramAsync(single, page.Info));

        menu.Items.Add(new MenuFlyoutSeparator());
        Add(single is null ? Tr($"Удалить файлы ({items.Count})…") : Tr("Удалить…"), () => _ = DeleteFilesAsync(page, items), "Del");
        return menu;
    }

    private bool HasLink(TelegramMediaItem item) => MessageLinks.IsSupergroupId(item.ChatId) || FindChat(item.ChatId) is { SupergroupId: not 0 };

    /// <summary>Opens the message of the file in the Telegram app, without one in the browser.</summary>
    private Task ShowInTelegramAsync(TelegramMediaItem item, TextBlock info) => ShowInTelegramAsync(item.ChatId, item.MessageId, info);

    private async Task ShowInTelegramAsync(long chatId, long messageId, TextBlock info)
    {
        if (_telegramService is not { IsReady: true } service)
            return;
        try
        {
            var link = await service.GetMessageLinkAsync(chatId, messageId, _workspaceLifetime.Token);
            if (MessageLinks.ForApp(link) is { } app && await Launcher.QueryUriSupportAsync(app, LaunchQuerySupportType.Uri) == LaunchQuerySupportStatus.Available)
                await Launcher.LaunchUriAsync(app);
            else
                await Launcher.LaunchUriAsync(new Uri(link));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException or UriFormatException)
        {
            info.Text = service.IsOffline ? Tr("Нет связи с Telegram.") : Tr("Не удалось открыть сообщение: Telegram не дал на него ссылку.");
        }
    }

    // ---- Out of Telegram

    /// <summary>
    /// Downloads the files, three at a time, and passes each one on. One bad file does not stop the others.
    /// The slots are shared, so a small group started later does not wait for all of a large one.
    /// </summary>
    /// <returns>How many files failed.</returns>
    private async Task<int> DownloadAllAsync(
        TelegramService service,
        IReadOnlyList<TelegramMediaItem> items,
        Func<int, string, Task> onReady,
        Action<string, double?> report,
        CancellationToken ct)
    {
        var received = new long[items.Count];
        var total = items.Sum(i => Math.Max(0, i.Size));
        var (next, done, failed) = (0, 0, 0);
        void Report()
        {
            var bytes = Math.Min(received.Sum(), total);
            report(Tr($"Скачиваем: {done} из {items.Count} · {FormatSize(bytes)} из {FormatSize(total)}"), total > 0 ? (double)bytes / total : null);
        }

        async Task WorkAsync()
        {
            while (next < items.Count)
            {
                var i = next++;
                await _downloadSlots.WaitAsync(ct);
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
                    _downloadSlots.Release();
                }
            }
        }

        Report();
        await Task.WhenAll(WorkAsync(), WorkAsync(), WorkAsync());
        return failed;
    }

    /// <summary>
    /// Downloads files to hand them to another program under the names shown in the list. TDLib may have stored
    /// them under other names, then the file gets a second name in the outbox folder, without a second copy.
    /// </summary>
    private async Task<(List<string> Files, int Failed)> PrepareFilesAsync(
        TelegramService service, IReadOnlyList<TelegramMediaItem> items, Action<string, double?> report, CancellationToken ct)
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
                    HardLink.CreateOrCopy(path, named);
                }, ct);
                path = named;
            }
            paths[i] = path;
        }, report, ct);

        return (paths.OfType<string>().ToList(), failed);
    }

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

    private static TransferResult WithFailures(string text, int failed, string? folder = null) =>
        new(failed == 0 ? text : Tr($"{text} Не удалось: {failed}."), failed > 0, folder);

    /// <summary>The name of a single file, or how many there are.</summary>
    private static string Describe(string action, IEnumerable<string> names, int count) =>
        count == 1 ? $"{action} {Tr($"«{names.First()}»")}" : Tr($"{action}, файлов: {count}");

    private void CopyFiles(IReadOnlyList<TelegramMediaItem> items)
    {
        if (_telegramService is not { } service)
            return;

        _copy?.Cancel(); // Only the last copy can end up on the clipboard.
        _copy = _transfers.Add(TransferKind.Download, Describe(Tr("Копирование"), items.Select(i => i.Name), items.Count), async (transfer, ct) =>
        {
            var (files, failed) = await PrepareFilesAsync(service, items, transfer.Report, ct);
            ct.ThrowIfCancellationRequested();
            if (files.Count == 0)
                return new TransferResult(Tr("Файлы скачать не удалось, буфер обмена не изменён."), HasProblem: true);
            await FileClipboard.SetFilesAsync(files, WinRT.Interop.WindowNative.GetWindowHandle(this));
            return WithFailures(Tr($"Скопировано файлов: {files.Count}. Вставьте их в папку: Ctrl+V."), failed);
        });
    }

    private async Task ExportFilesAsync(IReadOnlyList<TelegramMediaItem> items)
    {
        if (items.Count == 0 || _telegramService is not { } service)
            return;

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFolderAsync() is not { } folder)
            return;

        _transfers.Add(TransferKind.Download, Describe(Tr("Сохранение"), items.Select(i => i.Name), items.Count), async (transfer, ct) =>
        {
            var saved = 0;
            try
            {
                var failed = await DownloadAllAsync(service, items, async (i, path) =>
                {
                    await CopyFileCollisionSafeAsync(path, folder.Path, SanitizeFileName(items[i].Name), ct);
                    saved++;
                }, transfer.Report, ct);
                return WithFailures(Tr($"Сохранено файлов: {saved} в «{folder.Path}»."), failed, saved > 0 ? folder.Path : null);
            }
            catch (OperationCanceledException)
            {
                return new TransferResult(Tr($"Сохранение отменено. Уже сохранено: {saved} из {items.Count}."), Folder: saved > 0 ? folder.Path : null);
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
            var (files, failed) = await PrepareFilesAsync(service, items, (text, _) => info.Text = text, timeout.Token);
            if (failed > 0)
            {
                args.Cancel = true;
                info.Text = Tr($"Перетаскивание отменено: не удалось скачать файлов: {failed}.");
                return;
            }
            var dragged = new List<IStorageItem>();
            foreach (var path in files)
                dragged.Add(await StorageFile.GetFileFromPathAsync(path));
            args.Data.SetStorageItems(dragged, readOnly: true);
            info.Text = Tr($"Перетаскиваем файлов: {files.Count}.");
        }
        catch (OperationCanceledException)
        {
            args.Cancel = true;
            info.Text = Tr("Файлы скачиваются слишком долго для перетаскивания. Скопируйте их: Ctrl+C.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            args.Cancel = true;
            info.Text = Tr("Не удалось подготовить файлы для перетаскивания.");
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ---- Delete

    private async Task DeleteFilesAsync(FilePage page, IReadOnlyList<TelegramMediaItem> items)
    {
        if (_telegramService is not { } service)
            return;

        DeletePlan<TelegramMediaItem> plan;
        try
        {
            page.Info.Text = Tr("Проверяем, что можно удалить…");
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
            page.Info.Text = Tr("Не удалось проверить права на удаление.");
            return;
        }

        if (plan.DeletableCount == 0)
        {
            page.Info.Text = Tr("Нет права удалять эти файлы.");
            return;
        }

        var text = new StackPanel { Spacing = 12, MaxWidth = 460 };
        void AddText(string line) => text.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        AddText(Tr("Из чата исчезнет всё сообщение: файл и подпись к нему. Вернуть его будет нельзя."));
        if (plan.AlwaysForEveryoneCount > 0)
            AddText(Tr($"Исчезнет у всех участников, иначе здесь удалить нельзя: {plan.AlwaysForEveryoneCount}."));
        if (plan.LockedCount > 0)
            AddText(Tr($"Останется, нет права на удаление: {plan.LockedCount}."));
        var everyone = new CheckBox { Content = Tr("Удалить и у собеседников"), Visibility = plan.CanChoose ? Visibility.Visible : Visibility.Collapsed };
        text.Children.Add(everyone);

        var title = plan.DeletableCount == 1
            ? Tr($"Удалить «{plan.Resolve(false).First().Item.Name}»?")
            : Tr($"Удалить файлы ({plan.DeletableCount})?");
        if (!await AskAsync(title, text, Tr("Удалить"), dangerous: true))
            return;

        var forEveryone = everyone.IsChecked == true;
        _transfers.Add(TransferKind.Delete, Describe(Tr("Удаление"), plan.Resolve(false).Select(i => i.Item.Name), plan.DeletableCount), async (transfer, ct) =>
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
                        transfer.Report(Tr($"Удаляем: {removed.Count} из {plan.DeletableCount}"), (double)removed.Count / plan.DeletableCount);
                    }
                    catch (InvalidOperationException)
                    {
                        failed += part.Length;
                    }
                }
            }
            page.RemoveMessages(removed);
            var result = WithFailures(Tr($"Удалено файлов: {removed.Count}."), failed);
            return ct.IsCancellationRequested ? result with { Text = Tr($"Удаление остановлено. {result.Text}") } : result;
        });
    }

    // ---- Into Telegram. Every way in ends with the same question; nothing is sent without it.

    private void AttachFileDrop(FrameworkElement target, FilePage page)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            var accepts = !_isAsking && _quickLookOverlay is null &&
                          e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Properties.ContainsKey(OwnDataMark);
            e.AcceptedOperation = accepts ? DataPackageOperation.Copy : DataPackageOperation.None;
            if (accepts)
                e.DragUIOverride.Caption = Tr($"Отправить в {page.Target}");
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
                page.Info.Text = Tr("Windows не передала файлы.");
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
                page.Info.Text = Tr("В буфере обмена нет файлов.");
        }
        catch (COMException)
        {
            page.Info.Text = Tr("Буфер обмена занят другой программой, повторите.");
        }
    }

    private async Task PickAndSendFilesAsync(FilePage page)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0)
            await SendFilesAsync(page, files);
    }

    /// <param name="photo">Size of a single picture that may also go as a photo.</param>
    /// <returns>Whether the user agreed.</returns>
    private async Task<bool> SendFilesAsync(FilePage page, IReadOnlyList<IStorageItem> chosen, (int Width, int Height)? photo = null)
    {
        if (page.Chat is not { } chat || _telegramService is not { } service)
            return false;

        var files = chosen.OfType<StorageFile>().Select(f => f.Path).Where(File.Exists).Select(p => new FileInfo(p)).ToList();
        var skipped = chosen.Count - files.Count;
        if (files.Count == 0)
        {
            page.Info.Text = Tr("Папки отправить нельзя, выберите файлы.");
            return false;
        }

        var text = new StackPanel { Spacing = 12, MaxWidth = 460 };
        void AddText(string line, string? brush = null)
        {
            var block = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap };
            if (brush is not null)
                block.Foreground = ThemeBrush(brush);
            text.Children.Add(block);
        }
        AddText(Tr($"Куда: {page.Target}") + (chat.IsForum && page.Topic is null ? Tr(", общий топик") : ""));
        AddText(string.Join('\n', files.Take(6).Select(f => $"{f.Name} · {FormatSize(f.Length)}")) +
                (files.Count > 6 ? Tr($"\nи ещё файлов: {files.Count - 6}") : ""));
        CheckBox? asFile = null;
        if (photo is { } size)
        {
            var fits = PictureFiles.FitsAsPhoto(size.Width, size.Height, files[0].Length);
            asFile = new CheckBox { Content = Tr("Отправить файлом, без сжатия"), IsChecked = !fits, IsEnabled = fits };
            text.Children.Add(asFile);
            if (!fits)
                AddText(Tr("Как фото Telegram её не примет: слишком большая или вытянутая."), "MutedBrush");
            if (!chat.IsSavedMessages)
                AddText(Tr("Картинку увидят участники чата."), "MutedBrush");
        }
        else
            AddText(Tr("Уйдут без сжатия, каждый отдельным сообщением.") + (chat.IsSavedMessages ? "" : Tr(" Их увидят участники чата.")), "MutedBrush");
        if (skipped > 0)
            AddText(Tr($"Папки и недоступные файлы не отправятся: {skipped}."), "MutedBrush");
        if (!await AskAsync(photo is not null ? Tr("Отправить картинку?") : files.Count == 1 ? Tr("Отправить файл?") : Tr($"Отправить файлы ({files.Count})?"), text, Tr("Отправить")))
            return false;
        var sentAs = asFile?.IsChecked == false ? photo : null;

        _transfers.Add(TransferKind.Send, Describe(Tr("Отправка"), files.Select(f => f.Name), files.Count) + Tr($" в {page.Target}"), async (transfer, ct) =>
        {
            var sent = 0;
            var errors = new List<string>();
            var total = Math.Max(1, files.Sum(f => f.Length));
            long before = 0;
            try
            {
                for (var i = 0; i < files.Count; i++)
                {
                    var (file, number, sentBefore) = (files[i], i + 1, before);
                    before += file.Length;
                    void Report(long bytes)
                    {
                        if (before == sentBefore + file.Length) // Not a late report about the previous file.
                            transfer.Report(Tr($"Отправляем {number} из {files.Count}: {file.Name} · {FormatSize(bytes)} из {FormatSize(file.Length)}"), (double)(sentBefore + bytes) / total);
                    }
                    Report(0);
                    try
                    {
                        await service.SendFileAsync(chat.Id, page.Topic?.ForumTopicId ?? 0, file.FullName, sentAs, new Progress<long>(Report), ct);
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
                return new TransferResult(Tr($"Отправка отменена. Уже отправлено: {sent} из {files.Count}."));
            }
            finally
            {
                if (sent > 0 && _filePage == page)
                    page.Refresh();
            }
            return errors.Count == 0
                ? new TransferResult(Tr($"Отправлено файлов: {sent} в {page.Target}."))
                : new TransferResult(Tr($"Отправлено: {sent} из {files.Count}. Не отправлено: {string.Join("; ", errors)}."), HasProblem: true);
        });
        return true;
    }
}
