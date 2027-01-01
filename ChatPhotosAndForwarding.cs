using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Streams;
using Windows.System;

namespace TExplorer;

// Chat photos, and sending files that are already in Telegram to another chat.
public sealed partial class MainWindow
{
    // ---- Photos

    /// <summary>A round photo of the chat; letters on a colour until it arrives or when there is none.</summary>
    private FrameworkElement BuildAvatar(TelegramChat chat, double size)
    {
        var avatar = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        avatar.Children.Add(new Ellipse { Fill = chat.IsSavedMessages ? ThemeBrush("AccentBrush") : new SolidColorBrush(ToColor(AvatarText.ColorOf(chat.Id))) });
        if (chat.IsSavedMessages)
        {
            avatar.Children.Add(Icon("\uE734", size * 0.5, ThemeBrush("CardBrush")));
            return avatar;
        }
        avatar.Children.Add(new TextBlock
        {
            Text = AvatarText.InitialsOf(chat.Title),
            FontSize = size * 0.4,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        AutomationProperties.SetAccessibilityView(avatar, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        if (chat.PhotoFileId == 0)
            return avatar;

        var photo = new Ellipse();
        avatar.Children.Add(photo);
        var visible = new CancellationTokenSource();
        avatar.Unloaded += (_, _) => visible.Cancel();
        _ = LoadAvatarAsync(chat, photo, size, visible.Token);
        return avatar;
    }

    private const double RowAvatarSize = 22;
    private readonly Dictionary<int, Brush> _rowAvatars = []; // By the file of the photo: the sidebar is built anew on every move, and the photos must not blink.

    /// <summary>A small photo for a row of the sidebar. It is loaded when the row comes near the screen: there may be hundreds.</summary>
    private FrameworkElement BuildRowAvatar(TelegramChat chat)
    {
        if (_rowAvatars.TryGetValue(chat.PhotoFileId, out var ready))
            return new Ellipse { Width = RowAvatarSize, Height = RowAvatarSize, VerticalAlignment = VerticalAlignment.Center, Fill = ready };

        var avatar = (Grid)BuildAvatar(chat with { PhotoFileId = 0 }, RowAvatarSize);
        if (avatar.Children.OfType<TextBlock>().FirstOrDefault() is { } letters)
        {
            // Two letters would be too small to read.
            letters.Text = System.Globalization.StringInfo.GetNextTextElement(letters.Text);
            letters.FontSize = 11;
        }
        if (chat.PhotoFileId == 0)
            return avatar;

        var photo = new Ellipse();
        avatar.Children.Add(photo);
        var visible = new CancellationTokenSource();
        avatar.Unloaded += (_, _) => visible.Cancel();
        void OnMoved(FrameworkElement sender, EffectiveViewportChangedEventArgs e)
        {
            if (e.BringIntoViewDistanceY > 200)
                return;
            avatar.EffectiveViewportChanged -= OnMoved;
            _ = LoadAvatarAsync(chat, photo, RowAvatarSize, visible.Token, brush => _rowAvatars[chat.PhotoFileId] = brush);
        }
        avatar.EffectiveViewportChanged += OnMoved;
        return avatar;
    }

    /// <param name="loaded">Gets the photo itself, not the preview before it.</param>
    private async Task LoadAvatarAsync(TelegramChat chat, Ellipse target, double size, CancellationToken ct, Action<Brush>? loaded = null)
    {
        void Show(BitmapImage image) => target.Fill = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
        try
        {
            if (!_thumbFilePathCache.TryGetValue(chat.PhotoFileId, out var path) || !File.Exists(path))
            {
                if (!string.IsNullOrEmpty(chat.MiniPhoto))
                {
                    using var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(Convert.FromBase64String(chat.MiniPhoto).AsBuffer());
                    stream.Seek(0);
                    var preview = new BitmapImage();
                    await preview.SetSourceAsync(stream);
                    if (!ct.IsCancellationRequested)
                        Show(preview);
                }
                if (_telegramService is null)
                    return;
                path = await _telegramService.DownloadFileAsync(chat.PhotoFileId, null, ct, priority: 10);
                _thumbFilePathCache[chat.PhotoFileId] = path;
            }
            if (ct.IsCancellationRequested)
                return;
            Show(new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = (int)size, UriSource = new Uri(path) });
            loaded?.Invoke(target.Fill);
        }
        catch (Exception)
        {
            // The letters or the tiny preview stay: a missing photo must not disturb the list.
        }
    }

    // ---- To another chat. Telegram copies the files on its side, nothing is downloaded.

    /// <summary>Where files can go: first the own storage, then the chats in Telegram's order.</summary>
    private List<TelegramChat> Recipients()
    {
        var chats = new List<TelegramChat>();
        if (_telegramService?.SavedMessagesChatId is long savedId && FindChat(savedId) is { } saved)
            chats.Add(saved);
        chats.AddRange((_sourceTree?.MainChats ?? []).Concat(_sourceTree?.ArchiveChats ?? []).Where(c => c.CanPost && !c.IsSavedMessages));
        return chats.DistinctBy(c => c.Id).ToList();
    }

    private async Task ForwardFilesAsync(FilePage page, IReadOnlyList<TelegramMediaItem> items)
    {
        if (_telegramService is not { } service || items.Count == 0)
            return;

        var rights = new List<(TelegramMediaItem Item, ForwardRights Rights)>();
        try
        {
            page.Info.Text = Tr("Проверяем, что можно отправить…");
            foreach (var group in items.DistinctBy(i => (i.ChatId, i.MessageId)).Chunk(50))
            {
                rights.AddRange(await Task.WhenAll(group.Select(async i =>
                    (i, await service.GetForwardRightsAsync(i.ChatId, i.MessageId, CancellationToken.None)))));
            }
            page.Info.Text = string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException or IOException)
        {
            page.Info.Text = Tr("Не удалось проверить, можно ли отправить файлы.");
            return;
        }

        var locked = rights.RemoveAll(r => r.Rights == ForwardRights.None);
        if (rights.Count == 0)
        {
            page.Info.Text = Tr("Чат запрещает пересылать эти файлы.");
            return;
        }
        if (await AskRecipientAsync(rights.Select(r => r.Item).ToList(), locked,
                canCopy: rights.Any(r => r.Rights.HasFlag(ForwardRights.Copy)), canForward: rights.Any(r => r.Rights.HasFlag(ForwardRights.Forward))) is not var (chat, topic, showSource))
            return;

        var needed = showSource ? ForwardRights.Forward : ForwardRights.Copy;
        var allowed = rights.Where(r => r.Rights.HasFlag(needed)).Select(r => r.Item).ToList();
        var refused = rights.Count - allowed.Count;
        var where = topic is null ? Tr($"«{chat.Title}»") : Tr($"«{chat.Title}», топик «{topic.Name}»");
        _transfers.Add(TransferKind.Send, Describe(Tr("Отправка"), allowed.Select(i => i.Name), allowed.Count) + Tr($" в {where}"), async (transfer, ct) =>
        {
            var (sent, failed) = (0, refused);
            string? reason = null;
            var stopped = false;
            foreach (var group in allowed.GroupBy(i => i.ChatId))
            {
                foreach (var part in TdlibMessageApi.PartsToForward(group.Select(i => i.MessageId)))
                {
                    if (stopped = ct.IsCancellationRequested)
                        break;
                    transfer.Report(Tr($"Отправляем: {sent} из {allowed.Count}"), (double)sent / allowed.Count);
                    try
                    {
                        var result = await service.ForwardMessagesAsync(group.Key, part, chat.Id, topic?.ForumTopicId ?? 0, asCopy: !showSource, ct);
                        sent += result.Sent;
                        failed += result.Failed;
                        reason ??= result.Reason;
                        stopped = result.Stopped;
                    }
                    catch (InvalidOperationException ex)
                    {
                        failed += part.Length;
                        reason ??= ex.Message;
                    }
                }
                if (stopped)
                    break;
            }
            if (sent > 0 && _filePage is { } open && open.Chat?.Id == chat.Id && (open.Topic is null || open.Topic.ForumTopicId == topic?.ForumTopicId))
                open.Refresh();
            if (stopped)
                return new TransferResult(Tr($"Отправка отменена. Уже отправлено: {sent} из {allowed.Count}."));
            var text = Tr($"Отправлено файлов: {sent} в {where}.");
            return failed == 0
                ? new TransferResult(text)
                : new TransferResult(Tr($"{text} Не отправлено: {failed}{(reason is null ? "" : $", {reason}")}."), HasProblem: true);
        });
    }

    /// <summary>Asks where to send the files. The answer is also the consent: nothing is sent without it.</summary>
    private async Task<(TelegramChat Chat, TelegramForumTopic? Topic, bool ShowSource)?> AskRecipientAsync(
        IReadOnlyList<TelegramMediaItem> items, int locked, bool canCopy, bool canForward)
    {
        var all = Recipients();
        var panel = new StackPanel { Spacing = 12, Width = 440 };
        TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ThemeBrush("MutedBrush") };

        var (searchHost, search, _) = BuildSearchField(Tr("Кому: имя чата, канала или человека"), 38);
        panel.Children.Add(searchHost);
        var list = new ListView
        {
            Height = Math.Clamp(Root.ActualHeight - 460, 150, 300),
            SelectionMode = ListViewSelectionMode.Single,
            // Rows are built only for what is visible: there may be hundreds of chats.
            ItemTemplate = (DataTemplate)XamlReader.Load(
                """<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><ContentControl HorizontalContentAlignment="Stretch" IsTabStop="False" /></DataTemplate>""")
        };
        AutomationProperties.SetName(list, Tr("Кому отправить"));
        list.ContainerContentChanging += (_, e) =>
        {
            e.Handled = true;
            if (e.ItemContainer.ContentTemplateRoot is not ContentControl row)
                return;
            if (e.InRecycleQueue || e.Item is not TelegramChat chat)
            {
                row.Content = null;
                return;
            }
            AutomationProperties.SetName(e.ItemContainer, $"{chat.Title}, {KindOf(chat)}");
            row.Content = BuildRecipientRow(chat);
        };
        panel.Children.Add(list);
        var empty = Note(Tr("Никого не нашлось. Каналы, где вы не можете публиковать, не показываются."));
        panel.Children.Add(empty);

        var topics = new ComboBox { Header = Tr("Топик"), HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
        panel.Children.Add(topics);
        var source = new CheckBox { Content = Tr("Показать, откуда переслано"), IsChecked = !canCopy, IsEnabled = canCopy && canForward };
        panel.Children.Add(source);
        var summary = Note("");
        panel.Children.Add(summary);
        if (locked > 0)
            panel.Children.Add(Note(Tr($"Не отправятся, чат запрещает пересылку: {locked}.")));

        ContentDialog? dialog = null;
        TelegramChat? chosen = null;
        IReadOnlyList<TelegramForumTopic> chosenTopics = [];
        void Update()
        {
            summary.Text = chosen is null
                ? Tr("Выберите, кому отправить.")
                : Tr($"Куда: «{chosen.Title}».") + (chosen.IsSavedMessages ? Tr(" Это видите только вы.") : Tr(" Файлы с подписями увидят все, кто есть в этом чате."));
            if (dialog is not null)
                dialog.IsPrimaryButtonEnabled = chosen is not null && (!chosen.IsForum || topics.SelectedIndex >= 0);
        }
        async Task LoadTopicsAsync(TelegramChat forum)
        {
            topics.PlaceholderText = Tr("Загружаем топики…");
            try
            {
                if (!_forumTopicsCache.TryGetValue(forum.Id, out var loaded) && _telegramService is not null)
                    _forumTopicsCache[forum.Id] = loaded = await _telegramService.GetForumTopicsAsync(forum.Id);
                if (chosen != forum)
                    return; // Another chat has been chosen meanwhile.
                chosenTopics = loaded ?? [];
                foreach (var topic in chosenTopics)
                    topics.Items.Add(topic.Name);
                topics.PlaceholderText = Tr("Выберите топик");
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException or IOException)
            {
                if (chosen == forum)
                    topics.PlaceholderText = Tr("Не удалось загрузить топики");
            }
        }
        list.SelectionChanged += (_, _) =>
        {
            chosen = list.SelectedItem as TelegramChat;
            topics.Items.Clear();
            chosenTopics = [];
            topics.Visibility = chosen?.IsForum == true ? Visibility.Visible : Visibility.Collapsed;
            if (chosen?.IsForum == true)
                _ = LoadTopicsAsync(chosen);
            Update();
        };
        topics.SelectionChanged += (_, _) => Update();
        void Fill()
        {
            var keep = chosen;
            var found = ChatSearch.Find(all, c => c.Title, search.Text);
            list.ItemsSource = found;
            list.SelectedItem = keep is not null && found.Contains(keep) ? keep : null;
            empty.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Down || list.Items.Count == 0)
                return;
            e.Handled = true;
            if (list.SelectedIndex < 0)
                list.SelectedIndex = 0;
            (list.ContainerFromIndex(list.SelectedIndex) as Control ?? list).Focus(FocusState.Keyboard);
        };
        Fill();

        var title = items.Count == 1 ? Tr($"Отправить «{items[0].Name}»") : Tr($"Отправить файлы ({items.Count})");
        var agreed = await AskAsync(title, panel, Tr("Отправить"), configure: d =>
        {
            dialog = d;
            d.Opened += (_, _) => search.Focus(FocusState.Programmatic);
            Update();
        });
        if (!agreed || chosen is null)
            return null;
        return (chosen, chosen.IsForum ? chosenTopics[topics.SelectedIndex] : null, source.IsChecked == true);
    }

    private Grid BuildRecipientRow(TelegramChat chat)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(BuildAvatar(chat, 36));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = chat.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = KindOf(chat), FontSize = 12, Foreground = ThemeBrush("MutedBrush") });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }
}
