using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace TExplorer;

// Where the user is and how to get elsewhere: history, path bar and the pages that list folders and chats.
public sealed partial class MainWindow
{
    private readonly NavigationHistory _history = new(NavLocation.Home);
    private readonly StackPanel _pathBar = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private Action? _fitPath;
    private readonly HashSet<long> _loadingForumIds = [];
    private Button? _backButton;
    private Button? _forwardButton;
    private Button? _upButton;
    private Action? _onSourcesChanged;
    private Func<PageState?>? _capturePage;

    /// <summary>A folder or chat shown as an item of a list.</summary>
    private sealed record SourceEntry(NavLocation Location, string Name, string Kind, string Glyph, TelegramChat? Chat = null) : IFileListEntry
    {
        public (long, long, int) Key => (((long)Location.Kind << 32) | (uint)(Location.List?.GetHashCode() ?? 0), Location.ChatId, Location.TopicId);
    }

    private void Navigate(NavLocation location, bool replace = false)
    {
        if (NeedsAccount(location) && !IsConnected)
        {
            var name = location.Kind == NavKind.Chat && FindChat(location.ChatId) is null ? Tr("Избранное") : NameOf(location); // Saved Messages has no id yet.
            _history.Push(NavLocation.Home); // The screen below is the one of «Обзор».
            UpdateNavigationBar();
            ShowConnect(IsSignedOut ? Tr($"Войдите в Telegram, чтобы открыть «{name}».") : Tr("Подключаемся к Telegram…"));
            return;
        }

        location = Placed(location);
        var from = _history.Current;
        RememberPage();
        if (replace)
            _history.Replace(location);
        else
            _history.Push(location);
        ShowLocation(location, from);
        // Going up looks like going back.
        ShowArrival(from.Path.Contains(location) && from != location ? -1 : 1);
    }

    /// <summary>Most links name only the chat. Its section follows from where the chat is.</summary>
    private NavLocation Placed(NavLocation location)
    {
        if (location.Kind == NavKind.Section && !Exists(location))
            return NavLocation.Home;
        if (location.Kind is not (NavKind.Chat or NavKind.Topic))
            return location;
        if (location.ChatId == _telegramService?.SavedMessagesChatId)
            return location with { List = null, IsSaved = true };
        return location.List is not null ? location
            : location with { List = _sourceTree?.ArchiveChats.Any(c => c.Id == location.ChatId) == true ? ChatLists.Archive : ChatLists.All };
    }

    private void GoBack()
    {
        RememberPage();
        Restore(_history.Back(Exists), -1);
    }

    private void GoForward()
    {
        RememberPage();
        Restore(_history.Forward(Exists), 1);
    }

    private void RememberPage()
    {
        if (_capturePage is not null)
            _history.State = _capturePage();
    }

    private void GoUp()
    {
        if (_quickLookOverlay is null && _history.Current.Parent is { } parent)
            Navigate(parent);
    }

    private void Restore(NavLocation? location, int direction)
    {
        if (location is null)
            return;
        ShowLocation(location, null, _history.State);
        ShowArrival(direction);
    }

    private bool IsConnected => _telegramService is { IsReady: true } && _sourceTree is not null;

    private static bool NeedsAccount(NavLocation location) => location.Kind is not (NavKind.Home or NavKind.Settings);

    private bool Exists(NavLocation location) => !NeedsAccount(location) || IsConnected && location.Kind switch
    {
        NavKind.Section => location.List is ChatLists.All or ChatLists.Channels or ChatLists.Groups or ChatLists.Private or ChatLists.Archive || FolderOf(location.List!) is not null,
        NavKind.Chat => FindChat(location.ChatId) is not null,
        NavKind.Topic => FindTopic(location) is not null,
        NavKind.News => _telegramService!.IsNewsOpen,
        _ => true
    };

    private TelegramChat? FindChat(long id) =>
        id == _telegramService?.SavedMessagesChatId ? new TelegramChat(id, Tr("Избранное"), ChatCategory.SavedMessages, true)
        : _sourceTree?.AllChatsById.GetValueOrDefault(id);

    private TelegramForumTopic? FindTopic(NavLocation location) =>
        _forumTopicsCache.GetValueOrDefault(location.ChatId)?.FirstOrDefault(t => t.ForumTopicId == location.TopicId);

    private string NameOf(NavLocation location) => location.Kind switch
    {
        NavKind.Home => Tr("Обзор"),
        NavKind.Settings => Tr("Настройки"),
        NavKind.GlobalSearch => Tr("Поиск"),
        NavKind.Section => ChatListLabel(location.List!).Name,
        NavKind.Radio => Tr("Радио"),
        NavKind.MyAudio => TelegramService.MyAudioTitle,
        NavKind.News => Tr("Новости"),
        NavKind.Topic => FindTopic(location)?.Name ?? Tr("Топик"),
        _ => FindChat(location.ChatId)?.Title ?? Tr("Чат")
    };

    private string NavKeyOf(NavLocation location) => location.Kind switch
    {
        NavKind.Home => "home",
        NavKind.Settings => "settings",
        NavKind.GlobalSearch => "global",
        NavKind.Section => location.List == ChatLists.Archive ? "archive" : "home", // The other sections have no button of their own.
        NavKind.Radio => "radio",
        NavKind.MyAudio => "my-audio",
        NavKind.News => "news",
        NavKind.Topic => $"topic:{location.ChatId}:{location.TopicId}",
        _ => location.ChatId == _telegramService?.SavedMessagesChatId ? "saved" : $"chat:{location.ChatId}"
    };

    /// <param name="from">The place left by going up; it gets selected in the list, as in Explorer.</param>
    /// <param name="state">How the page was left, when coming back to it.</param>
    private void ShowLocation(NavLocation location, NavLocation? from, PageState? state = null)
    {
        if (_quickLookOverlay is not null)
            CloseQuickLook();
        _onSourcesChanged = null;
        _onRadioChanged = null;
        _capturePage = null;
        UpdateNavigationBar();

        switch (location.Kind)
        {
            case NavKind.Settings:
                ShowSettings();
                return;
            case NavKind.Home when !IsConnected:
                ShowConnect();
                return;
        }

        _showingSettings = false;
        _workspaceCts?.Cancel();
        _workspaceCts = new CancellationTokenSource();
        SetSelectedNav(NavKeyOf(location));
        _content.Children.Clear();
        _loadedItems.Clear();
        _selectedItems.Clear();

        switch (location.Kind)
        {
            case NavKind.Radio:
                ShowRadio();
                break;
            case NavKind.MyAudio:
                _ = ShowMyAudioAsync(_workspaceCts.Token);
                break;
            case NavKind.News:
                ShowNews(state, _workspaceCts.Token);
                break;
            case NavKind.GlobalSearch:
                _ = RenderExplorerWorkspaceAsync(true, null, null, state, _workspaceCts.Token);
                break;
            case NavKind.Chat or NavKind.Topic when FindChat(location.ChatId) is { } chat:
                _ = RenderExplorerWorkspaceAsync(false, chat, FindTopic(location), state, _workspaceCts.Token);
                if (chat.IsForum)
                    _ = ExpandForumAsync(chat); // After the page is open: a slow answer must not bring the user back here.
                break;
            case NavKind.Home:
                RenderOverview(from, state);
                break;
            default:
                RenderSourceList(location, from, state);
                break;
        }
    }

    /// <param name="direction">1 when going deeper or forward, -1 when going back.</param>
    private void ShowArrival(int direction)
    {
        var page = _workspaceHost.Visibility == Visibility.Visible ? _workspaceHost : (UIElement?)_mainScroll;
        if (page is not null)
            Motion.Enter(page, fromX: 28 * direction);
    }

    // ---- Path bar

    private FrameworkElement BuildNavigationBar()
    {
        var bar = new Grid { ColumnSpacing = 10 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button NavigationButton(string glyph, string name, string keys, Action action)
        {
            var button = Quiet(new Button
            {
                Content = Icon(glyph, 14),
                Width = 34,
                Height = 34,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0)
            });
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, $"{name} ({keys})");
            button.Click += (_, _) => action();
            return button;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        buttons.Children.Add(_backButton = NavigationButton("\uE72B", Tr("Назад"), "Alt+←", GoBack));
        buttons.Children.Add(_forwardButton = NavigationButton("\uE72A", Tr("Вперёд"), "Alt+→", GoForward));
        buttons.Children.Add(_upButton = NavigationButton("\uE74A", Tr("Вверх"), "Alt+↑", GoUp));
        bar.Children.Add(buttons);

        var pathScroll = new ScrollViewer
        {
            Content = _pathBar,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        // A long path shows its end: the current place matters most.
        _pathBar.SizeChanged += (_, _) => pathScroll.ChangeView(double.MaxValue, null, null, disableAnimation: true);
        _fitPath = () => FitPath(pathScroll.ActualWidth);
        pathScroll.SizeChanged += (_, _) => _fitPath();
        Grid.SetColumn(pathScroll, 1);
        bar.Children.Add(pathScroll);

        Grid.SetColumn(_status, 2);
        bar.Children.Add(_status);
        var workBar = BuildWorkBar();
        Grid.SetColumn(workBar, 2);
        bar.Children.Add(workBar);
        bar.SizeChanged += (_, e) => _workText.MaxWidth = Math.Clamp(e.NewSize.Width - 370, 100, 380); // The buttons beside it must stay reachable.
        return bar;
    }

    private void UpdateNavigationBar()
    {
        if (_backButton is null || _forwardButton is null || _upButton is null)
            return;
        _backButton.IsEnabled = _history.CanGoBack;
        _forwardButton.IsEnabled = _history.CanGoForward;
        _upButton.IsEnabled = _history.Current.Parent is not null;

        _pathBar.Children.Clear();
        foreach (var location in _history.Current.Path)
        {
            if (location == _history.Current)
            {
                _pathBar.Children.Add(new TextBlock
                {
                    Text = NameOf(location),
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 6, 1)
                });
                continue;
            }

            var link = Quiet(new Button
            {
                Content = NameOf(location),
                FontSize = 14,
                Padding = new Thickness(6, 4, 6, 5),
                BorderThickness = new Thickness(0),
                Foreground = ThemeBrush("MutedBrush")
            });
            link.Click += (_, _) => Navigate(location);
            _pathBar.Children.Add(link);
            _pathBar.Children.Add(Icon("\uE76C", 9, ThemeBrush("SubtleTextBrush")));
        }
        _fitPath?.Invoke();
    }

    /// <summary>In a narrow window the upper places go as a whole, each with its arrow, instead of being cut in the middle.</summary>
    private void FitPath(double room)
    {
        if (room <= 0)
            return;
        double Width(UIElement part)
        {
            part.Visibility = Visibility.Visible;
            part.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return part.DesiredSize.Width + _pathBar.Spacing;
        }
        var widths = _pathBar.Children.Select(Width).ToList();
        for (var i = 0; i + 2 < widths.Count && widths.Skip(i).Sum() - _pathBar.Spacing > room; i += 2)
            _pathBar.Children[i].Visibility = _pathBar.Children[i + 1].Visibility = Visibility.Collapsed;
    }

    private void AttachNavigationInput()
    {
        void AddShortcut(VirtualKey key, Action action)
        {
            var shortcut = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Menu };
            shortcut.Invoked += (_, e) =>
            {
                e.Handled = true;
                if (_quickLookOverlay is null)
                    action();
            };
            Root.KeyboardAccelerators.Add(shortcut);
        }

        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        AddShortcut(VirtualKey.Left, GoBack);
        AddShortcut(VirtualKey.Right, GoForward);
        AddShortcut(VirtualKey.Up, GoUp);

        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var button = e.GetCurrentPoint(Root).Properties.PointerUpdateKind;
            if (_quickLookOverlay is not null)
                return;
            if (button == PointerUpdateKind.XButton1Pressed)
                GoBack();
            else if (button == PointerUpdateKind.XButton2Pressed)
                GoForward();
        }), handledEventsToo: true);
    }

    // ---- Forums in the sidebar

    private async Task ExpandForumAsync(TelegramChat chat)
    {
        _expandedForumChatIds.Add(chat.Id);
        if (_forumTopicsCache.ContainsKey(chat.Id) || _telegramService is null)
        {
            RenderSourceTree();
            return;
        }
        if (!_loadingForumIds.Add(chat.Id))
            return;

        try
        {
            var request = _telegramService.GetForumTopicsAsync(chat.Id);
            if (await _telegramService.AnswersAsync(request, CancellationToken.None))
            {
                _forumTopicsCache[chat.Id] = await request;
            }
            else
            {
                _forumTopicsCache[chat.Id] = OfflineTopics(chat.Id);
                _offlineTopicChats.Add(chat.Id);
            }
        }
        catch
        {
            _expandedForumChatIds.Remove(chat.Id);
            _status.Text = Tr($"Не удалось загрузить топики форума «{chat.Title}». Раскройте его снова, чтобы повторить.");
        }
        finally
        {
            _loadingForumIds.Remove(chat.Id);
        }
        RenderSourceTree();
    }

    private void ToggleForum(TelegramChat chat)
    {
        if (_expandedForumChatIds.Remove(chat.Id))
            RenderSourceTree();
        else
            _ = ExpandForumAsync(chat);
    }

    // ---- Folders and chats as a list

    private static string GlyphOf(TelegramChat chat) => chat.Category switch
    {
        ChatCategory.SavedMessages => "\uE734",
        ChatCategory.Channel => "\uE789",
        _ when chat.IsForum => "\uE8F2",
        ChatCategory.GroupOrForum => "\uE716",
        _ when chat.IsBot => "\uE99A",
        _ => "\uE77B"
    };

    private static string KindOf(TelegramChat chat) => chat.Category switch
    {
        ChatCategory.SavedMessages => Tr("Видите только вы"),
        ChatCategory.Channel => Tr("Канал"),
        _ when chat.IsForum => Tr("Форум"),
        ChatCategory.GroupOrForum => Tr("Группа"),
        _ when chat.IsBot => Tr("Бот"),
        _ => Tr("Личный чат")
    };

    private IReadOnlyList<SourceEntry> EntriesOf(NavLocation section) => _sourceTree is null ? [] :
        ChatLists.Pick(_sourceTree, section.List!, _telegramService?.SavedMessagesChatId ?? 0)
            .Select(chat => new SourceEntry(new NavLocation(NavKind.Chat, section.List, chat.Id), chat.Title, KindOf(chat), GlyphOf(chat), chat))
            .ToList();

    private static void ShowSourceMenu(FrameworkElement target, Windows.Foundation.Point position, Action open)
    {
        var entry = new MenuFlyoutItem { Text = Tr("Открыть") };
        entry.Click += (_, _) => open();
        new MenuFlyout { Items = { entry } }.ShowAt(target, position);
    }

    /// <summary>The sections, not the chats: those are on the left.</summary>
    private void RenderOverview(NavLocation? from, PageState? state)
    {
        _filePage = null;
        _onOfflineChanged = null;
        _onTrackChanged = null;
        _onZoom = null;
        _onViewModeChanged = null;
        _searchBox = null;
        _workspaceHost.Children.Clear();
        _workspaceHost.RowDefinitions.Clear();
        ShowWorkspaceHost(true);

        var list = new FileListView(ThemeBrush) { OpensOnClick = true, IsKeyboardSuspended = () => _quickLookOverlay is not null };
        AutomationProperties.SetName(list, Tr("Обзор"));
        var note = new TextBlock
        {
            Text = Tr("Папок пока нет. Создайте их в Telegram, и они появятся здесь."),
            FontSize = 13,
            Foreground = ThemeBrush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(6, 8, 6, 24)
        };
        _workspaceHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _workspaceHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(note, 1);
        _workspaceHost.Children.Add(list);
        _workspaceHost.Children.Add(note);

        void Fill()
        {
            if (_sourceTree is null)
                return;
            var savedId = _telegramService?.SavedMessagesChatId ?? 0;
            var (lists, beforeFolders) = ChatLists.Overview(_sourceTree, savedId, _showsArchive);
            var entries = lists.Select(id =>
            {
                var (glyph, name) = ChatListLabel(id);
                return new SourceEntry(new NavLocation(NavKind.Section, id), name, Tr($"Чатов: {ChatLists.Pick(_sourceTree, id, savedId).Count}"), glyph);
            }).ToList();
            note.Visibility = beforeFolders == lists.Count ? Visibility.Visible : Visibility.Collapsed;
            if (entries.SequenceEqual(list.Items.Cast<SourceEntry>()))
                return; // Telegram tells of every new message; the page must not flicker.
            list.SetItems(entries, beforeFolders == lists.Count
                ? [new FileSection(0, Tr("Чаты"))]
                : [new FileSection(0, Tr("Чаты")), new FileSection(beforeFolders, Tr("Папки Telegram"))]);
        }

        void Open(int index)
        {
            var section = ((SourceEntry)list.Items[index]).Location;
            if (section.List != ChatLists.Archive)
            {
                // The list on the left shows the same section, so the next chat is at hand.
                _chatList = section.List;
                SavePreferences();
                RenderSourceTree();
            }
            Navigate(section);
        }

        list.OpenRequested += Open;
        list.MenuRequested += (index, target, position) => ShowSourceMenu(target, position, () => Open(index));
        list.SetAppearance(SourceAppearance(ExplorerViewMode.Tiles) with { HeaderHeight = 44 });
        Fill();
        if (state is not null)
            list.RestoreView(state.Top, state.Selected);
        _capturePage = () => new PageState(string.Empty, Top: list.TopItem, Selected: list.CurrentKey);
        var origin = from?.Path;
        for (var i = 0; origin is not null && i < list.Items.Count; i++)
        {
            if (origin.Contains(((SourceEntry)list.Items[i]).Location))
                list.SelectOnLoad(i);
        }

        _fileList = list;
        _onSourcesChanged = Fill;
        _refreshWorkspace = () => _ = RefreshSourcesFromTelegramAsync();
    }

    private void RenderSourceList(NavLocation location, NavLocation? from, PageState? state)
    {
        _filePage = null;
        _onOfflineChanged = null;
        _onTrackChanged = null;
        _onZoom = null;
        _workspaceHost.Children.Clear();
        _workspaceHost.RowDefinitions.Clear();
        ShowWorkspaceHost(true);

        void AddRow(FrameworkElement element, GridLength height)
        {
            Grid.SetRow(element, _workspaceHost.RowDefinitions.Count);
            _workspaceHost.RowDefinitions.Add(new RowDefinition { Height = height });
            _workspaceHost.Children.Add(element);
        }

        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var (filterHost, filterBox, _) = BuildSearchField(Tr("Найти чат по названию"), 38);
        toolbar.Children.Add(filterHost);
        var viewModeBox = BuildViewModeBox();
        Grid.SetColumn(viewModeBox, 1);
        toolbar.Children.Add(viewModeBox);
        AddRow(toolbar, GridLength.Auto);

        var list = new FileListView(ThemeBrush) { OpensOnClick = true, IsKeyboardSuspended = () => _quickLookOverlay is not null };
        AutomationProperties.SetName(list, Tr("Чаты"));
        var emptyText = new TextBlock
        {
            Foreground = ThemeBrush("MutedBrush"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 48, 0, 0),
            IsHitTestVisible = false
        };
        var listHost = new Grid();
        listHost.Children.Add(list);
        listHost.Children.Add(emptyText);
        AddRow(listHost, new GridLength(1, GridUnitType.Star));

        var info = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(info, "StatusText");
        AddRow(new Border
        {
            Height = 40,
            BorderBrush = ThemeBrush("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = info
        }, GridLength.Auto);

        void UpdateInfo() => info.Text = Tr($"Чатов: {list.Items.Count}");

        void Fill()
        {
            var filter = filterBox.Text.Trim();
            var entries = EntriesOf(location).Where(e => e.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
            list.SetItems(entries);
            emptyText.Text = filter.Length > 0 ? Tr("Ничего не найдено.") : Tr("Здесь пока нет чатов.");
            emptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Open(int index) => Navigate(((SourceEntry)list.Items[index]).Location);

        list.SelectionChanged += UpdateInfo;
        list.OpenRequested += Open;
        list.MenuRequested += (index, target, position) => ShowSourceMenu(target, position, () => Open(index));
        filterBox.TextChanged += (_, _) => Fill();
        viewModeBox.SelectionChanged += (_, _) =>
        {
            if (TakeViewMode(viewModeBox))
                list.SetAppearance(SourceAppearance(_viewMode));
        };

        list.SetAppearance(SourceAppearance(_viewMode));
        filterBox.Text = state?.Query ?? string.Empty;
        Fill();
        if (state is not null)
            list.RestoreView(state.Top, state.Selected);
        _capturePage = () => new PageState(filterBox.Text, Top: list.TopItem, Selected: list.CurrentKey);
        var origin = from?.Path;
        for (var i = 0; origin is not null && i < list.Items.Count; i++)
        {
            if (origin.Contains(((SourceEntry)list.Items[i]).Location))
                list.SelectOnLoad(i);
        }

        _fileList = list;
        _searchBox = filterBox;
        _onViewModeChanged = mode => viewModeBox.SelectedIndex = (int)mode;
        _onSourcesChanged = () =>
        {
            if (Exists(location))
                Fill();
            else
                Navigate(NavLocation.Home, replace: true); // The folder was deleted in Telegram.
        };
        _refreshWorkspace = () => _ = RefreshSourcesFromTelegramAsync();
    }

    /// <summary>Chats whose name fits what is being typed, the archive included. They come from memory, so no Enter is needed.</summary>
    private FrameworkElement BuildFoundChats(TextBox searchBox, Button searchButton, CancellationToken ct)
    {
        const int most = 30;
        var title = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(0, 0, 0, 12) };
        var host = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed,
            Children =
            {
                title,
                new ScrollViewer
                {
                    Content = row,
                    HorizontalScrollMode = ScrollMode.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollMode = ScrollMode.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                }
            }
        };

        Button Found(TelegramChat chat, bool isArchived)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = chat.Title, FontSize = 13, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = KindOf(chat) + (isArchived ? Tr(" · в архиве") : ""), FontSize = 12, Foreground = ThemeBrush("MutedBrush") });
            var button = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { BuildAvatar(chat, 34), text } },
                Padding = new Thickness(8, 6, 16, 6),
                CornerRadius = new CornerRadius(24)
            };
            AutomationProperties.SetName(button, Tr($"Открыть чат «{chat.Title}»"));
            ToolTipService.SetToolTip(button, chat.Title);
            button.Click += (_, _) => Navigate(new NavLocation(NavKind.Chat, ChatId: chat.Id));
            return button;
        }

        searchBox.TextChanged += (_, _) =>
        {
            row.Children.Clear();
            var isSearching = _sourceTree is not null && !string.IsNullOrWhiteSpace(searchBox.Text);
            var found = isSearching
                ? ChatSearch.Find(_sourceTree!.MainChats.Select(c => (Chat: c, IsArchived: false))
                    .Concat(_sourceTree.ArchiveChats.Select(c => (Chat: c, IsArchived: true)))
                    .DistinctBy(c => c.Chat.Id), c => c.Chat.Title, searchBox.Text)
                : [];
            foreach (var (chat, isArchived) in found.Take(most))
                row.Children.Add(Found(chat, isArchived));
            title.Text = found.Count > most ? Tr($"Чаты: {found.Count}, показаны первые {most}") : Tr($"Чаты: {found.Count}");
            host.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        };

        // Only for a search that goes to Telegram anyway: typing alone sends nothing out.
        async Task AddSponsoredAsync()
        {
            var query = searchBox.Text.Trim();
            if (query.Length == 0 || _telegramService is not { IsOffline: false } service)
                return;
            List<(Ad Ad, TelegramChat Chat)> sponsored;
            try
            {
                sponsored = await service.FindSponsoredChatsAsync(query, ct);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
            {
                return;
            }
            if (ct.IsCancellationRequested || searchBox.Text.Trim() != query)
                return;
            foreach (var old in row.Children.OfType<Grid>().ToList())
                row.Children.Remove(old);
            foreach (var (ad, chat) in sponsored)
                row.Children.Add(Sponsored(new ShownAd(ad, null, null), chat));
            if (sponsored.Count > 0 && host.Visibility == Visibility.Collapsed)
                title.Text = Tr("Чаты");
            host.Visibility = row.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        Grid Sponsored(ShownAd shown, TelegramChat chat)
        {
            var name = new TextBlock { Text = chat.Title, FontSize = 13, MaxWidth = 190, TextWrapping = TextWrapping.Wrap };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, new TextBlock { Text = shown.Ad.Label, FontSize = 12, Foreground = ThemeBrush("MutedBrush") } } };
            var button = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { BuildAvatar(chat, 34), text } },
                Padding = new Thickness(8, 6, 16, 6),
                CornerRadius = new CornerRadius(24)
            };
            AutomationProperties.SetName(button, Tr($"Открыть рекламу «{chat.Title}»"));
            button.Click += (_, _) => _ = OpenAdAsync(shown, false, false);
            var item = new Grid { ColumnSpacing = 2, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
            item.Children.Add(button);
            var menu = BuildAdMenu(shown, all =>
            {
                foreach (var other in row.Children.OfType<Grid>().Where(g => all || g == item).ToList())
                    row.Children.Remove(other);
            });
            Grid.SetColumn(menu, 1);
            item.Children.Add(menu);
            WatchAd(shown, name);
            return item;
        }

        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                _ = AddSponsoredAsync();
        };
        searchButton.Click += (_, _) => _ = AddSponsoredAsync();
        return host;
    }

    private async Task RefreshSourcesFromTelegramAsync()
    {
        try
        {
            if (_telegramService is not null)
                await _telegramService.RefreshSourcesAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            _status.Text = Tr("Не удалось обновить список чатов.");
        }
    }

    private FileListAppearance SourceAppearance(ExplorerViewMode mode)
    {
        // Folders and chats take the same room, so names stay in one line.
        FrameworkElement Picture(SourceEntry entry, double size)
        {
            if (entry.Chat is not null)
                return BuildAvatar(entry.Chat, size);
            var icon = Icon(entry.Glyph, Math.Round(size * 0.65), ThemeBrush("AccentBrush"));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            return new Border { Width = size, Height = size, Child = icon };
        }

        UIElement Row(SourceEntry entry, double iconSize, bool twoLines)
        {
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(38, 0, 8, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(Picture(entry, iconSize));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Name(entry));
            if (twoLines)
                text.Children.Add(Kind(entry));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            ToolTipService.SetToolTip(row, $"{entry.Name}\n{entry.Kind}");
            return row;
        }

        UIElement TableRow(SourceEntry entry)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            row.Children.Add(Row(entry, 30, twoLines: false));
            var kind = Kind(entry);
            Grid.SetColumn(kind, 1);
            row.Children.Add(kind);
            return row;
        }

        UIElement Card(SourceEntry entry)
        {
            var card = new StackPanel { Spacing = 6, Padding = new Thickness(10), VerticalAlignment = VerticalAlignment.Center };
            var icon = Picture(entry, 60);
            icon.Margin = new Thickness(0, 0, 0, 6);
            card.Children.Add(icon);
            foreach (var line in new[] { Name(entry), Kind(entry) })
            {
                line.HorizontalAlignment = HorizontalAlignment.Center;
                card.Children.Add(line);
            }
            ToolTipService.SetToolTip(card, entry.Name);
            return card;
        }

        static TextBlock Name(SourceEntry entry) => new() { Text = entry.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };

        TextBlock Kind(SourceEntry entry) => new()
        {
            Text = entry.Kind,
            FontSize = 12,
            Foreground = ThemeBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        return mode switch
        {
            ExplorerViewMode.List => new(265, 34, 4, VerticalAlignment.Center, e => Row((SourceEntry)e, 24, twoLines: false)),
            ExplorerViewMode.Tiles => new(280, 60, 6, VerticalAlignment.Center, e => Row((SourceEntry)e, 44, twoLines: true)),
            ExplorerViewMode.Grid => new(180, 140, 8, VerticalAlignment.Top, e => Card((SourceEntry)e)),
            _ => new(0, 44, 2, VerticalAlignment.Center, e => TableRow((SourceEntry)e))
        };
    }

    // ---- View mode, shared by files and folders

    private ComboBox BuildViewModeBox()
    {
        var box = new ComboBox
        {
            Width = 168,
            Height = 38,
            MinHeight = 38,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        box.Items.Add(IconLabel("\uE8FD", Tr("Таблица")));
        box.Items.Add(IconLabel("\uE8A9", Tr("Список")));
        box.Items.Add(IconLabel("\uECA5", Tr("Плитка")));
        box.Items.Add(IconLabel("\uE80A", Tr("Сетка")));
        box.SelectedIndex = (int)_viewMode;
        AutomationProperties.SetName(box, Tr("Вид"));
        ToolTipService.SetToolTip(box, Tr("Вид")); // In a narrow window only the icon is left.
        return box;
    }

    private bool TakeViewMode(ComboBox box)
    {
        var mode = Enum.IsDefined(typeof(ExplorerViewMode), box.SelectedIndex) ? (ExplorerViewMode)box.SelectedIndex : ExplorerViewMode.Table;
        if (mode == _viewMode)
            return false;
        _viewMode = mode;
        SavePreferences();
        return true;
    }
}
