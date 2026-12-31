using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace TExplorer;

public sealed partial class MainWindow : Window
{
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private readonly AccessibilitySettings _accessibility = new();
    private readonly MainViewModel _vm = new();
    private readonly Grid _layout = new();
    private readonly StackPanel _content = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _pageTitle = new();
    private readonly TextBlock _pageSubtitle = new();

    private ScrollViewer? _mainScroll;
    private readonly Grid _workspaceHost = new() { RowSpacing = 10, Visibility = Visibility.Collapsed };
    private FileListView? _fileList;
    private Action? _refreshWorkspace;
    private TextBox? _searchBox;
    private Action<ExplorerViewMode>? _onViewModeChanged;
    private bool _micaEnabled;
    private StackPanel? _sourceTreeHost;
    private TextBox? _sourceFilterBox;
    private readonly Dictionary<string, (Button Button, Border Indicator, FontIcon Icon, TextBlock Label)> _topNavButtons = [];
    private string _selectedNavKey = "home";
    private StackPanel? _authActions;
    private TextBlock? _authErrorText;
    private Image? _qrImage;
    private TextBlock? _qrStatusText;
    private string? _lastQrLink;
    private int _qrRenderVersion;
    private bool _isClosing;
    private bool _pendingPostLoginNavigate;

    private TelegramService? _telegramService;
    private TelegramSourceTree? _sourceTree;
    private readonly HashSet<int> _expandedFolderIds = [];
    private readonly HashSet<long> _expandedForumChatIds = [];
    private readonly Dictionary<long, IReadOnlyList<TelegramForumTopic>> _forumTopicsCache = [];

    private TextBox? _settingsApiId;
    private PasswordBox? _settingsApiHash;
    private TextBlock? _settingsResult;
    private StackPanel? _cacheStatsHost;

    private readonly UISettings _uiSettings = new();
    private readonly Dictionary<string, SolidColorBrush> _brushes = [];
    private AppTheme _theme;
    private bool _darkTheme;
    private bool _showingSettings;
    private int _sortIndex;
    private ExplorerViewMode _viewMode;

    // Active workspace state
    private CancellationTokenSource? _workspaceCts;
    private (bool IsGlobal, TelegramChat? Chat, string? FolderName, TelegramForumTopic? Topic)? _activeWorkspace;
    private readonly List<TelegramMediaItem> _loadedItems = [];
    private readonly Dictionary<(long ChatId, long MessageId, int FileId), TelegramMediaItem> _selectedItems = [];
    private readonly Dictionary<(long ChatId, long MessageId, int FileId), BitmapImage> _miniThumbCache = [];
    private readonly Dictionary<int, string> _thumbFilePathCache = [];
    private Grid? _quickLookOverlay;
    private IReadOnlyList<TelegramMediaItem>? _quickLookItems;
    private CancellationTokenSource? _quickLookCts;
    private int _quickLookIndex = -1;

    private enum SortOption
    {
        DateDesc,
        DateAsc,
        NameAsc,
        NameDesc,
        SizeDesc,
        SizeAsc,
        KindAsc
    }

    private enum ExplorerViewMode
    {
        Table,
        List,
        Tiles,
        Grid
    }

    public MainWindow()
    {
        InitializeComponent();
        Title = "TExplorer — Проводник файлов Telegram";
        ExtendsContentIntoTitleBar = true;
        SetWindowSize(1380, 880);

        try
        {
            SystemBackdrop = new MicaBackdrop();
            _micaEnabled = true;
        }
        catch
        {
            // Fallback when Mica is unsupported on older Windows builds.
            _micaEnabled = false;
        }

        var viewPrefs = _vm.ReadViewPreferences();
        _sortIndex = Math.Clamp(viewPrefs.SortIndex, 0, (int)SortOption.KindAsc);
        _viewMode = Enum.IsDefined(typeof(ExplorerViewMode), viewPrefs.ViewModeIndex)
            ? (ExplorerViewMode)viewPrefs.ViewModeIndex
            : ExplorerViewMode.Table;
        ApplyTheme(_vm.Theme);
        Root.ActualThemeChanged += (_, _) => RefreshThemeColors();
        _uiSettings.ColorValuesChanged += OnSystemColorsChanged;
        Root.Background = _micaEnabled ? new SolidColorBrush(Colors.Transparent) : Brush("#F6F7FB");

        Root.KeyDown += OnRootKeyDown;
        AppWindow.Closing += OnAppWindowClosing;

        BuildShell();
#if DEBUG
        if (DemoTdClient.IsRequested)
        {
            ShowConnect();
            _pendingPostLoginNavigate = true;
            StartTelegramService(new TelegramCredentials(1, "demo"), null, new DemoTdClient(_vm.DataDirectory));
            return;
        }
#endif
        if (_vm.HasSavedCredentials())
            AutoConnectSavedCredentials();
        else
            ShowConnect();
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosing)
            return;

        args.Cancel = true;
        _isClosing = true;
        _uiSettings.ColorValuesChanged -= OnSystemColorsChanged;
        _workspaceCts?.Cancel();
        DisposeActiveMedia();

        try
        {
            if (_telegramService is not null)
            {
                UnsubscribeTelegramEvents(_telegramService);
                await _telegramService.DisposeAsync();
                _telegramService = null;
            }
        }
        catch
        {
            // Never block window closing if shutdown throws.
        }
        finally
        {
            Close();
        }
    }

    private void UnsubscribeTelegramEvents(TelegramService service)
    {
        service.StatusChanged -= SetTelegramStatus;
        service.ErrorOccurred -= ShowTelegramError;
        service.AuthorizationInputRequired -= ShowAuthorizationInput;
        service.QrCodeLinkUpdated -= ShowQrCode;
        service.SourcesUpdated -= OnSourcesUpdated;
    }

    private void ResetQrUiState()
    {
        _qrImage = null;
        _qrStatusText = null;
        _lastQrLink = null;
        Interlocked.Increment(ref _qrRenderVersion);
    }

    private void SetWindowSize(int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        AppWindow.GetFromWindowId(windowId).Resize(new SizeInt32(width, height));
    }

    private void AutoConnectSavedCredentials()
    {
        ShowConnect("Найдены сохранённые API-ключи (Windows DPAPI). Нажмите «Войти в Telegram» в настройках или подождите инициализации.");
        try
        {
            var creds = _vm.ReadCredentials();
            if (creds is not null)
                StartTelegramService(creds, null);
        }
        catch
        {
            ShowConnect("Не удалось расшифровать сохранённые API-ключи. Проверьте настройки подключения.");
        }
    }

    private void BuildShell()
    {
        if (_mainScroll is not null)
            _mainScroll.Content = null;

        Root.Children.Clear();
        Root.RowDefinitions.Clear();
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Dedicated native title bar drag region clear of Windows caption buttons
        var titleBar = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(16, 0, 144, 0)
        };
        titleBar.Children.Add(new TextBlock
        {
            Text = "TExplorer",
            FontSize = 12,
            Foreground = Brush("#697386"),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(titleBar, 0);
        Root.Children.Add(titleBar);
        SetTitleBar(titleBar);

        _layout.Children.Clear();
        _layout.ColumnDefinitions.Clear();
        _layout.RowDefinitions.Clear();

        Grid.SetRow(_layout, 1);
        Root.Children.Add(_layout);
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(286) });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left Sidebar (translucent when Mica is enabled)
        var sidebar = new Grid
        {
            Background = _micaEnabled ? ThemeBrush("SidebarBrush") : ThemeBrush("CardBrush"),
            BorderBrush = ThemeBrush("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 1, 0)
        };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var brand = BuildLogo(44);
        brand.Margin = new Thickness(22, 16, 18, 14);
        brand.HorizontalAlignment = HorizontalAlignment.Left;
        sidebar.Children.Add(brand);

        // Quick access + instant sidebar filter
        _topNavButtons.Clear();
        var topNav = new StackPanel { Spacing = 3, Margin = new Thickness(12, 0, 12, 8) };
        topNav.Children.Add(NavButton("home", "\uE80F", "Обзор", () => ShowConnect()));
        topNav.Children.Add(NavButton("global", "\uE721", "Глобальный поиск", () =>
        {
            if (_telegramService is not null && _telegramService.IsReady)
                _ = OpenGlobalSearchAsync();
            else
                ShowConnect("Подключите аккаунт Telegram для глобального поиска по всем чатам.");
        }));
        topNav.Children.Add(NavButton("saved", "\uE734", "Избранное", () =>
        {
            if (_telegramService?.SavedMessagesChatId is long savedId)
                _ = OpenChatWorkspaceAsync(new TelegramChat(savedId, "Избранное", ChatCategory.SavedMessages, true), null, null);
            else
                ShowConnect("Подключите аккаунт, чтобы открыть Избранное.");
        }));

        topNav.Children.Add(new Border { Height = 1, Background = ThemeBrush("BorderBrush"), Margin = new Thickness(8, 8, 8, 6) });

        _sourceFilterBox = new TextBox
        {
            PlaceholderText = "Фильтр папок и чатов…",
            FontSize = 13,
            MinHeight = 36,
            Padding = new Thickness(12, 8, 12, 8),
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 2)
        };
        _sourceFilterBox.TextChanged += (_, _) => RenderSourceTree();
        topNav.Children.Add(_sourceFilterBox);

        Grid.SetRow(topNav, 1);
        sidebar.Children.Add(topNav);

        // Scrollable source tree
        _sourceTreeHost = new StackPanel { Spacing = 2, Margin = new Thickness(12, 0, 12, 12) };
        var treeScroll = new ScrollViewer
        {
            Content = _sourceTreeHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(treeScroll, 2);
        sidebar.Children.Add(treeScroll);
        RenderSourceTree();

        // Sidebar footer
        var foot = new StackPanel
        {
            Margin = new Thickness(12, 10, 12, 16),
            Spacing = 6,
            BorderBrush = ThemeBrush("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 0)
        };
        foot.Children.Add(NavButton("settings", "\uE713", "Настройки и данные", ShowSettings));
        Grid.SetRow(foot, 3);
        sidebar.Children.Add(foot);
        ApplyActiveNavHighlight();

        Grid.SetColumn(sidebar, 0);
        _layout.Children.Add(sidebar);

        // Main Workspace
        var main = new Grid
        {
            BorderBrush = Brush("#E8EAF0"),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid { Margin = new Thickness(28, 14, 32, 10) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var heading = new StackPanel { Spacing = 2 };
        _pageTitle.Text = "Ваша медиатека";
        _pageTitle.FontSize = 24;
        _pageTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _pageSubtitle.Text = "Файлы и вложения из доступных чатов, каналов и форумов";
        _pageSubtitle.FontSize = 13;
        _pageSubtitle.Foreground = ThemeBrush("MutedBrush");
        heading.Children.Add(_pageTitle);
        heading.Children.Add(_pageSubtitle);
        top.Children.Add(heading);

        _status.Text = "Не подключено";
        _status.FontSize = 12;
        _status.Foreground = ThemeBrush("MutedBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.MaxWidth = 340;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(_status, 1);
        top.Children.Add(_status);
        main.Children.Add(top);

        _content.Spacing = 14;
        _content.Margin = new Thickness(28, 8, 32, 28);
        _mainScroll = new ScrollViewer
        {
            Content = _content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _workspaceHost.Margin = new Thickness(28, 8, 32, 8);
        _workspaceHost.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnWorkspacePointerWheelChanged), handledEventsToo: true);
        Grid.SetRow(_workspaceHost, 1);
        main.Children.Add(_workspaceHost);
        Grid.SetRow(_mainScroll, 1);
        main.Children.Add(_mainScroll);

        Grid.SetColumn(main, 1);
        _layout.Children.Add(main);
    }

    private void RenderSourceTree()
    {
        if (_sourceTreeHost is null)
            return;

        _sourceTreeHost.Children.Clear();
        if (_sourceTree is null)
        {
            _sourceTreeHost.Children.Add(new TextBlock
            {
                Text = "Источники появятся после входа в Telegram",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = Brush("#8992A3"),
                Margin = new Thickness(10, 6, 8, 0)
            });
            return;
        }

        var filter = _sourceFilterBox?.Text.Trim() ?? string.Empty;
        bool Matches(string title) =>
            string.IsNullOrEmpty(filter) || title.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        // 1. Telegram Chat Folders
        if (_sourceTree.Folders.Count > 0)
        {
            AddTreeSectionHeader("ПАПКИ TELEGRAM");
            foreach (var folder in _sourceTree.Folders)
            {
                var folderChats = folder.IncludedChatIds
                    .Select(id => _sourceTree.AllChatsById.TryGetValue(id, out var c) ? c : null)
                    .Where(c => c is not null)
                    .Cast<TelegramChat>()
                    .Where(c => Matches(folder.Title) || Matches(c.Title))
                    .ToList();

                if (!Matches(folder.Title) && folderChats.Count == 0)
                    continue;

                var isExpanded = _expandedFolderIds.Contains(folder.Id) || !string.IsNullOrEmpty(filter);
                var chevron = isExpanded ? "\uE70D" : "\uE76C";
                var folderBtn = TreeItemButton($"folder:{folder.Id}", "\uE8B7", $"{folder.Title} ({folderChats.Count})", 0, () =>
                {
                    if (!_expandedFolderIds.Remove(folder.Id))
                        _expandedFolderIds.Add(folder.Id);
                    RenderSourceTree();
                }, chevronGlyph: chevron);
                _sourceTreeHost.Children.Add(folderBtn);

                if (isExpanded)
                {
                    foreach (var chat in folderChats)
                        AddChatTreeNode(chat, folder.Title, indent: 16);
                }
            }
        }

        // 2. Channels
        var channels = _sourceTree.MainChats
            .Where(c => c.Category == ChatCategory.Channel && Matches(c.Title))
            .ToList();
        if (channels.Count > 0)
        {
            AddTreeSectionHeader($"КАНАЛЫ ({channels.Count})");
            foreach (var ch in channels)
                AddChatTreeNode(ch, null, indent: 0);
        }

        // 3. Groups & Forums
        var groups = _sourceTree.MainChats
            .Where(c => c.Category == ChatCategory.GroupOrForum && Matches(c.Title))
            .ToList();
        if (groups.Count > 0)
        {
            AddTreeSectionHeader($"ГРУППЫ И ФОРУМЫ ({groups.Count})");
            foreach (var grp in groups)
                AddChatTreeNode(grp, null, indent: 0);
        }

        // 4. Private & Bots
        var privates = _sourceTree.MainChats
            .Where(c => c.Category == ChatCategory.PrivateOrBot && Matches(c.Title))
            .ToList();
        if (privates.Count > 0)
        {
            AddTreeSectionHeader($"ЛИЧНЫЕ И БОТЫ ({privates.Count})");
            foreach (var p in privates)
                AddChatTreeNode(p, null, indent: 0);
        }

        // 5. Archive
        var archive = _sourceTree.ArchiveChats
            .Where(c => Matches(c.Title))
            .ToList();
        if (archive.Count > 0)
        {
            AddTreeSectionHeader($"АРХИВ ({archive.Count})");
            foreach (var arch in archive)
                AddChatTreeNode(arch, "Архив", indent: 0);
        }

        if (_sourceTreeHost.Children.Count == 0 && !string.IsNullOrEmpty(filter))
        {
            _sourceTreeHost.Children.Add(new TextBlock
            {
                Text = "По фильтру ничего не найдено",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = Brush("#8992A3"),
                Margin = new Thickness(10, 8, 8, 0)
            });
        }
    }

    private void AddTreeSectionHeader(string text)
    {
        _sourceTreeHost?.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("#8992A3"),
            Margin = new Thickness(10, 10, 0, 3)
        });
    }

    private void AddChatTreeNode(TelegramChat chat, string? folderName, int indent)
    {
        if (_sourceTreeHost is null)
            return;

        if (chat.IsForum)
        {
            var expanded = _expandedForumChatIds.Contains(chat.Id);
            var chevron = expanded ? "\uE70D" : "\uE76C";
            var btn = TreeItemButton($"chat:{chat.Id}", "\uE8F2", $"{chat.Title} [Форум]", indent, async () =>
            {
                if (_expandedForumChatIds.Remove(chat.Id))
                {
                    RenderSourceTree();
                    return;
                }

                _expandedForumChatIds.Add(chat.Id);
                if (!_forumTopicsCache.ContainsKey(chat.Id) && _telegramService is not null)
                {
                    _status.Text = $"Загружаем топики форума «{chat.Title}»…";
                    try
                    {
                        var topics = await _telegramService.GetForumTopicsAsync(chat.Id);
                        _forumTopicsCache[chat.Id] = topics;
                        _status.Text = $"Загружено топиков: {topics.Count}";
                    }
                    catch
                    {
                        _expandedForumChatIds.Remove(chat.Id);
                        _status.Text = $"Не удалось загрузить топики форума «{chat.Title}». Нажмите снова, чтобы повторить.";
                    }
                }
                RenderSourceTree();
                await OpenChatWorkspaceAsync(chat, folderName, null);
            }, chevronGlyph: chevron);
            _sourceTreeHost.Children.Add(btn);

            if (expanded && _forumTopicsCache.TryGetValue(chat.Id, out var topics))
            {
                foreach (var topic in topics)
                {
                    var topicBtn = TreeItemButton($"topic:{chat.Id}:{topic.ForumTopicId}", "\uE8BD", topic.Name, indent + 20, () =>
                        _ = OpenChatWorkspaceAsync(chat, folderName, topic));
                    _sourceTreeHost.Children.Add(topicBtn);
                }
            }
        }
        else
        {
            var iconGlyph = chat.Category switch
            {
                ChatCategory.SavedMessages => "\uE734",
                ChatCategory.Channel => "\uE789",
                ChatCategory.GroupOrForum => "\uE716",
                ChatCategory.Archive => "\uE8F1",
                _ => "\uE77B"
            };
            var navKey = chat.IsSavedMessages ? "saved" : $"chat:{chat.Id}";
            var btn = TreeItemButton(navKey, iconGlyph, chat.Title, indent, () =>
                _ = OpenChatWorkspaceAsync(chat, folderName, null));
            _sourceTreeHost.Children.Add(btn);
        }
    }

    private Button TreeItemButton(string navKey, string iconGlyph, string label, int leftIndent, Action action, string? chevronGlyph = null)
    {
        var isActive = string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal);
        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8 + leftIndent, 6, 8, 6),
            Background = isActive ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6)
        };

        var grid = new Grid { ColumnSpacing = 8, MinHeight = 20 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        if (chevronGlyph is not null)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var indicator = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            Background = ThemeBrush("AccentBrush"),
            Opacity = isActive ? 1 : 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(indicator);

        var col = 1;
        if (chevronGlyph is not null)
        {
            var chev = Icon(chevronGlyph, 10, ThemeBrush("SubtleTextBrush"));
            chev.Margin = new Thickness(0, 1, 0, 0);
            Grid.SetColumn(chev, col++);
            grid.Children.Add(chev);
        }

        var icon = Icon(iconGlyph, 14, isActive ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush"));
        icon.Margin = new Thickness(0, 1, 0, 0);
        Grid.SetColumn(icon, col++);
        grid.Children.Add(icon);

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 1),
            MaxWidth = Math.Max(100, 200 - leftIndent)
        };
        Grid.SetColumn(text, col);
        grid.Children.Add(text);

        b.Content = grid;
        b.PointerEntered += (_, _) =>
        {
            if (!string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal))
                b.Background = ThemeBrush("SubtleBrush");
        };
        b.PointerExited += (_, _) =>
        {
            b.Background = string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal)
                ? ThemeBrush("AccentSubtleBrush")
                : new SolidColorBrush(Colors.Transparent);
        };
        AutomationProperties.SetName(b, label);
        b.Click += (_, _) => action();
        return b;
    }

    private Button NavButton(string navKey, string iconGlyph, string label, Action action)
    {
        var isActive = string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal);
        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 8, 8, 8),
            Background = isActive ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6)
        };

        var grid = new Grid { ColumnSpacing = 10, MinHeight = 22 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var indicator = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(2),
            Background = ThemeBrush("AccentBrush"),
            Opacity = isActive ? 1 : 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(indicator);

        var icon = Icon(iconGlyph, 15, isActive ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush"));
        icon.Margin = new Thickness(0, 1, 0, 0);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 1)
        };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        b.Content = grid;
        b.PointerEntered += (_, _) =>
        {
            if (!string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal))
                b.Background = ThemeBrush("SubtleBrush");
        };
        b.PointerExited += (_, _) =>
        {
            b.Background = string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal)
                ? ThemeBrush("AccentSubtleBrush")
                : new SolidColorBrush(Colors.Transparent);
        };
        AutomationProperties.SetName(b, label);
        b.Click += (_, _) => action();
        _topNavButtons[navKey] = (b, indicator, icon, text);
        return b;
    }

    private void SetSelectedNav(string key)
    {
        if (string.Equals(_selectedNavKey, key, StringComparison.Ordinal))
            return;
        _selectedNavKey = key;
        ApplyActiveNavHighlight();
        RenderSourceTree();
    }

    private void ApplyActiveNavHighlight()
    {
        foreach (var (key, pair) in _topNavButtons)
        {
            var active = string.Equals(_selectedNavKey, key, StringComparison.Ordinal);
            pair.Button.Background = active ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent);
            pair.Indicator.Opacity = active ? 1 : 0;
            pair.Icon.Foreground = active ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush");
            pair.Label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    /// <summary>The app logo: a folder with a paper plane cut out of it, so it fits any theme and background.</summary>
    private FrameworkElement BuildLogo(double width)
    {
        const string folder = "M5,3 H17 A4,4 0 0 1 19.9,4.2 L23.5,8 H43 A5,5 0 0 1 48,13 V34 A5,5 0 0 1 43,39 H5 A5,5 0 0 1 0,34 V8 A5,5 0 0 1 5,3 Z";
        const string plane = "M16.906,7.224 c.1,-.002 .321,.023 .465,.14 a.506,.506 0 0 1 .171,.325 c.016,.093 .036,.306 .02,.472 -.18,1.898 -.962,6.502 -1.36,8.627 -.168,.9 -.499,1.201 -.82,1.23 -.696,.065 -1.225,-.46 -1.9,-.902 -1.056,-.693 -1.653,-1.124 -2.678,-1.8 -1.185,-.78 -.417,-1.21 .258,-1.91 .177,-.184 3.247,-2.977 3.307,-3.23 .007,-.032 .014,-.15 -.056,-.212 s-.174,-.041 -.249,-.024 c-.106,.024 -1.793,1.14 -5.061,3.345 -.48,.33 -.913,.49 -1.302,.48 -.428,-.008 -1.252,-.241 -1.865,-.44 -.752,-.245 -1.349,-.374 -1.297,-.789 .027,-.216 .325,-.437 .893,-.663 3.498,-1.524 5.83,-2.529 6.998,-3.014 3.332,-1.386 4.025,-1.627 4.476,-1.635 Z";
        static Geometry Parse(string data) =>
            (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data);

        var planeGeometry = Parse(plane);
        planeGeometry.Transform = new CompositeTransform { ScaleX = 1.8, ScaleY = 1.8, TranslateX = 3.4, TranslateY = 1 };
        var shape = new GeometryGroup { FillRule = FillRule.EvenOdd };
        shape.Children.Add(Parse(folder));
        shape.Children.Add(planeGeometry);

        var logo = new Viewbox
        {
            Width = width,
            Child = new Microsoft.UI.Xaml.Shapes.Path { Data = shape, Fill = ThemeBrush("AccentBrush"), Width = 48, Height = 42 }
        };
        AutomationProperties.SetName(logo, "TExplorer");
        return logo;
    }

    private static FontIcon Icon(string glyph, double size, Brush? foreground = null)
    {
        var icon = new FontIcon
        {
            FontFamily = IconFont,
            Glyph = glyph,
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (foreground is not null)
            icon.Foreground = foreground;
        return icon;
    }

    private static Style AccentButtonStyle => (Style)Application.Current.Resources["AccentButtonStyle"];

    /// <summary>
    /// Brushes are shared and recolored in place, so a theme or accent change keeps the open folder,
    /// the selection and running exports.
    /// </summary>
    private SolidColorBrush ThemeBrush(string key)
    {
        if (!_brushes.TryGetValue(key, out var brush))
            _brushes[key] = brush = new SolidColorBrush(ResolveColor(key));
        return brush;
    }

    private Windows.UI.Color ResolveColor(string key)
    {
        if (key[0] == '#')
            return ResolveHexColor(key);

        if (!_accessibility.HighContrast)
        {
            switch (key)
            {
                case "AccentBrush": return SystemAccent(255);
                case "AccentSubtleBrush": return SystemAccent(_darkTheme ? (byte)0x33 : (byte)0x1F);
                case "AccentStrongBgBrush": return SystemAccent(_darkTheme ? (byte)0x4D : (byte)0x33);
            }
        }

        var themeKey = _accessibility.HighContrast
            ? "HighContrast"
            : _darkTheme ? "Dark" : "Light";

        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out var brushObj) &&
            brushObj is SolidColorBrush brush)
        {
            return brush.Color;
        }

        return ResolveHexColor(key switch
        {
            "CanvasBrush" => "#F6F7FB",
            "SidebarBrush" => "#CCFFFFFF",
            "CardBrush" => "#FFFFFF",
            "CardHoverBrush" => "#F3F5FA",
            "SubtleBrush" => "#EEF1F7",
            "BorderBrush" => "#E5E8F0",
            "MutedBrush" => "#697386",
            "SecondaryBrush" => "#515B6D",
            "SubtleTextBrush" => "#8992A3",
            "WarningTextBrush" => "#8B5E18",
            "WarningBgBrush" => "#FFF5E4",
            "SuccessBrush" => "#1B7F4B",
            _ => "#FFFFFF"
        });
    }

    // Same shades WinUI uses for AccentFillColorDefault in each theme.
    private Windows.UI.Color SystemAccent(byte alpha)
    {
        var color = _uiSettings.GetColorValue(_darkTheme ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        color.A = alpha;
        return color;
    }

    private void ShowConnect(string? message = null)
    {
        _showingSettings = false;
        _activeWorkspace = null;
        ShowWorkspaceHost(false);
        SetSelectedNav("home");
        ResetQrUiState();
        _pageTitle.Text = "Ваша медиатека";
        _pageSubtitle.Text = "Облачный файловый менеджер поверх Telegram TDLib";
        _content.Children.Clear();

        var hero = new Border
        {
            Background = Brush("#EDEBFF"),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(26)
        };
        var heroGrid = new Grid();
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });

        var copy = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 680 };
        copy.Children.Add(new TextBlock
        {
            Text = "Все файлы Telegram — как в локальном Проводнике",
            FontSize = 23,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        copy.Children.Add(new TextBlock
        {
            Text = "Просматривайте вложения из Избранного, папок, каналов, групп и топиков форумов в табличном или плиточном виде, ищите по всем чатам сразу, экспортируйте пакетно и перетаскивайте файлы прямо в Проводник Windows.",
            FontSize = 14,
            Foreground = Brush("#515B6D"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21
        });

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var connect = new Button
        {
            Content = "Настройки подключения и вход",
            Style = AccentButtonStyle,
            Padding = new Thickness(16, 10, 16, 10)
        };
        connect.Click += (_, _) => ShowSettings();
        actionsRow.Children.Add(connect);

        if (_telegramService is not null && _telegramService.IsReady)
        {
            var globalBtn = new Button
            {
                Content = "Открыть глобальный поиск",
                Padding = new Thickness(16, 10, 16, 10)
            };
            globalBtn.Click += (_, _) => _ = OpenGlobalSearchAsync();
            actionsRow.Children.Add(globalBtn);
        }

        copy.Children.Add(actionsRow);
        heroGrid.Children.Add(copy);

        var icon = new Border
        {
            Width = 156,
            Height = 156,
            CornerRadius = new CornerRadius(32),
            Background = ThemeBrush("AccentStrongBgBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Icon("\uE8B7", 68, ThemeBrush("AccentBrush"))
        };
        Grid.SetColumn(icon, 1);
        heroGrid.Children.Add(icon);
        hero.Child = heroGrid;
        _content.Children.Add(hero);

        if (!string.IsNullOrWhiteSpace(message))
            AddNotice(message, "#FFF5E4");

        var featuresCard = Card();
        var fp = new StackPanel { Spacing = 10 };
        fp.Children.Add(new TextBlock { Text = "Возможности этой сборки (Stage 5)", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        fp.Children.Add(new TextBlock
        {
            Text = "• Дерево источников: Избранное, папки Telegram, каналы, группы, топики форумов и архив с мгновенным фильтром.\n" +
                   "• Серверный поиск вложений (searchChatMessages / searchMessages) с сортировкой по дате, имени, размеру и типу.\n" +
                   "• Табличный режим и сетка миниатюр, Quick Look предпросмотр (Esc, ←/→), контекстное меню правой кнопки.\n" +
                   "• Пакетный экспорт выбранных файлов в папку Windows и прямой Drag & Drop в Проводник.\n" +
                   "• Шифрование API-ключей и базы TDLib через Windows DPAPI + менеджер очистки локального кэша TDLib.",
            FontSize = 13,
            Foreground = Brush("#697386"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 22
        });
        featuresCard.Child = fp;
        _content.Children.Add(featuresCard);
    }

    private async Task OpenGlobalSearchAsync()
    {
        if (_telegramService is null)
            return;

        _showingSettings = false;
        _activeWorkspace = (true, null, null, null);
        SetSelectedNav("global");
        _workspaceCts?.Cancel();
        _workspaceCts = new CancellationTokenSource();
        var ct = _workspaceCts.Token;

        _pageTitle.Text = "Глобальный поиск по вложениям";
        _pageSubtitle.Text = "Поиск файлов, документов, медиа и аудио по всем доступным чатам Telegram";
        _content.Children.Clear();
        _loadedItems.Clear();
        _selectedItems.Clear();

        await RenderExplorerWorkspaceAsync(
            breadcrumbs: [("Источники", null), ("Глобальный поиск", null)],
            isGlobalSearch: true,
            chat: null,
            topic: null,
            ct: ct);
    }

    private async Task OpenChatWorkspaceAsync(TelegramChat chat, string? folderName, TelegramForumTopic? topic)
    {
        if (_telegramService is null)
            return;

        _showingSettings = false;
        _activeWorkspace = (false, chat, folderName, topic);
        SetSelectedNav(topic is not null
            ? $"topic:{chat.Id}:{topic.ForumTopicId}"
            : chat.IsSavedMessages ? "saved" : $"chat:{chat.Id}");
        _workspaceCts?.Cancel();
        _workspaceCts = new CancellationTokenSource();
        var ct = _workspaceCts.Token;

        _pageTitle.Text = topic is null ? chat.Title : $"{chat.Title} / {topic.Name}";
        _pageSubtitle.Text = topic is null
            ? "Вложения чата · индексация через TDLib searchChatMessages"
            : $"Топик форума (#{topic.ForumTopicId})";
        _content.Children.Clear();
        _loadedItems.Clear();
        _selectedItems.Clear();

        var crumbs = new List<(string Label, Action? Navigate)>
        {
            ("Источники", () => ShowConnect())
        };
        if (!string.IsNullOrWhiteSpace(folderName))
            crumbs.Add((folderName, null));

        crumbs.Add((chat.Title, topic is null ? null : () => _ = OpenChatWorkspaceAsync(chat, folderName, null)));
        if (topic is not null)
            crumbs.Add((topic.Name, null));

        await RenderExplorerWorkspaceAsync(
            breadcrumbs: crumbs,
            isGlobalSearch: false,
            chat: chat,
            topic: topic,
            ct: ct);
    }

    private async Task RenderExplorerWorkspaceAsync(
        IReadOnlyList<(string Label, Action? Navigate)> breadcrumbs,
        bool isGlobalSearch,
        TelegramChat? chat,
        TelegramForumTopic? topic,
        CancellationToken ct)
    {
        if (_telegramService is null)
            return;

        _workspaceHost.Children.Clear();
        _workspaceHost.RowDefinitions.Clear();
        ShowWorkspaceHost(true);

        void AddRow(FrameworkElement element, GridLength height)
        {
            Grid.SetRow(element, _workspaceHost.RowDefinitions.Count);
            _workspaceHost.RowDefinitions.Add(new RowDefinition { Height = height });
            _workspaceHost.Children.Add(element);
        }

        // 1. Breadcrumb bar
        var crumbBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (var i = 0; i < breadcrumbs.Count; i++)
        {
            if (i > 0)
                crumbBar.Children.Add(new TextBlock { Text = "›", Foreground = Brush("#8992A3"), VerticalAlignment = VerticalAlignment.Center });

            var (label, nav) = breadcrumbs[i];
            if (nav is not null)
            {
                var linkBtn = new Button
                {
                    Content = label,
                    Padding = new Thickness(6, 3, 6, 3),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Foreground = Brush("#5148D8"),
                    FontSize = 13
                };
                linkBtn.Click += (_, _) => nav();
                crumbBar.Children.Add(linkBtn);
            }
            else
            {
                crumbBar.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 3, 4, 3)
                });
            }
        }
        var crumbScroll = new ScrollViewer
        {
            Content = crumbBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        AddRow(crumbScroll, GridLength.Auto);

        // 2. Toolbar (Search, Type Filter, Sort, View Mode) — unified height & rounded corners
        const double toolbarHeight = 38;
        var toolbarCorner = new CornerRadius(4);
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = isGlobalSearch
                ? "Название файла или подпись (Enter или «Найти»)…"
                : "Поиск файлов в этом источнике (Enter или «Найти»)…",
            FontSize = 13,
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            CornerRadius = toolbarCorner,
            Padding = new Thickness(14, 9, 14, 9),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        toolbar.Children.Add(searchBox);

        var searchBtn = new Button
        {
            Content = IconLabel("\uE721", "Найти"),
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            CornerRadius = toolbarCorner,
            Padding = new Thickness(16, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(searchBtn, 1);
        toolbar.Children.Add(searchBtn);

        var typeFilter = new ComboBox
        {
            Width = 156,
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            CornerRadius = toolbarCorner,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            SelectedIndex = 0
        };
        foreach (var opt in new[] { "Все вложения", "Документы", "Фото и видео", "Аудио" })
            typeFilter.Items.Add(opt);
        Grid.SetColumn(typeFilter, 2);
        toolbar.Children.Add(typeFilter);

        var sortBox = new ComboBox
        {
            Width = 166,
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            CornerRadius = toolbarCorner,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            SelectedIndex = _sortIndex
        };
        foreach (var opt in new[]
        {
            "Сначала новые",
            "Сначала старые",
            "Имя (А → Я)",
            "Имя (Я → А)",
            "Размер (убыв.)",
            "Размер (возр.)",
            "Тип файла"
        })
            sortBox.Items.Add(opt);
        Grid.SetColumn(sortBox, 3);
        toolbar.Children.Add(sortBox);

        var viewModeBox = new ComboBox
        {
            Width = 168,
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            CornerRadius = toolbarCorner,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        viewModeBox.Items.Add(IconLabel("\uE8FD", "Таблица"));
        viewModeBox.Items.Add(IconLabel("\uE8A9", "Список"));
        viewModeBox.Items.Add(IconLabel("\uECA5", "Ярлыки"));
        viewModeBox.Items.Add(IconLabel("\uE80A", "Сетка"));
        viewModeBox.SelectedIndex = (int)_viewMode;
        Grid.SetColumn(viewModeBox, 4);
        toolbar.Children.Add(viewModeBox);
        AddRow(toolbar, GridLength.Auto);
        _searchBox = searchBox;

        // 3. Column headers, file list and empty state
        var headerHost = new Border { Padding = new Thickness(1, 0, 1, 0) };
        AddRow(headerHost, GridLength.Auto);

        var fileList = new FileListView(ThemeBrush) { IsKeyboardSuspended = () => _quickLookOverlay is not null };
        _fileList = fileList;
        var listHost = new Grid();
        listHost.Children.Add(fileList);
        var emptyText = new TextBlock
        {
            Foreground = ThemeBrush("MutedBrush"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 48, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        listHost.Children.Add(emptyText);
        AddRow(listHost, new GridLength(1, GridUnitType.Star));

        // 4. Status bar. Its height is constant, so selecting a file never moves the list under the pointer.
        var statusBar = new Grid { Height = 40, ColumnSpacing = 12, BorderBrush = ThemeBrush("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 0) };
        statusBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var selectionLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(selectionLabel, "SelectionSummary");
        statusBar.Children.Add(selectionLabel);
        var infoLine = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(infoLine, "StatusText");
        Grid.SetColumn(infoLine, 1);
        statusBar.Children.Add(infoLine);

        var statusButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var loadMoreBtn = new Button { Content = "Загрузить ещё", Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        var cancelExportBtn = new Button { Content = "Отменить экспорт", Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        var exportBtn = new Button { Content = "Экспортировать в папку…", Style = AccentButtonStyle, Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        statusButtons.Children.Add(loadMoreBtn);
        statusButtons.Children.Add(cancelExportBtn);
        statusButtons.Children.Add(exportBtn);
        Grid.SetColumn(statusButtons, 2);
        statusBar.Children.Add(statusButtons);
        AddRow(statusBar, GridLength.Auto);

        long nextFromMessageId = 0;
        var nextGlobalOffset = string.Empty;
        var hasMore = true;
        var isFetching = false;

        CheckBox? headerCheck = null;

        void UpdateSelection()
        {
            _selectedItems.Clear();
            foreach (var item in fileList.SelectedItems)
                _selectedItems[(item.ChatId, item.MessageId, item.FileId)] = item;

            var count = _selectedItems.Count;
            selectionLabel.Text = count == 0
                ? string.Empty
                : $"Выбрано: {count} · {FormatSize(_selectedItems.Values.Sum(x => Math.Max(0, x.Size)))}";
            exportBtn.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (headerCheck is not null)
                headerCheck.IsChecked = count == 0 ? false : count == fileList.Items.Count ? true : null;
        }

        List<TelegramMediaItem> GetSortedItems()
        {
            var sort = (SortOption)Math.Max(0, sortBox.SelectedIndex);
            IEnumerable<TelegramMediaItem> seq = _loadedItems;
            seq = sort switch
            {
                SortOption.DateAsc => seq.OrderBy(x => x.Date),
                SortOption.NameAsc => seq.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
                SortOption.NameDesc => seq.OrderByDescending(x => x.Name, StringComparer.CurrentCultureIgnoreCase),
                SortOption.SizeDesc => seq.OrderByDescending(x => x.Size),
                SortOption.SizeAsc => seq.OrderBy(x => x.Size),
                SortOption.KindAsc => seq.OrderBy(x => x.Kind, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(x => x.Date),
                _ => seq.OrderByDescending(x => x.Date)
            };
            return seq.ToList();
        }

        void RenderItems()
        {
            var sorted = GetSortedItems();
            RenderHeader();
            fileList.SetItems(sorted);
            emptyText.Text = isGlobalSearch && string.IsNullOrWhiteSpace(searchBox.Text)
                ? "Введите запрос выше или выберите тип файла для поиска вложений по всем чатам."
                : "По выбранным параметрам вложений не найдено.";
            emptyText.Visibility = sorted.Count == 0 && !isFetching ? Visibility.Visible : Visibility.Collapsed;
        }

        void RenderHeader()
        {
            headerCheck = null;
            headerHost.Child = null;
            headerHost.Visibility = _viewMode == ExplorerViewMode.Table ? Visibility.Visible : Visibility.Collapsed;
            if (_viewMode != ExplorerViewMode.Table)
                return;

            var currentSort = (SortOption)Math.Max(0, sortBox.SelectedIndex);
            void ToggleSort(SortOption asc, SortOption desc) => sortBox.SelectedIndex = (int)(currentSort == desc ? asc : desc);

            var header = TableGrid();
            header.Height = 32;
            headerCheck = CompactCheckBox(false, isThreeState: true);
            headerCheck.Margin = new Thickness(8, 0, 0, 0);
            ToolTipService.SetToolTip(headerCheck, "Выбрать все загруженные файлы (Ctrl+A)");
            AutomationProperties.SetName(headerCheck, "Выбрать все загруженные файлы");
            headerCheck.Click += (_, _) =>
            {
                if (fileList.SelectedCount == fileList.Items.Count)
                    fileList.ClearSelection();
                else
                    fileList.SelectAll();
            };
            header.Children.Add(headerCheck);

            void AddColumn(int column, string text, SortOption asc, SortOption desc, Action sort)
            {
                var glyph = currentSort == asc ? "\uE70E" : currentSort == desc ? "\uE70D" : null;
                var button = SortHeaderButton(text, glyph, sort);
                Grid.SetColumn(button, column);
                header.Children.Add(button);
            }

            AddColumn(1, isGlobalSearch ? "Имя файла / Чат" : "Имя файла", SortOption.NameAsc, SortOption.NameDesc, () => ToggleSort(SortOption.NameAsc, SortOption.NameDesc));
            AddColumn(2, "Тип", SortOption.KindAsc, SortOption.KindAsc, () => sortBox.SelectedIndex = (int)SortOption.KindAsc);
            AddColumn(3, "Размер", SortOption.SizeAsc, SortOption.SizeDesc, () => ToggleSort(SortOption.SizeAsc, SortOption.SizeDesc));
            AddColumn(4, "Дата", SortOption.DateAsc, SortOption.DateDesc, () => ToggleSort(SortOption.DateAsc, SortOption.DateDesc));
            headerHost.Child = header;
        }

        FileListAppearance AppearanceOf(ExplorerViewMode mode) => mode switch
        {
            ExplorerViewMode.List => new(265, 34, 4, VerticalAlignment.Center, BuildListItem),
            ExplorerViewMode.Tiles => new(280, 72, 6, VerticalAlignment.Center, BuildTile),
            ExplorerViewMode.Grid => new(180, 196, 8, VerticalAlignment.Top, BuildGridCard),
            _ => new(0, 44, 2, VerticalAlignment.Center, BuildTableRow)
        };

        TextBlock Muted(string text, double size = 12) => new()
        {
            Text = text,
            FontSize = size,
            Foreground = ThemeBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        FontIcon CachedBadge()
        {
            var badge = Icon("\uE73E", 12, ThemeBrush("SuccessBrush"));
            ToolTipService.SetToolTip(badge, "Файл уже скачан");
            return badge;
        }

        // Icon and name of a row: the part that can be dragged out of the window.
        Grid NameCell(TelegramMediaItem item, double iconSize, string? secondLine)
        {
            var cell = new Grid { ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Colors.Transparent) };
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cell.Children.Add(Icon(GetMediaGlyph(item.Kind), iconSize, ThemeBrush("AccentBrush")));

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrWhiteSpace(secondLine))
                text.Children.Add(Muted(secondLine.ReplaceLineEndings(" "), 11));
            Grid.SetColumn(text, 1);
            cell.Children.Add(text);

            if (item.IsDownloaded)
            {
                var badge = CachedBadge();
                Grid.SetColumn(badge, 2);
                cell.Children.Add(badge);
            }
            return MakeDraggable(cell, item);
        }

        T MakeDraggable<T>(T element, TelegramMediaItem item) where T : UIElement
        {
            element.CanDrag = true;
            element.DragStarting += async (_, args) =>
            {
                fileList.CancelGesture();
                await HandleOutboundDragStartingAsync(args, item, infoLine);
            };
            return element;
        }

        string SizeOrKind(TelegramMediaItem item) => item.Size > 0 ? FormatSize(item.Size) : item.Kind;

        UIElement BuildTableRow(TelegramMediaItem item)
        {
            var row = TableGrid();
            var name = NameCell(item, 18, isGlobalSearch
                ? $"Чат: {item.ChatTitle}" + (string.IsNullOrWhiteSpace(item.Caption) ? "" : $" · {item.Caption}")
                : item.Caption);
            var cells = new FrameworkElement[]
            {
                name,
                Muted($"{item.Kind} ({item.Extension})"),
                Muted(item.Size > 0 ? FormatSize(item.Size) : "—"),
                Muted(item.Date.LocalDateTime.ToString("dd.MM.yyyy HH:mm"))
            };
            for (var i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i + 1);
                row.Children.Add(cells[i]);
            }
            return row;
        }

        UIElement BuildListItem(TelegramMediaItem item)
        {
            var row = new Grid { Padding = new Thickness(36, 0, 8, 0) };
            row.Children.Add(NameCell(item, 15, null));
            ToolTipService.SetToolTip(row, $"{item.Name}\n{SizeOrKind(item)}" + (isGlobalSearch ? $"\nЧат: {item.ChatTitle}" : ""));
            return row;
        }

        UIElement BuildTile(TelegramMediaItem item)
        {
            var tile = new Grid { ColumnSpacing = 10, Padding = new Thickness(36, 8, 8, 8), Background = new SolidColorBrush(Colors.Transparent) };
            tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tile.Children.Add(new Border
            {
                Height = 52,
                CornerRadius = new CornerRadius(4),
                Background = ThemeBrush("SubtleBrush"),
                Child = BuildGridThumbnail(item, ct, iconSize: 22)
            });

            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(Muted(isGlobalSearch ? $"{item.ChatTitle} · {SizeOrKind(item)}" : $"{item.Extension} · {SizeOrKind(item)}", 11));
            Grid.SetColumn(text, 1);
            tile.Children.Add(text);
            ToolTipService.SetToolTip(tile, item.Name);
            return MakeDraggable(tile, item);
        }

        UIElement BuildGridCard(TelegramMediaItem item)
        {
            var card = new Grid { RowSpacing = 4, Padding = new Thickness(8), Background = new SolidColorBrush(Colors.Transparent) };
            card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            card.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = ThemeBrush("SubtleBrush"),
                Child = BuildGridThumbnail(item, ct)
            });
            var name = new TextBlock { Text = item.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(name, 1);
            card.Children.Add(name);
            var meta = Muted(isGlobalSearch ? $"{item.ChatTitle} · {SizeOrKind(item)}" : $"{SizeOrKind(item)} · {item.Date.LocalDateTime:dd.MM.yy}", 11);
            Grid.SetRow(meta, 2);
            card.Children.Add(meta);
            if (item.IsDownloaded)
            {
                var badge = CachedBadge();
                badge.HorizontalAlignment = HorizontalAlignment.Right;
                badge.VerticalAlignment = VerticalAlignment.Top;
                badge.Margin = new Thickness(6);
                card.Children.Add(badge);
            }
            ToolTipService.SetToolTip(card, item.Name);
            return MakeDraggable(card, item);
        }

        UIElement BuildGridThumbnail(TelegramMediaItem item, CancellationToken thumbCt, double iconSize = 34)
        {
            var key = (item.ChatId, item.MessageId, item.FileId);
            if (_miniThumbCache.TryGetValue(key, out var cachedBitmap) ||
                item.ThumbnailFileId > 0 && _thumbFilePathCache.ContainsKey(item.ThumbnailFileId) ||
                !string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
            {
                var img = new Image { Stretch = Stretch.UniformToFill };
                if (cachedBitmap is not null)
                    img.Source = cachedBitmap;
                _ = LoadThumbnailIntoImageAsync(item, img, thumbCt);
                return img;
            }

            return Icon(GetMediaGlyph(item.Kind), iconSize, ThemeBrush("SubtleTextBrush"));
        }

        MediaFilterKind GetSelectedFilter() => typeFilter.SelectedIndex switch
        {
            1 => MediaFilterKind.Documents,
            2 => MediaFilterKind.PhotosAndVideos,
            3 => MediaFilterKind.Audio,
            _ => MediaFilterKind.All
        };

        async Task FetchNextPageAsync(bool reset)
        {
            if (isFetching || _telegramService is null)
                return;

            if (reset)
            {
                _loadedItems.Clear();
                _selectedItems.Clear();
                nextFromMessageId = 0;
                nextGlobalOffset = string.Empty;
                hasMore = true;
                RenderItems();
                emptyText.Visibility = Visibility.Collapsed;
            }

            if (!hasMore)
                return;

            isFetching = true;
            loadMoreBtn.IsEnabled = false;
            infoLine.Text = isGlobalSearch
                ? "Выполняем глобальный поиск по чатам Telegram…"
                : "Загружаем вложения из TDLib…";

            try
            {
                TelegramMediaPage page;
                if (isGlobalSearch)
                {
                    page = await _telegramService.SearchGlobalMediaAsync(
                        nextGlobalOffset,
                        GetSelectedFilter(),
                        searchBox.Text.Trim(),
                        ct);
                    nextGlobalOffset = page.NextSearchOffset;
                }
                else if (chat is not null)
                {
                    page = await _telegramService.SearchChatMediaAsync(
                        chat.Id,
                        topic?.ForumTopicId ?? 0,
                        nextFromMessageId,
                        GetSelectedFilter(),
                        searchBox.Text.Trim(),
                        ct);
                    nextFromMessageId = page.NextFromMessageId;
                }
                else
                {
                    return;
                }

                hasMore = page.HasMore;
                foreach (var item in page.Items)
                {
                    if (!_loadedItems.Any(existing => existing.ChatId == item.ChatId && existing.MessageId == item.MessageId && existing.FileId == item.FileId))
                        _loadedItems.Add(item);
                }

                isFetching = false;
                infoLine.Text = _loadedItems.Count == 0
                    ? (hasMore
                        ? "На текущих страницах вложений не найдено. Нажмите «Загрузить ещё» или уточните фильтр."
                        : "Вложений по заданным условиям не найдено.")
                    : $"Найдено вложений: {_loadedItems.Count}{(hasMore ? " (прокрутите вниз для подгрузки)" : " (весь список загружен)")}.";
                RenderItems();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
            {
                infoLine.Text = ex.Message;
            }
            finally
            {
                isFetching = false;
                loadMoreBtn.IsEnabled = hasMore;
                loadMoreBtn.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // Wire controls
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
                _ = FetchNextPageAsync(reset: true);
        };
        searchBtn.Click += (_, _) => _ = FetchNextPageAsync(reset: true);
        typeFilter.SelectionChanged += (_, _) => _ = FetchNextPageAsync(reset: true);
        sortBox.SelectionChanged += (_, _) =>
        {
            _sortIndex = Math.Max(0, sortBox.SelectedIndex);
            _vm.SaveViewPreferences(_sortIndex, (int)_viewMode);
            RenderItems();
        };
        viewModeBox.SelectionChanged += (_, _) =>
        {
            var nextMode = Enum.IsDefined(typeof(ExplorerViewMode), viewModeBox.SelectedIndex)
                ? (ExplorerViewMode)viewModeBox.SelectedIndex
                : ExplorerViewMode.Table;
            if (nextMode == _viewMode)
                return;
            _viewMode = nextMode;
            _vm.SaveViewPreferences(_sortIndex, (int)_viewMode);
            _status.Text = $"Вид: {GetViewModeLabel(nextMode)}";
            RenderHeader();
            UpdateSelection();
            fileList.SetAppearance(AppearanceOf(nextMode));
        };

        fileList.SelectionChanged += UpdateSelection;
        fileList.PreviewRequested += index => _ = ShowQuickLookAsync(fileList.Items, index);
        fileList.OpenRequested += index => OpenItem(fileList.Items, index, infoLine);
        fileList.MenuRequested += (index, target, position) =>
            BuildItemContextFlyout(fileList.Items[index], fileList.Items, index, infoLine, isGlobalSearch).ShowAt(target, position);
        fileList.SetAppearance(AppearanceOf(_viewMode));

        CancellationTokenSource? batchExportCts = null;
        exportBtn.Click += async (_, _) =>
        {
            if (_selectedItems.Count == 0 || _telegramService is null)
                return;

            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
                return;

            batchExportCts?.Cancel();
            var localCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            batchExportCts = localCts;
            var exportToken = localCts.Token;

            exportBtn.IsEnabled = false;
            cancelExportBtn.Visibility = Visibility.Visible;
            var itemsToExport = _selectedItems.Values.ToList();
            var completedCount = 0;

            try
            {
                using var throttler = new SemaphoreSlim(3);
                var tasks = itemsToExport.Select(async item =>
                {
                    await throttler.WaitAsync(exportToken);
                    try
                    {
                        var cachedPath = await _telegramService.DownloadFileAsync(item.FileId, null, exportToken, priority: 20);
                        await CopyFileCollisionSafeAsync(cachedPath, folder.Path, SanitizeFileName(item.Name), exportToken);
                        var done = Interlocked.Increment(ref completedCount);
                        DispatcherQueue.TryEnqueue(() =>
                            infoLine.Text = $"Экспортировано {done} из {itemsToExport.Count} файлов в «{folder.Path}»…");
                    }
                    finally
                    {
                        throttler.Release();
                    }
                });

                await Task.WhenAll(tasks);
                infoLine.Text = $"Готово: экспортировано {completedCount} файлов в «{folder.Path}».";
            }
            catch (OperationCanceledException)
            {
                infoLine.Text = $"Пакетный экспорт отменён ({completedCount} из {itemsToExport.Count} сохранено).";
            }
            catch (InvalidOperationException ex)
            {
                infoLine.Text = $"Ошибка загрузки из TDLib ({completedCount} из {itemsToExport.Count} сохранено): {ex.Message}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                infoLine.Text = $"Ошибка записи в папку «{folder.Path}» ({completedCount} из {itemsToExport.Count} сохранено). Проверьте права доступа и свободное место.";
            }
            finally
            {
                if (ReferenceEquals(batchExportCts, localCts))
                    batchExportCts = null;
                localCts.Dispose();
                exportBtn.IsEnabled = true;
                cancelExportBtn.Visibility = Visibility.Collapsed;
            }
        };

        cancelExportBtn.Click += (_, _) => batchExportCts?.Cancel();
        loadMoreBtn.Click += (_, _) => _ = FetchNextPageAsync(reset: false);

        fileList.NearBottom += () =>
        {
            if (!isFetching && hasMore)
                _ = FetchNextPageAsync(reset: false);
        };
        _onViewModeChanged = nextMode => viewModeBox.SelectedIndex = (int)nextMode;
        _refreshWorkspace = () => _ = FetchNextPageAsync(reset: true);

        if (!isGlobalSearch)
            await FetchNextPageAsync(reset: true);
        else
            RenderItems();
    }

    private static Grid TableGrid()
    {
        var grid = new Grid { ColumnSpacing = 10 };
        foreach (var width in new[] { new GridLength(28), new GridLength(1, GridUnitType.Star), new GridLength(150), new GridLength(90), new GridLength(125) })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    /// <summary>Double click or Enter: media opens in the viewer, everything else in its Windows program.</summary>
    private void OpenItem(IReadOnlyList<TelegramMediaItem> items, int index, TextBlock status)
    {
        if (MediaTypeRules.Of(items[index].Kind, items[index].MimeType) != MediaType.None)
            _ = ShowQuickLookAsync(items, index);
        else
            _ = DownloadAndOpenAsync(items[index], status);
    }

    private void ShowWorkspaceHost(bool visible)
    {
        _workspaceHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (_mainScroll is not null)
            _mainScroll.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (visible)
            return;
        _workspaceHost.Children.Clear();
        _onViewModeChanged = null;
        _refreshWorkspace = null;
        _fileList = null;
        _searchBox = null;
    }

    private MenuFlyout BuildItemContextFlyout(
        TelegramMediaItem item,
        IReadOnlyList<TelegramMediaItem> currentList,
        int index,
        TextBlock statusLabel,
        bool isGlobalSearch)
    {
        var flyout = new MenuFlyout();

        var quickLookItem = new MenuFlyoutItem { Text = "Быстрый просмотр" };
        quickLookItem.Click += (_, _) => _ = ShowQuickLookAsync(currentList, index);
        flyout.Items.Add(quickLookItem);

        var openItem = new MenuFlyoutItem { Text = "Скачать и открыть" };
        openItem.Click += (_, _) => _ = DownloadAndOpenAsync(item, statusLabel);
        flyout.Items.Add(openItem);

        var saveAsItem = new MenuFlyoutItem { Text = "Сохранить как…" };
        saveAsItem.Click += (_, _) => _ = SaveFileAsAsync(item, statusLabel);
        flyout.Items.Add(saveAsItem);

        var revealItem = new MenuFlyoutItem { Text = "Открыть в Проводнике" };
        revealItem.Click += (_, _) => _ = RevealInExplorerAsync(item, statusLabel);
        flyout.Items.Add(revealItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var copyNameItem = new MenuFlyoutItem { Text = "Копировать имя файла" };
        copyNameItem.Click += (_, _) =>
        {
            var pkg = new DataPackage();
            pkg.SetText(item.Name);
            Clipboard.SetContent(pkg);
            statusLabel.Text = $"Имя «{item.Name}» скопировано в буфер обмена.";
        };
        flyout.Items.Add(copyNameItem);

        if (isGlobalSearch && _sourceTree is not null && _sourceTree.AllChatsById.TryGetValue(item.ChatId, out var sourceChat))
        {
            var jumpItem = new MenuFlyoutItem { Text = $"Перейти в чат «{sourceChat.Title}»" };
            jumpItem.Click += (_, _) => _ = OpenChatWorkspaceAsync(sourceChat, null, null);
            flyout.Items.Add(jumpItem);
        }

        return flyout;
    }

    private async Task HandleOutboundDragStartingAsync(DragStartingEventArgs args, TelegramMediaItem item, TextBlock statusLabel)
    {
        if (_telegramService is null)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        using var dragTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var progress = new Progress<TelegramDownloadProgress>(state =>
        {
            statusLabel.Text = state.TotalBytes > 0
                ? $"Подготовка «{item.Name}» для перетаскивания: {FormatSize(state.DownloadedBytes)} из {FormatSize(state.TotalBytes)}…"
                : $"Подготовка «{item.Name}» для перетаскивания: {FormatSize(state.DownloadedBytes)}…";
        });

        try
        {
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            statusLabel.Text = $"Подготовка файла «{item.Name}» для перетаскивания…";
            var localPath = await _telegramService.DownloadFileAsync(item.FileId, progress, dragTimeout.Token, priority: 24);
            var storageFile = await StorageFile.GetFileFromPathAsync(localPath);
            args.Data.SetStorageItems([storageFile], readOnly: true);
            statusLabel.Text = $"Файл «{item.Name}» передан в перетаскивание Windows.";
        }
        catch (OperationCanceledException)
        {
            args.Cancel = true;
            statusLabel.Text = $"Превышено время ожидания загрузки «{item.Name}» для перетаскивания.";
        }
        catch
        {
            args.Cancel = true;
            statusLabel.Text = $"Не удалось подготовить «{item.Name}» для перетаскивания.";
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static CheckBox CompactCheckBox(bool? isChecked, bool isThreeState = false) => new()
    {
        MinWidth = 22,
        Width = 22,
        MinHeight = 22,
        Height = 22,
        Padding = new Thickness(0),
        Margin = new Thickness(0),
        IsThreeState = isThreeState,
        IsChecked = isChecked,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static string GetViewModeLabel(ExplorerViewMode mode) => mode switch
    {
        ExplorerViewMode.List => "Список",
        ExplorerViewMode.Tiles => "Ярлыки",
        ExplorerViewMode.Grid => "Сетка",
        _ => "Таблица"
    };

    private static readonly ExplorerViewMode[] ViewModeZoomOrder =
    [
        ExplorerViewMode.List,
        ExplorerViewMode.Table,
        ExplorerViewMode.Tiles,
        ExplorerViewMode.Grid
    ];

    private void OnWorkspacePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_showingSettings || _quickLookOverlay is not null || _onViewModeChanged is null)
            return;

        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        if (!ctrlDown)
            return;

        var delta = e.GetCurrentPoint(_workspaceHost).Properties.MouseWheelDelta;
        if (delta == 0)
            return;

        e.Handled = true;
        var currentIdx = Array.IndexOf(ViewModeZoomOrder, _viewMode);
        if (currentIdx < 0)
            currentIdx = 1;

        var nextIdx = Math.Clamp(currentIdx + (delta > 0 ? 1 : -1), 0, ViewModeZoomOrder.Length - 1);
        if (nextIdx == currentIdx)
            return;

        _onViewModeChanged.Invoke(ViewModeZoomOrder[nextIdx]);
    }

    private static StackPanel IconLabel(string glyph, string label) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 7,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new FontIcon
            {
                FontFamily = IconFont,
                Glyph = glyph,
                FontSize = 14,
                Margin = new Thickness(0, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            },
            new TextBlock
            {
                Text = label,
                Margin = new Thickness(0, 0, 0, 1),
                VerticalAlignment = VerticalAlignment.Center
            }
        }
    };

    private static string GetMediaGlyph(string kind) => kind switch
    {
        "Изображение" => "\uEB9F",
        "Видео" or "Видеокружок" => "\uE714",
        "Аудио" or "Голосовое" => "\uE8D6",
        "Анимация" => "\uE8B9",
        _ => "\uE8A5"
    };

    private Button SortHeaderButton(string text, string? sortGlyph, Action onClick)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = sortGlyph is not null ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (sortGlyph is not null)
            panel.Children.Add(Icon(sortGlyph, 10, ThemeBrush("AccentBrush")));

        var btn = new Button
        {
            Content = panel,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private async Task LoadThumbnailIntoImageAsync(TelegramMediaItem item, Image target, CancellationToken ct)
    {
        var key = (item.ChatId, item.MessageId, item.FileId);
        if (!_miniThumbCache.ContainsKey(key) && !string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(item.MiniThumbnailBase64);
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                if (_miniThumbCache.Count >= 500)
                    _miniThumbCache.Clear();
                _miniThumbCache[key] = bitmap;
                if (!ct.IsCancellationRequested)
                    target.Source = bitmap;
            }
            catch
            {
            }
        }

        if (item.ThumbnailFileId <= 0 || _telegramService is null || ct.IsCancellationRequested)
            return;

        try
        {
            if (!_thumbFilePathCache.TryGetValue(item.ThumbnailFileId, out var thumbPath) || !File.Exists(thumbPath))
            {
                thumbPath = await _telegramService.DownloadFileAsync(item.ThumbnailFileId, null, ct, priority: 8);
                _thumbFilePathCache[item.ThumbnailFileId] = thumbPath;
            }

            if (!ct.IsCancellationRequested && File.Exists(thumbPath))
            {
                target.Source = new BitmapImage(new Uri(thumbPath));
            }
        }
        catch
        {
            // Keep cached mini-thumbnail on transient download failure.
        }
    }

    private sealed class ExplorerRowHolder
    {
        public TelegramMediaItem? Item;
        public IReadOnlyList<TelegramMediaItem>? List;
        public int Index = -1;
    }

    private sealed class DelegateElementFactory(
        Func<UIElement> create,
        Action<UIElement, object> bind) : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var element = create();
            if (args.Data is not null)
                bind(element, args.Data);
            return element;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is Border border && border.Tag is ExplorerRowHolder holder)
            {
                holder.Item = null;
                holder.List = null;
                holder.Index = -1;
            }
        }
    }

    private async Task LoadFullResPreviewAsync(
        TelegramService service,
        int fileId,
        Grid previewHost,
        StackPanel loadingOverlay,
        ProgressRing loadingRing,
        TextBlock loadingText,
        Grid overlay,
        CancellationToken ct)
    {
        try
        {
            var path = await service.DownloadFileAsync(fileId, null, ct, priority: 24);
            if (!ReferenceEquals(_quickLookOverlay, overlay) || ct.IsCancellationRequested)
                return;

            var image = new Image
            {
                Source = new BitmapImage(new Uri(path)),
                Stretch = Stretch.Uniform
            };
            image.ImageFailed += (_, _) =>
            {
                if (!ReferenceEquals(_quickLookOverlay, overlay))
                    return;
                loadingOverlay.Visibility = Visibility.Visible;
                loadingRing.IsActive = false;
                loadingRing.Visibility = Visibility.Collapsed;
                loadingText.Text = "Не удалось декодировать изображение (неподдерживаемый или повреждённый формат).";
            };
            previewHost.Children.Clear();
            previewHost.Children.Add(image);
            loadingOverlay.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (ReferenceEquals(_quickLookOverlay, overlay))
            {
                loadingOverlay.Visibility = Visibility.Visible;
                loadingRing.IsActive = false;
                loadingRing.Visibility = Visibility.Collapsed;
                loadingText.Text = "Не удалось загрузить предпросмотр изображения.";
            }
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_quickLookOverlay is null)
        {
            if (e.Key == VirtualKey.F5 && _refreshWorkspace is not null)
            {
                _refreshWorkspace();
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.F && _searchBox is not null &&
                     InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
            {
                _searchBox.Focus(FocusState.Keyboard);
                _searchBox.SelectAll();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            CloseQuickLook();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Left)
        {
            var prev = GetNextPlaylistIndex(-1);
            if (prev >= 0 && _activePlaylist.Count > 0)
            {
                _ = ShowQuickLookAsync(_activePlaylist, prev, keepTypedPlaylist: true);
                e.Handled = true;
            }
        }
        else if (e.Key == VirtualKey.Right)
        {
            var next = GetNextPlaylistIndex(1);
            if (next >= 0 && _activePlaylist.Count > 0)
            {
                _ = ShowQuickLookAsync(_activePlaylist, next, keepTypedPlaylist: true);
                e.Handled = true;
            }
        }
    }

    private StackPanel MetaRow(string label, string value)
    {
        var sp = new StackPanel { Spacing = 1 };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Brush("#8992A3") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        return sp;
    }

    private TextBlock HeaderText(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = Brush("#697386")
    };

    private async Task DownloadAndOpenAsync(TelegramMediaItem item, TextBlock status)
    {
        if (_telegramService is null)
            return;

        status.Text = $"Скачиваем «{item.Name}»…";
        var progress = new Progress<TelegramDownloadProgress>(state =>
        {
            status.Text = state.TotalBytes > 0
                ? $"Скачано {FormatSize(state.DownloadedBytes)} из {FormatSize(state.TotalBytes)}…"
                : $"Скачано {FormatSize(state.DownloadedBytes)}…";
        });

        try
        {
            var path = await _telegramService.DownloadFileAsync(item.FileId, progress, CancellationToken.None);
            var file = await StorageFile.GetFileFromPathAsync(path);
            var opened = await Launcher.LaunchFileAsync(file);
            status.Text = opened
                ? $"Файл «{item.Name}» открыт."
                : "Windows не смогла открыть этот тип файла.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            status.Text = "Не удалось скачать или открыть файл.";
        }
    }

    private async Task SaveFileAsAsync(TelegramMediaItem item, TextBlock status)
    {
        if (_telegramService is null)
            return;

        try
        {
            var safeName = SanitizeFileName(item.Name);
            var picker = new FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(safeName)
            };
            var ext = Path.GetExtension(safeName);
            if (string.IsNullOrWhiteSpace(ext))
                ext = ".bin";
            picker.FileTypeChoices.Add("Файл", [ext]);
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var targetFile = await picker.PickSaveFileAsync();
            if (targetFile is null)
                return;

            status.Text = $"Скачиваем «{item.Name}» для сохранения…";
            var progress = new Progress<TelegramDownloadProgress>(state =>
            {
                status.Text = state.TotalBytes > 0
                    ? $"Скачиваем «{item.Name}»: {FormatSize(state.DownloadedBytes)} из {FormatSize(state.TotalBytes)}…"
                    : $"Скачиваем «{item.Name}»: {FormatSize(state.DownloadedBytes)}…";
            });
            var cachedPath = await _telegramService.DownloadFileAsync(item.FileId, progress, CancellationToken.None);
            var destPath = targetFile.Path;
            await Task.Run(() => File.Copy(cachedPath, destPath, overwrite: true));
            status.Text = $"Сохранено: {destPath}";
        }
        catch (InvalidOperationException ex)
        {
            status.Text = $"Не удалось скачать файл: {ex.Message}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            status.Text = "Не удалось сохранить файл. Проверьте права доступа и свободное место.";
        }
        catch
        {
            status.Text = "Не удалось сохранить файл.";
        }
    }

    private async Task RevealInExplorerAsync(TelegramMediaItem item, TextBlock status)
    {
        if (_telegramService is null)
            return;

        try
        {
            status.Text = $"Загружаем «{item.Name}» в локальный кэш…";
            var cachedPath = await _telegramService.DownloadFileAsync(item.FileId, null, CancellationToken.None);
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{cachedPath}\"") { UseShellExecute = true });
            status.Text = $"Файл «{item.Name}» показан в Проводнике.";
        }
        catch
        {
            status.Text = "Не удалось открыть расположение файла в Проводнике.";
        }
    }

    private void ShowSettings()
    {
        _showingSettings = true;
        ShowWorkspaceHost(false);
        SetSelectedNav("settings");
        ResetQrUiState();
        _content.Children.Clear();
        _pageTitle.Text = "Настройки и данные";
        _pageSubtitle.Text = "Авторизация Telegram, тема оформления и управление кэшем TDLib";

        var card = Card();
        var panel = new StackPanel { Spacing = 14, MaxWidth = 780 };
        panel.Children.Add(new TextBlock { Text = "Подключение Telegram", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

        var theme = new ComboBox { Header = "Тема", Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var option in new[] { "Как в системе", "Светлая", "Тёмная" })
            theme.Items.Add(option);
        theme.SelectedIndex = (int)_theme;
        var resultThemeError = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#8B5E18"), FontSize = 12 };
        theme.SelectionChanged += (_, _) =>
        {
            if (SetTheme((AppTheme)theme.SelectedIndex))
            {
                resultThemeError.Text = string.Empty;
                return;
            }
            theme.SelectedIndex = (int)_theme;
            resultThemeError.Text = "Не удалось сохранить настройку темы.";
        };
        panel.Children.Add(theme);
        panel.Children.Add(resultThemeError);

        panel.Children.Add(new TextBlock
        {
            Text = "Укажите api_id и api_hash, созданные на my.telegram.org → API development tools. Ключи шифруются через Windows DPAPI.",
            FontSize = 13,
            Foreground = Brush("#697386"),
            TextWrapping = TextWrapping.Wrap
        });

        var apiId = new TextBox { Header = "api_id", PlaceholderText = "Числовой ID приложения", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
        var apiHash = new PasswordBox { Header = "api_hash", PlaceholderText = "Секрет приложения", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(apiId);
        panel.Children.Add(apiHash);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var save = new Button
        {
            Content = "Сохранить ключи (DPAPI)",
            Padding = new Thickness(14, 9, 14, 9)
        };
        var connect = new Button
        {
            Content = "Войти в Telegram",
            Style = AccentButtonStyle,
            Padding = new Thickness(16, 9, 16, 9)
        };
        btnRow.Children.Add(save);
        btnRow.Children.Add(connect);
        panel.Children.Add(btnRow);

        var result = new TextBlock
        {
            Text = _vm.HasSavedCredentials()
                ? "Найдены сохранённые API-ключи (Windows DPAPI). Оставьте поля пустыми для входа с ними или введите новые значения для замены."
                : string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("#697386"),
            FontSize = 12
        };
        save.Click += (_, _) =>
        {
            if (!int.TryParse(apiId.Text, out var id) || id <= 0 || string.IsNullOrWhiteSpace(apiHash.Password))
            {
                result.Text = "Введите числовой api_id и api_hash.";
                return;
            }
            try
            {
                _vm.SaveCredentials(id, apiHash.Password);
                apiHash.Password = string.Empty;
                result.Text = "API-ключи сохранены с защитой Windows DPAPI.";
            }
            catch
            {
                result.Text = "Не удалось сохранить настройки. Проверьте доступ к %LOCALAPPDATA%\\TExplorer.";
            }
        };
        connect.Click += async (_, _) => await ConnectTelegramAsync(apiId, apiHash, result);
        panel.Children.Add(result);

        _authActions = new StackPanel { Spacing = 10 };
        panel.Children.Add(_authActions);
        _authErrorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#8B5E18"), FontSize = 12 };
        panel.Children.Add(_authErrorText);
        _settingsApiId = apiId;
        _settingsApiHash = apiHash;
        _settingsResult = result;

        // TDLib Cache Manager Card (Stage 5)
        panel.Children.Add(new Border { Height = 1, Background = Brush("#E8EAF0"), Margin = new Thickness(0, 6, 0, 2) });
        panel.Children.Add(new TextBlock { Text = "Кэш файлов TDLib", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Скачанные для просмотра или перетаскивания файлы кэшируются в %LOCALAPPDATA%\\TExplorer\\tdlib\\files. Очистка кэша не удаляет сообщения из Telegram и не завершает сессию.",
            FontSize = 12,
            Foreground = Brush("#697386"),
            TextWrapping = TextWrapping.Wrap
        });

        _cacheStatsHost = new StackPanel { Spacing = 6 };
        panel.Children.Add(_cacheStatsHost);

        var cacheBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var refreshCacheBtn = new Button { Content = "Обновить статистику кэша", Padding = new Thickness(14, 8, 14, 8) };
        var cleanCacheBtn = new Button { Content = "Очистить кэш файлов TDLib", Padding = new Thickness(14, 8, 14, 8) };
        refreshCacheBtn.Click += async (_, _) => await RefreshCacheStatsUiAsync(clean: false);
        cleanCacheBtn.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                Title = "Очистить кэш файлов TDLib?",
                Content = "Локальные кэшированные копии файлов будут удалены с диска (с защитой 60 сек для активных файлов). Облачные файлы в Telegram и ваша сессия останутся нетронутыми.",
                PrimaryButtonText = "Очистить",
                CloseButtonText = "Отмена",
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await RefreshCacheStatsUiAsync(clean: true);
        };
        cacheBtns.Children.Add(refreshCacheBtn);
        cacheBtns.Children.Add(cleanCacheBtn);
        panel.Children.Add(cacheBtns);

        if (_telegramService is not null && _telegramService.IsReady)
            _ = RefreshCacheStatsUiAsync(clean: false);
        else
            _cacheStatsHost.Children.Add(new TextBlock { Text = "Подключите аккаунт Telegram, чтобы просмотреть статистику дискового кэша.", FontSize = 12, Foreground = Brush("#8992A3") });

        // Delete all local data
        panel.Children.Add(new Border { Height = 1, Background = Brush("#E8EAF0"), Margin = new Thickness(0, 6, 0, 2) });
        panel.Children.Add(new TextBlock { Text = "Локальные данные и выход", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var delete = new Button { Content = "Удалить сохранённые ключи, сессию и локальные данные", Padding = new Thickness(14, 9, 14, 9) };
        delete.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                Title = "Удалить локальные данные?",
                Content = "API-ключи, зашифрованная база TDLib и кэш будут удалены с этого ПК.",
                PrimaryButtonText = "Удалить",
                CloseButtonText = "Отмена",
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                try
                {
                    _workspaceCts?.Cancel();
                    DisposeActiveMedia();
                    if (_telegramService is not null)
                    {
                        UnsubscribeTelegramEvents(_telegramService);
                        await _telegramService.DisposeAsync();
                        _telegramService = null;
                    }
                    _sourceTree = null;
                    _loadedItems.Clear();
                    _selectedItems.Clear();
                    _miniThumbCache.Clear();
                    _thumbFilePathCache.Clear();
                    _forumTopicsCache.Clear();
                    _expandedFolderIds.Clear();
                    _expandedForumChatIds.Clear();
                    _pendingPostLoginNavigate = false;
                    RenderSourceTree();
                    _authActions?.Children.Clear();
                    if (_authErrorText is not null) _authErrorText.Text = string.Empty;
                    ResetQrUiState();
                    _vm.DeleteLocalData();
                    _status.Text = "Не подключено";
                    result.Text = "Все локальные данные TExplorer удалены.";
                }
                catch
                {
                    result.Text = "Не удалось удалить локальные данные.";
                }
            }
        };
        panel.Children.Add(delete);

        card.Child = panel;
        _content.Children.Add(card);
    }

    private async Task RefreshCacheStatsUiAsync(bool clean)
    {
        if (_cacheStatsHost is null)
            return;

        if (_telegramService is null || !_telegramService.IsReady)
        {
            _cacheStatsHost.Children.Clear();
            _cacheStatsHost.Children.Add(new TextBlock { Text = "Сначала войдите в Telegram.", FontSize = 12, Foreground = Brush("#8B5E18") });
            return;
        }

        _cacheStatsHost.Children.Clear();
        _cacheStatsHost.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new ProgressRing { IsActive = true, Width = 16, Height = 16 },
                new TextBlock
                {
                    Text = clean ? "Очищаем кэш файлов TDLib…" : "Подсчитываем размер кэша TDLib…",
                    FontSize = 12,
                    Foreground = ThemeBrush("MutedBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        });

        try
        {
            var stats = clean
                ? await _telegramService.OptimizeStorageAsync()
                : await _telegramService.GetStorageStatisticsAsync();
            if (clean)
                _thumbFilePathCache.Clear();

            _cacheStatsHost.Children.Clear();
            _cacheStatsHost.Children.Add(new TextBlock
            {
                Text = $"Занято на диске: {FormatSize(stats.TotalSizeBytes)} · Файлов в кэше: {stats.TotalFileCount}",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });

            foreach (var chatStat in stats.TopChats.Take(6))
            {
                _cacheStatsHost.Children.Add(new TextBlock
                {
                    Text = $"• {chatStat.ChatTitle}: {FormatSize(chatStat.SizeBytes)} ({chatStat.FileCount} файлов)",
                    FontSize = 12,
                    Foreground = Brush("#697386")
                });
            }
        }
        catch
        {
            _cacheStatsHost.Children.Clear();
            _cacheStatsHost.Children.Add(new TextBlock
            {
                Text = "Не удалось получить или очистить статистику хранилища TDLib.",
                FontSize = 12,
                Foreground = Brush("#8B5E18")
            });
        }
    }

    private async Task ConnectTelegramAsync(TextBox apiIdInput, PasswordBox apiHashInput, TextBlock result)
    {
        TelegramCredentials? credentials;
        try
        {
            var apiIdText = apiIdInput.Text;
            var apiHashText = apiHashInput.Password;
            if (!string.IsNullOrWhiteSpace(apiHashText))
            {
                if (!int.TryParse(apiIdText, out var id) || id <= 0)
                {
                    result.Text = "Введите корректный числовой api_id и api_hash.";
                    return;
                }
                _vm.SaveCredentials(id, apiHashText);
                apiHashInput.Password = string.Empty;
            }
            credentials = _vm.ReadCredentials();
        }
        catch
        {
            result.Text = "Не удалось прочитать или сохранить защищённые API-настройки.";
            return;
        }

        if (credentials is null)
        {
            result.Text = "Сначала укажите api_id и api_hash.";
            return;
        }

        if (_telegramService is not null)
        {
            UnsubscribeTelegramEvents(_telegramService);
            await _telegramService.DisposeAsync();
            _telegramService = null;
        }

        StartTelegramService(credentials, result);
    }

    private void StartTelegramService(TelegramCredentials credentials, TextBlock? result, ITdClient? client = null)
    {
        try
        {
            ResetQrUiState();
            _telegramService = new TelegramService(_vm, credentials, client);
            _telegramService.StatusChanged += SetTelegramStatus;
            _telegramService.ErrorOccurred += ShowTelegramError;
            _telegramService.AuthorizationInputRequired += ShowAuthorizationInput;
            _telegramService.QrCodeLinkUpdated += ShowQrCode;
            _telegramService.SourcesUpdated += OnSourcesUpdated;
            _authActions?.Children.Clear();
            if (_authErrorText is not null)
                _authErrorText.Text = string.Empty;
            if (result is not null)
                result.Text = "Подключаем TDLib…";
            _telegramService.Start();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            if (result is not null)
                result.Text = ex.Message;
            else
                _status.Text = "Ошибка загрузки TDLib (tdjson.dll)";
        }
    }

    private void OnSourcesUpdated(TelegramSourceTree tree) => DispatcherQueue.TryEnqueue(() =>
    {
        _sourceTree = tree;
        RenderSourceTree();
        _authActions?.Children.Clear();
        if (_authErrorText is not null)
            _authErrorText.Text = string.Empty;
        ResetQrUiState();

        if (_settingsResult is not null)
            _settingsResult.Text = $"Подключено! Загружено чатов: {tree.MainChats.Count}, папок: {tree.Folders.Count}.";

        if (_pendingPostLoginNavigate && _telegramService?.SavedMessagesChatId is long savedId)
        {
            _pendingPostLoginNavigate = false;
            _ = OpenChatWorkspaceAsync(new TelegramChat(savedId, "Избранное", ChatCategory.SavedMessages, true), null, null);
        }
    });

    private void SetTelegramStatus(string text) => DispatcherQueue.TryEnqueue(() => _status.Text = text);

    private void ShowTelegramError(string text) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_showingSettings && _authErrorText is not null && _telegramService is { IsReady: false })
            _authErrorText.Text = text;
        else
            _status.Text = text;
    });

    private void ShowAuthorizationInput(string state) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_showingSettings)
            ShowSettings();

        if (_authActions is null || _telegramService is null)
            return;

        ResetQrUiState();
        _authActions.Children.Clear();
        if (_authErrorText is not null)
            _authErrorText.Text = string.Empty;
        _pendingPostLoginNavigate = true;

        if (state == "registration")
        {
            _authActions.Children.Add(new TextBlock
            {
                Text = "Telegram запросил регистрацию нового аккаунта. Зарегистрируйте аккаунт в официальном клиенте Telegram и повторите вход.",
                Foreground = Brush("#8B5E18"),
                TextWrapping = TextWrapping.Wrap
            });
            var resetBtn = new Button { Content = "Вернуться к входу", Padding = new Thickness(14, 8, 14, 8) };
            resetBtn.Click += async (_, _) => await ResetAuthorizationToPhoneAsync();
            _authActions.Children.Add(resetBtn);
            return;
        }

        Control inputControl;
        Func<Task> submit;
        if (state == "phone")
        {
            var input = new TextBox { Header = "Номер телефона с кодом страны", PlaceholderText = "+<код страны>…", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
            inputControl = input;
            submit = () => _telegramService.SubmitPhoneAsync(input.Text);
            _authActions.Children.Add(input);
        }
        else if (state == "code")
        {
            var input = new TextBox { Header = "Код подтверждения Telegram", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
            inputControl = input;
            submit = () => _telegramService.SubmitCodeAsync(input.Text);
            _authActions.Children.Add(input);
        }
        else if (state == "password")
        {
            var hint = _telegramService.LastPasswordHint;
            var header = string.IsNullOrWhiteSpace(hint)
                ? "Пароль двухэтапной проверки (2FA)"
                : $"Пароль двухэтапной проверки (подсказка: {hint})";
            var input = new PasswordBox { Header = header, Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
            inputControl = input;
            submit = () => _telegramService.SubmitPasswordAsync(input.Password);
            _authActions.Children.Add(input);
        }
        else if (state == "email")
        {
            var input = new TextBox { Header = "Адрес электронной почты", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
            inputControl = input;
            submit = () => _telegramService.SubmitEmailAsync(input.Text);
            _authActions.Children.Add(input);
        }
        else
        {
            var input = new TextBox { Header = "Код из письма", Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
            inputControl = input;
            submit = () => _telegramService.SubmitEmailCodeAsync(input.Text);
            _authActions.Children.Add(input);
        }

        var button = new Button
        {
            Content = "Продолжить",
            Style = AccentButtonStyle,
            Padding = new Thickness(14, 8, 14, 8)
        };
        Button? secondaryBtn = null;

        async Task RunSubmitAsync()
        {
            button.IsEnabled = false;
            if (secondaryBtn is not null) secondaryBtn.IsEnabled = false;
            if (_authErrorText is not null) _authErrorText.Text = string.Empty;
            try
            {
                await submit();
            }
            catch
            {
                if (_authErrorText is not null)
                    _authErrorText.Text = "Не удалось отправить данные в TDLib.";
            }
            finally
            {
                button.IsEnabled = true;
                if (secondaryBtn is not null) secondaryBtn.IsEnabled = true;
            }
        }

        inputControl.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = RunSubmitAsync();
            }
        };

        if (state == "phone")
        {
            secondaryBtn = new Button { Content = "Войти по QR-коду", Padding = new Thickness(14, 8, 14, 8) };
            secondaryBtn.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                secondaryBtn.IsEnabled = false;
                if (_authErrorText is not null) _authErrorText.Text = string.Empty;
                try { await _telegramService.RequestQrCodeAsync(); }
                finally { button.IsEnabled = true; secondaryBtn.IsEnabled = true; }
            };
        }
        else
        {
            secondaryBtn = new Button { Content = "Назад к вводу номера", Padding = new Thickness(14, 8, 14, 8) };
            secondaryBtn.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                secondaryBtn.IsEnabled = false;
                await ResetAuthorizationToPhoneAsync();
            };
        }

        button.Click += async (_, _) => await RunSubmitAsync();

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(button);
        row.Children.Add(secondaryBtn);
        _authActions.Children.Add(row);
    });

    private async Task ResetAuthorizationToPhoneAsync()
    {
        if (_telegramService is null)
            return;

        TelegramCredentials? credentials = null;
        try
        {
            credentials = _vm.ReadCredentials();
        }
        catch
        {
        }

        if (credentials is null)
            return;

        ResetQrUiState();
        if (_authActions is not null)
            _authActions.Children.Clear();
        if (_authErrorText is not null)
            _authErrorText.Text = string.Empty;
        if (_settingsResult is not null)
            _settingsResult.Text = "Переключаемся на вход по номеру телефона…";

        var oldService = _telegramService;
        _telegramService = null;
        UnsubscribeTelegramEvents(oldService);
        await oldService.LogOutAsync();
        await oldService.DisposeAsync();

        StartTelegramService(credentials, _settingsResult);
    }

    private void ShowQrCode(string link) => DispatcherQueue.TryEnqueue(async () =>
    {
        if (!_showingSettings)
            ShowSettings();

        if (_authActions is null || _telegramService is null)
            return;

        _pendingPostLoginNavigate = true;
        _lastQrLink = link;
        if (_authErrorText is not null)
            _authErrorText.Text = string.Empty;

        var version = Interlocked.Increment(ref _qrRenderVersion);
        try
        {
            var bitmap = await CreateQrBitmapAsync(link);
            if (version != Volatile.Read(ref _qrRenderVersion) || _authActions is null)
                return;

            var timeLabel = DateTime.Now.ToString("HH:mm:ss");
            if (_qrImage is not null && _qrStatusText is not null)
            {
                _qrImage.Source = bitmap;
                _qrStatusText.Text = $"Ожидание подтверждения со смартфона… (код обновлён в {timeLabel})";
                return;
            }

            _authActions.Children.Clear();
            var qrFrame = new Border
            {
                Background = new SolidColorBrush(Colors.White),
                BorderBrush = Brush("#E8EAF0"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _qrImage = new Image
            {
                Width = 220,
                Height = 220,
                Stretch = Stretch.Uniform,
                Source = bitmap
            };
            qrFrame.Child = _qrImage;
            _authActions.Children.Add(qrFrame);

            _qrStatusText = new TextBlock
            {
                Text = $"Ожидание подтверждения со смартфона… (код обновлён в {timeLabel})",
                FontSize = 12,
                Foreground = Brush("#5148D8"),
                TextWrapping = TextWrapping.Wrap
            };
            _authActions.Children.Add(_qrStatusText);

            _authActions.Children.Add(new TextBlock
            {
                Text = "1. Откройте Telegram на смартфоне.\n2. Перейдите в Настройки → Устройства → Подключить устройство.\n3. Наведите камеру на QR-код выше (если включён 2FA-пароль, приложение запросит его на следующем шаге).",
                FontSize = 13,
                Foreground = Brush("#515B6D"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20
            });

            var qrActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var copyLinkBtn = new Button { Content = "Скопировать ссылку входа", Padding = new Thickness(12, 7, 12, 7) };
            copyLinkBtn.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(_lastQrLink))
                    return;
                var pkg = new DataPackage();
                pkg.SetText(_lastQrLink);
                Clipboard.SetContent(pkg);
                if (_qrStatusText is not null)
                    _qrStatusText.Text = "Ссылка tg://login скопирована в буфер обмена.";
            };

            var switchPhoneBtn = new Button { Content = "Отменить QR и войти по номеру", Padding = new Thickness(12, 7, 12, 7) };
            switchPhoneBtn.Click += async (_, _) =>
            {
                switchPhoneBtn.IsEnabled = false;
                copyLinkBtn.IsEnabled = false;
                await ResetAuthorizationToPhoneAsync();
            };

            qrActions.Children.Add(copyLinkBtn);
            qrActions.Children.Add(switchPhoneBtn);
            _authActions.Children.Add(qrActions);
        }
        catch
        {
            if (_authErrorText is not null)
                _authErrorText.Text = "Не удалось отрисовать QR-код. Попробуйте вход по номеру телефона.";
        }
    });

    private static async Task<BitmapImage> CreateQrBitmapAsync(string link)
    {
        var pngBytes = await Task.Run(() =>
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
            using var qrCode = new PngByteQRCode(data);
            return qrCode.GetGraphic(10);
        });

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(pngBytes.AsBuffer());
        stream.Seek(0);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private static async Task LoadBytesIntoImageAsync(Image target, byte[] bytes)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            target.Source = bitmap;
        }
        catch
        {
            // Ignore malformed mini-thumbnails without crashing UI.
        }
    }

    private static readonly HashSet<string> WindowsReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray())
            .Trim()
            .TrimEnd('.');

        if (string.IsNullOrWhiteSpace(cleaned))
            return "telegram_file.bin";

        var stem = Path.GetFileNameWithoutExtension(cleaned).TrimEnd('.', ' ');
        var ext = Path.GetExtension(cleaned);
        if (string.IsNullOrWhiteSpace(stem))
            stem = "telegram_file";
        else if (WindowsReservedDeviceNames.Contains(stem))
            stem = "_" + stem;

        return $"{stem}{ext}";
    }

    private static async Task<string> CopyFileCollisionSafeAsync(
        string sourcePath,
        string folderPath,
        string fileName,
        CancellationToken cancellationToken)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var counter = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidateName = counter == 0 ? fileName : $"{stem} ({counter}){ext}";
            var candidatePath = Path.Combine(folderPath, candidateName);
            counter++;

            FileStream destination;
            try
            {
                // Atomically reserve the destination filename to avoid TOCTOU races across concurrent exports.
                destination = new FileStream(
                    candidatePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
                continue;
            }

            try
            {
                await using (destination)
                await using (var source = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    useAsync: true))
                {
                    await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }

                return candidatePath;
            }
            catch
            {
                try { File.Delete(candidatePath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        double size = Math.Max(0, bytes);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }

    private Border Card() => new()
    {
        Background = ThemeBrush("CardBrush"),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(22),
        BorderBrush = ThemeBrush("BorderBrush"),
        BorderThickness = new Thickness(1)
    };

    private void AddNotice(string text, string color)
    {
        _content.Children.Add(new Border
        {
            Background = Brush(color),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 11, 16, 11),
            Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 }
        });
    }

    private bool SetTheme(AppTheme theme)
    {
        if (_theme == theme)
            return true;

        try
        {
            _vm.SaveTheme(theme);
        }
        catch
        {
            return false;
        }

        ApplyTheme(theme);
        return true;
    }

    private void ApplyTheme(AppTheme theme)
    {
        _theme = theme;
        Root.RequestedTheme = theme switch
        {
            AppTheme.Dark => ElementTheme.Dark,
            AppTheme.Light => ElementTheme.Light,
            _ => ElementTheme.Default
        };
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            AppTheme.Dark => TitleBarTheme.Dark,
            AppTheme.Light => TitleBarTheme.Light,
            _ => TitleBarTheme.UseDefaultAppMode
        };
        RefreshThemeColors();
    }

    private void RefreshThemeColors()
    {
        _darkTheme = _theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => Root.ActualTheme == ElementTheme.Dark
        };
        foreach (var (key, brush) in _brushes)
            brush.Color = ResolveColor(key);
    }

    // Raised on a background thread when the user changes the Windows accent or mode.
    private void OnSystemColorsChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(RefreshThemeColors);

    private SolidColorBrush Brush(string hex) => ThemeBrush(hex);

    private Windows.UI.Color ResolveHexColor(string hex)
    {
        // Literal accent shades from older markup follow the system accent too.
        switch (hex.ToUpperInvariant())
        {
            case "#5148D8": return ResolveColor("AccentBrush");
            case "#EDEBFF": return ResolveColor("AccentSubtleBrush");
            case "#DCD8FF": return ResolveColor("AccentStrongBgBrush");
        }

        if (_darkTheme)
        {
            hex = hex.ToUpperInvariant() switch
            {
                "#FFFFFF" => "#1E2027",
                "#CCFFFFFF" => "#CC1E2027",
                "#F6F7FB" => "#15161B",
                "#F8F9FD" => "#242730",
                "#697386" => "#A4ACBC",
                "#E8EAF0" or "#ECEEF3" => "#3A3D46",
                "#8992A3" => "#9AA3B4",
                "#515B6D" => "#C0C7D4",
                "#FFF5E4" => "#3B3021",
                "#EEF1F7" => "#292C34",
                "#8B5E18" => "#E7C27D",
                _ => hex
            };
        }

        if (hex.Length == 7)
        {
            return Microsoft.UI.ColorHelper.FromArgb(
                255,
                Convert.ToByte(hex[1..3], 16),
                Convert.ToByte(hex[3..5], 16),
                Convert.ToByte(hex[5..7], 16));
        }

        return Microsoft.UI.ColorHelper.FromArgb(
            Convert.ToByte(hex[1..3], 16),
            Convert.ToByte(hex[3..5], 16),
            Convert.ToByte(hex[5..7], 16),
            Convert.ToByte(hex[7..9], 16));
    }
}
