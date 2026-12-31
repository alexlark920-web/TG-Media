using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private Dictionary<string, int> _chatModes = [];
    private int _gallerySize = 1;
    private Action<int>? _onZoom;

    // Active workspace state
    private CancellationTokenSource? _workspaceCts;
    private readonly List<TelegramMediaItem> _loadedItems = [];
    private readonly Dictionary<(long ChatId, long MessageId, int FileId), TelegramMediaItem> _selectedItems = [];
    private readonly Dictionary<(long ChatId, long MessageId, int FileId), BitmapImage> _miniThumbCache = [];
    private readonly Dictionary<int, string> _thumbFilePathCache = [];
    private Grid? _quickLookOverlay;
    private IReadOnlyList<TelegramMediaItem>? _quickLookItems;
    private CancellationTokenSource? _quickLookCts;
    private int _quickLookIndex = -1;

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
        _chatModes = viewPrefs.ChatModes ?? [];
        _gallerySize = Math.Clamp(viewPrefs.GallerySize, 0, GalleryTileSizes.Length - 1);
        _volume = Math.Clamp(viewPrefs.Volume, 0, 1);
        ApplyTheme(_vm.Theme);
        Root.ActualThemeChanged += (_, _) => RefreshThemeColors();
        _uiSettings.ColorValuesChanged += OnSystemColorsChanged;
        Root.Background = _micaEnabled ? new SolidColorBrush(Colors.Transparent) : Brush("#F6F7FB");

        Root.KeyDown += OnRootKeyDown;
        AppWindow.Closing += OnAppWindowClosing;

        BuildShell();
        AttachNavigationInput();
        CleanOutbox();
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
        if (!await ConfirmClosingAsync() || _isClosing)
            return;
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
        topNav.Children.Add(NavButton("home", "\uE80F", "Обзор", () => Navigate(NavLocation.Home)));
        topNav.Children.Add(NavButton("global", "\uE721", "Глобальный поиск", () => Navigate(new NavLocation(NavKind.GlobalSearch))));
        topNav.Children.Add(NavButton("saved", "\uE734", "Избранное", () =>
            Navigate(new NavLocation(NavKind.Chat, ChatId: _telegramService?.SavedMessagesChatId ?? 0))));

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
        foot.Children.Add(NavButton("settings", "\uE713", "Настройки и данные", () => Navigate(new NavLocation(NavKind.Settings))));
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
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_playerHost, 2);
        main.Children.Add(_playerHost);

        var top = new StackPanel { Margin = new Thickness(24, 12, 32, 6), Spacing = 10 };

        var heading = new StackPanel { Spacing = 2, Margin = new Thickness(4, 0, 0, 4) };
        _pageTitle.Text = "Ваша медиатека";
        _pageTitle.FontSize = 24;
        _pageTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _pageSubtitle.Text = "Файлы и вложения из доступных чатов, каналов и форумов";
        _pageSubtitle.FontSize = 13;
        _pageSubtitle.Foreground = ThemeBrush("MutedBrush");
        heading.Children.Add(_pageTitle);
        heading.Children.Add(_pageSubtitle);
        _heading = heading;

        _status.Text = "Не подключено";
        _status.FontSize = 12;
        _status.Foreground = ThemeBrush("MutedBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.MaxWidth = 340;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(BuildNavigationBar());
        top.Children.Add(heading);
        UpdateNavigationBar();
        main.Children.Add(top);

        _content.Spacing = 14;
        _content.Margin = new Thickness(28, 8, 32, 28);
        _mainScroll = new ScrollViewer
        {
            Content = _content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _workspaceHost.Margin = new Thickness(28, 4, 32, 8);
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
                var folderKey = $"folder:{folder.Id}";
                _sourceTreeHost.Children.Add(TreeItemButton(folderKey, "\uE8B7", $"{folder.Title} ({folderChats.Count})", 0,
                    () => Navigate(new NavLocation(NavKind.Folder, folder.Id)), chevron, () =>
                    {
                        if (!_expandedFolderIds.Remove(folder.Id))
                            _expandedFolderIds.Add(folder.Id);
                        RenderSourceTree();
                    }));

                if (isExpanded)
                {
                    foreach (var chat in folderChats)
                        AddChatTreeNode(chat, new NavLocation(NavKind.Chat, folder.Id, chat.Id), indent: 16);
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
                AddChatTreeNode(ch, new NavLocation(NavKind.Chat, ChatId: ch.Id), indent: 0);
        }

        // 3. Groups & Forums
        var groups = _sourceTree.MainChats
            .Where(c => c.Category == ChatCategory.GroupOrForum && Matches(c.Title))
            .ToList();
        if (groups.Count > 0)
        {
            AddTreeSectionHeader($"ГРУППЫ И ФОРУМЫ ({groups.Count})");
            foreach (var grp in groups)
                AddChatTreeNode(grp, new NavLocation(NavKind.Chat, ChatId: grp.Id), indent: 0);
        }

        // 4. Private & Bots
        var privates = _sourceTree.MainChats
            .Where(c => c.Category == ChatCategory.PrivateOrBot && Matches(c.Title))
            .ToList();
        if (privates.Count > 0)
        {
            AddTreeSectionHeader($"ЛИЧНЫЕ И БОТЫ ({privates.Count})");
            foreach (var p in privates)
                AddChatTreeNode(p, new NavLocation(NavKind.Chat, ChatId: p.Id), indent: 0);
        }

        // 5. Archive
        var archive = _sourceTree.ArchiveChats
            .Where(c => Matches(c.Title))
            .ToList();
        if (archive.Count > 0)
        {
            var isExpanded = _archiveExpanded || !string.IsNullOrEmpty(filter);
            var archiveNode = TreeItemButton("archive", "\uE7B8", $"Архив ({archive.Count})", 0,
                () => Navigate(new NavLocation(NavKind.Archive)), isExpanded ? "\uE70D" : "\uE76C", () =>
                {
                    _archiveExpanded = !_archiveExpanded;
                    RenderSourceTree();
                });
            archiveNode.Margin = new Thickness(0, 12, 0, 0);
            _sourceTreeHost.Children.Add(archiveNode);
            if (isExpanded)
            {
                foreach (var arch in archive)
                    AddChatTreeNode(arch, new NavLocation(NavKind.Chat, ChatId: arch.Id, FromArchive: true), indent: 16);
            }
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

    private void AddChatTreeNode(TelegramChat chat, NavLocation location, int indent)
    {
        if (_sourceTreeHost is null)
            return;

        if (!chat.IsForum)
        {
            _sourceTreeHost.Children.Add(TreeItemButton(NavKeyOf(location), GlyphOf(chat), chat.Title, indent, () => Navigate(location)));
            return;
        }

        var expanded = _expandedForumChatIds.Contains(chat.Id);
        _sourceTreeHost.Children.Add(TreeItemButton(NavKeyOf(location), GlyphOf(chat), chat.Title, indent,
            () => Navigate(location), expanded ? "\uE70D" : "\uE76C", () => ToggleForum(chat)));

        if (expanded && _forumTopicsCache.TryGetValue(chat.Id, out var topics))
        {
            foreach (var topic in topics)
            {
                var topicLocation = location with { Kind = NavKind.Topic, TopicId = topic.ForumTopicId };
                _sourceTreeHost.Children.Add(TreeItemButton(NavKeyOf(topicLocation), "\uE8BD", topic.Name, indent + 20, () => Navigate(topicLocation)));
            }
        }
    }

    private FrameworkElement TreeItemButton(string navKey, string iconGlyph, string label, int leftIndent, Action action, string? chevronGlyph = null, Action? toggle = null)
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
            // Only a place for the separate chevron button below.
            var gap = new Border { Width = 10 };
            Grid.SetColumn(gap, col++);
            grid.Children.Add(gap);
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
        if (chevronGlyph is null || toggle is null)
            return b;

        // The name opens the folder, the chevron only expands it.
        var chevron = new Button
        {
            Content = Icon(chevronGlyph, 10, ThemeBrush("SubtleTextBrush")),
            Width = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(13 + leftIndent, 3, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(chevron, $"Раскрыть или свернуть «{label}»");
        chevron.Click += (_, _) => toggle();
        var host = new Grid();
        host.Children.Add(b);
        host.Children.Add(chevron);
        return host;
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
        connect.Click += (_, _) => Navigate(new NavLocation(NavKind.Settings));
        actionsRow.Children.Add(connect);

        if (_telegramService is not null && _telegramService.IsReady)
        {
            var globalBtn = new Button
            {
                Content = "Открыть глобальный поиск",
                Padding = new Thickness(16, 10, 16, 10)
            };
            globalBtn.Click += (_, _) => Navigate(new NavLocation(NavKind.GlobalSearch));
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

    private async Task RenderExplorerWorkspaceAsync(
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

        // 0. What the chat is used as: files, photos or music
        var modeKey = chat is null ? null : ModeKey(chat, topic);
        var chatMode = modeKey is not null && _chatModes.TryGetValue(modeKey, out var savedMode) && Enum.IsDefined((ChatMode)savedMode)
            ? (ChatMode)savedMode
            : ChatMode.Files;
        var modeButtons = new Dictionary<ChatMode, ToggleButton>();
        var listenButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (chat is not null)
        {
            var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var (mode, glyph, label) in new[]
            {
                (ChatMode.Files, "\uE8B7", "Файлы"),
                (ChatMode.Gallery, "\uE91B", "Галерея"),
                (ChatMode.Playlist, "\uE8D6", "Плейлист")
            })
            {
                var button = new ToggleButton
                {
                    Content = IconLabel(glyph, label),
                    Height = 34,
                    CornerRadius = new CornerRadius(17),
                    Padding = new Thickness(14, 0, 16, 0),
                    IsChecked = mode == chatMode
                };
                AutomationProperties.SetName(button, $"Режим: {label}");
                modeButtons[mode] = button;
                modes.Children.Add(button);
            }
            var modeRow = new Grid();
            modeRow.Children.Add(modes);
            modeRow.Children.Add(listenButtons);
            modeRow.SizeChanged += (_, e) =>
            {
                foreach (var label in listenButtons.Children.OfType<Button>().Select(b => ((StackPanel)b.Content).Children[1]))
                    label.Visibility = e.NewSize.Width < 640 ? Visibility.Collapsed : Visibility.Visible;
            };
            AddRow(modeRow, GridLength.Auto);
        }

        // 1. Toolbar (Search, Type Filter, Sort, View Mode) — unified height & rounded corners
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

        var viewModeBox = BuildViewModeBox();
        Grid.SetColumn(viewModeBox, 4);
        toolbar.Children.Add(viewModeBox);
        var sendBtn = new Button
        {
            Content = Icon("\uE898", 15),
            Width = 44,
            Height = toolbarHeight,
            Padding = new Thickness(0),
            CornerRadius = toolbarCorner
        };
        AutomationProperties.SetName(sendBtn, "Отправить файлы в этот чат");
        ToolTipService.SetToolTip(sendBtn, "Отправить файлы в этот чат… (Ctrl+V или перетащите их в список)");
        if (chat is not null)
        {
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(sendBtn, 5);
            toolbar.Children.Add(sendBtn);
        }
        AddRow(toolbar, GridLength.Auto);
        _searchBox = searchBox;

        // 2. Column headers, file list and empty state
        var headerHost = new Border { Padding = new Thickness(1, 0, 1, 0) };
        AddRow(headerHost, GridLength.Auto);

        var fileList = new FileListView(ThemeBrush) { IsKeyboardSuspended = () => _quickLookOverlay is not null };
        _fileList = fileList;
        var listHost = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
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

        // 3. Status bar. Its height is constant, so selecting a file never moves the list under the pointer.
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
        var exportBtn = new Button { Content = "Сохранить в папку…", Style = AccentButtonStyle, Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        statusButtons.Children.Add(loadMoreBtn);
        statusButtons.Children.Add(exportBtn);
        Grid.SetColumn(statusButtons, 2);
        statusBar.Children.Add(statusButtons);
        AddRow(statusBar, GridLength.Auto);

        long nextFromMessageId = 0;
        var nextGlobalOffset = string.Empty;
        var hasMore = true;
        var isFetching = false;
        var stoppedLoading = false;
        var loadedKeys = new HashSet<(long, long, int)>();

        IReadOnlyList<TelegramMediaItem> shown = [];
        var pageRequests = new LatestRequest(ct);
        CheckBox? headerCheck = null;

        List<TelegramMediaItem> SelectedFiles() => fileList.SelectedItems.Cast<TelegramMediaItem>().ToList();

        void UpdateSelection()
        {
            _selectedItems.Clear();
            foreach (var item in SelectedFiles())
                _selectedItems[(item.ChatId, item.MessageId, item.FileId)] = item;

            var count = _selectedItems.Count;
            selectionLabel.Text = count == 0
                ? string.Empty
                : $"Выбрано: {count} · {FormatSize(_selectedItems.Values.Sum(x => Math.Max(0, x.Size)))}";
            exportBtn.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (headerCheck is not null)
                headerCheck.IsChecked = count == 0 ? false : count == fileList.Items.Count ? true : null;
        }

        SortOption CurrentSort() => (SortOption)Math.Max(0, sortBox.SelectedIndex);

        bool ShowsTable() => chatMode == ChatMode.Files && _viewMode == ExplorerViewMode.Table;

        void RenderItems()
        {
            var sorted = FileSorting.Sort(_loadedItems, CurrentSort());
            RenderHeader();
            shown = sorted;
            fileList.SetItems(sorted, chatMode == ChatMode.Gallery && CurrentSort() is SortOption.DateDesc or SortOption.DateAsc
                ? ChatModes.Months(sorted.Select(i => i.Date.LocalDateTime).ToList())
                : null);
            foreach (var button in listenButtons.Children.OfType<Button>())
                button.IsEnabled = sorted.Count > 0;
            // The queue grows with the page it came from, but never shrinks because a page is still loading or is filtered.
            if (chatMode == ChatMode.Playlist && modeKey == _queueSource && string.IsNullOrWhiteSpace(searchBox.Text) &&
                (!hasMore || sorted.Count >= _queue.Items.Count) && _queue.Update(sorted))
                UpdatePlayerButtons();
            emptyText.Text = isGlobalSearch && string.IsNullOrWhiteSpace(searchBox.Text)
                ? "Введите запрос выше или выберите тип файла для поиска вложений по всем чатам."
                : !string.IsNullOrWhiteSpace(searchBox.Text) ? "Ничего не найдено."
                : chatMode == ChatMode.Gallery ? "Здесь нет фото и видео."
                : chatMode == ChatMode.Playlist ? "Здесь нет музыки."
                : "По выбранным параметрам вложений не найдено.";
            emptyText.Visibility = sorted.Count == 0 && !isFetching ? Visibility.Visible : Visibility.Collapsed;
        }

        void RenderHeader()
        {
            headerCheck = null;
            headerHost.Child = null;
            headerHost.Visibility = ShowsTable() ? Visibility.Visible : Visibility.Collapsed;
            if (!ShowsTable())
                return;

            var currentSort = CurrentSort();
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

        FileListAppearance CurrentAppearance() => chatMode switch
        {
            ChatMode.Gallery => new(GalleryTileSizes[_gallerySize], 0, 2, VerticalAlignment.Top, e => BuildPhotoTile((TelegramMediaItem)e), HeaderHeight: 44),
            ChatMode.Playlist => new(0, 54, 2, VerticalAlignment.Center, e => BuildTrackRow((TelegramMediaItem)e)),
            _ => AppearanceOf(_viewMode)
        };

        FileListAppearance AppearanceOf(ExplorerViewMode mode) => mode switch
        {
            ExplorerViewMode.List => new(265, 34, 4, VerticalAlignment.Center, e => BuildListItem((TelegramMediaItem)e)),
            ExplorerViewMode.Tiles => new(280, 72, 6, VerticalAlignment.Center, e => BuildTile((TelegramMediaItem)e)),
            ExplorerViewMode.Grid => new(180, 196, 8, VerticalAlignment.Top, e => BuildGridCard((TelegramMediaItem)e)),
            _ => new(0, 44, 2, VerticalAlignment.Center, e => BuildTableRow((TelegramMediaItem)e))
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
                // The press that began the drag has selected the item, alone or within its group.
                var dragged = SelectedFiles();
                await HandleOutboundDragStartingAsync(args, dragged.Contains(item) ? dragged : [item], infoLine);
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

        // The frame around the picture shows that it is selected.
        UIElement BuildPhotoTile(TelegramMediaItem item)
        {
            var tile = new Grid { Padding = new Thickness(3), Background = new SolidColorBrush(Colors.Transparent) };
            tile.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = ThemeBrush("SubtleBrush"),
                Child = BuildGridThumbnail(item, ct)
            });
            if (IsVideoItem(item))
            {
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                label.Children.Add(Icon("\uE768", 9, new SolidColorBrush(Colors.White)));
                label.Children.Add(new TextBlock { Text = ChatModes.Clock(TimeSpan.FromSeconds(item.DurationSeconds)), FontSize = 11, Foreground = new SolidColorBrush(Colors.White) });
                tile.Children.Add(new Border
                {
                    Child = label,
                    Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(7, 1, 8, 2),
                    Margin = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom
                });
            }
            ToolTipService.SetToolTip(tile, (string.IsNullOrWhiteSpace(item.Caption) ? item.Name : item.Caption) + $"\n{item.Date.LocalDateTime:dd.MM.yyyy HH:mm}");
            return MakeDraggable(tile, item);
        }

        UIElement BuildTrackRow(TelegramMediaItem item)
        {
            var isCurrent = _mediaPlayer is not null && _queue.Current?.Key == item.Key;
            var (title, performer) = ChatModes.TrackText(item.Name, item.PerformerOrTitle);

            var row = new Grid { ColumnSpacing = 12 };
            foreach (var width in new[] { new GridLength(28), new GridLength(1, GridUnitType.Star), new GridLength(90), new GridLength(90), new GridLength(60) })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });

            var name = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Colors.Transparent) };
            name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cover = new Grid { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Background = ThemeBrush("AccentSubtleBrush") };
            cover.Children.Add(BuildTrackCover(item, 18));
            if (isCurrent)
            {
                cover.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)),
                    Child = Icon(IsPlaying ? "\uE767" : "\uE769", 16, new SolidColorBrush(Colors.White))
                });
            }
            name.Children.Add(cover);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleText = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            if (isCurrent)
            {
                titleText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                titleText.Foreground = ThemeBrush("AccentBrush");
            }
            text.Children.Add(titleText);
            if (performer.Length > 0)
                text.Children.Add(Muted(performer));
            Grid.SetColumn(text, 1);
            name.Children.Add(text);

            var cells = new FrameworkElement[]
            {
                MakeDraggable(name, item),
                Muted(item.Size > 0 ? FormatSize(item.Size) : "—"),
                Muted(item.Date.LocalDateTime.ToString("dd.MM.yyyy")),
                Muted(item.DurationSeconds > 0 ? ChatModes.Clock(TimeSpan.FromSeconds(item.DurationSeconds)) : "—")
            };
            for (var i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i + 1);
                row.Children.Add(cells[i]);
            }
            return row;
        }

        UIElement BuildGridThumbnail(TelegramMediaItem item, CancellationToken thumbCt, double iconSize = 34)
        {
            var icon = Icon(GetMediaGlyph(item.Kind), iconSize, ThemeBrush("SubtleTextBrush"));
            if (item.ThumbnailFileId <= 0 && string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
                return icon;

            // The icon stays visible until the picture arrives.
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                Source = _miniThumbCache.GetValueOrDefault((item.ChatId, item.MessageId, item.FileId))
            };
            // A tile that has been scrolled away gives its place in the download queue to visible ones.
            var visibleCts = CancellationTokenSource.CreateLinkedTokenSource(thumbCt);
            img.Unloaded += (_, _) => visibleCts.Cancel();
            _ = LoadThumbnailIntoImageAsync(item, img, visibleCts.Token);
            var picture = new Grid();
            picture.Children.Add(icon);
            picture.Children.Add(img);
            return picture;
        }

        MediaFilterKind GetSelectedFilter() => chatMode switch
        {
            ChatMode.Gallery => MediaFilterKind.PhotosAndVideos,
            ChatMode.Playlist => MediaFilterKind.Audio,
            _ => SelectedType()
        };

        MediaFilterKind SelectedType() => typeFilter.SelectedIndex switch
        {
            1 => MediaFilterKind.Documents,
            2 => MediaFilterKind.PhotosAndVideos,
            3 => MediaFilterKind.Audio,
            _ => MediaFilterKind.All
        };

        // A playlist is loaded whole too: shuffling and the total time make no sense for a part of it.
        bool WantsWholeChat() => chat is not null && (chatMode == ChatMode.Playlist || FileSorting.NeedsWholeChat(CurrentSort()));

        bool LoadsWholeChat() => WantsWholeChat() && !stoppedLoading;

        void ShowTotals() => infoLine.Text = chatMode == ChatMode.Playlist && _loadedItems.Count > 0
            ? $"Треков: {_loadedItems.Count} · {ChatModes.TotalTime(_loadedItems.Sum(i => (long)i.DurationSeconds))}{(hasMore ? " · загружены не все" : "")}"
            : _loadedItems.Count == 0
            ? (hasMore
                ? "На текущих страницах вложений не найдено. Нажмите «Загрузить ещё» или уточните фильтр."
                : "Вложений по заданным условиям не найдено.")
            : hasMore && FileSorting.NeedsWholeChat(CurrentSort())
                ? $"Отсортированы только загруженные файлы: {_loadedItems.Count}. Есть и другие."
                : $"Найдено вложений: {_loadedItems.Count}{(hasMore ? " (прокрутите вниз для подгрузки)" : " (весь список загружен)")}.";

        void UpdateLoadButton()
        {
            var canStop = isFetching && LoadsWholeChat();
            loadMoreBtn.Content = canStop ? "Остановить" : WantsWholeChat() ? "Загрузить весь чат" : "Загрузить ещё";
            loadMoreBtn.IsEnabled = canStop || !isFetching;
            if (canStop || !isFetching)
                loadMoreBtn.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
        }

        void FinishLoading()
        {
            isFetching = false;
            RenderItems();
            ShowTotals();
            UpdateLoadButton();
        }

        void StopLoading()
        {
            stoppedLoading = true;
            pageRequests.Cancel();
            FinishLoading();
        }

        async Task<TelegramMediaPage?> FetchPageAsync(TelegramService service, CancellationToken pageCt)
        {
            TelegramMediaPage page;
            if (isGlobalSearch)
                page = await service.SearchGlobalMediaAsync(nextGlobalOffset, GetSelectedFilter(), searchBox.Text.Trim(), pageCt);
            else if (chat is not null)
                page = await service.SearchChatMediaAsync(chat.Id, topic?.ForumTopicId ?? 0, nextFromMessageId, GetSelectedFilter(), searchBox.Text.Trim(), pageCt);
            else
                return null;

            pageCt.ThrowIfCancellationRequested();
            nextGlobalOffset = page.NextSearchOffset;
            nextFromMessageId = page.NextFromMessageId;
            return page;
        }

        // Loads one page, or all of them when the sorting needs the whole chat.
        async Task FetchNextPageAsync(bool reset)
        {
            if (isFetching && !reset || _telegramService is not { } service)
                return;

            if (reset)
            {
                isFetching = false;
                stoppedLoading = false;
                _loadedItems.Clear();
                loadedKeys.Clear();
                _selectedItems.Clear();
                nextFromMessageId = 0;
                nextGlobalOffset = string.Empty;
                hasMore = true;
                RenderItems();
                emptyText.Visibility = Visibility.Collapsed;
            }

            if (!hasMore)
                return;

            var pageCt = pageRequests.Begin();
            isFetching = true;
            infoLine.Text = isGlobalSearch
                ? "Выполняем глобальный поиск по чатам Telegram…"
                : "Загружаем вложения из TDLib…";
            UpdateLoadButton();

            try
            {
                do
                {
                    if (await FetchPageAsync(service, pageCt) is not { } page)
                        return;
                    hasMore = page.HasMore;
                    _loadedItems.AddRange(page.Items.Where(i => loadedKeys.Add(i.Key)));
                    if (!hasMore || !LoadsWholeChat())
                        break;

                    // The list is not sorted again on every page: files would jump under the pointer.
                    if (_loadedItems.Count > 0 && (fileList.Items.Count == 0 || !FileSorting.NeedsWholeChat(CurrentSort())))
                        RenderItems();
                    infoLine.Text = (chatMode == ChatMode.Playlist ? "Собираем плейлист, треков: " : "Для сортировки загружаем весь чат, файлов: ") + _loadedItems.Count +
                                    (page.Items.Count > 0 ? $", дошли до {page.Items[^1].Date.LocalDateTime:dd.MM.yyyy}…" : "…");
                    UpdateLoadButton();
                }
                while (true);
                FinishLoading();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
            {
                if (pageCt.IsCancellationRequested)
                    return;
                stoppedLoading = true;
                FinishLoading();
                infoLine.Text = _loadedItems.Count == 0 ? ex.Message : $"{ex.Message} Загружено файлов: {_loadedItems.Count}.";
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
            SavePreferences();
            stoppedLoading = false;
            RenderItems();
            if (_loadedItems.Count == 0 && isGlobalSearch)
                return; // Nothing has been searched for yet.
            if (LoadsWholeChat() && hasMore)
                _ = FetchNextPageAsync(reset: false); // A running request sees the new sorting itself.
            else if (!isFetching)
                ShowTotals();
            UpdateLoadButton();
        };
        viewModeBox.SelectionChanged += (_, _) =>
        {
            if (!TakeViewMode(viewModeBox))
                return;
            RenderHeader();
            UpdateSelection();
            fileList.SetAppearance(CurrentAppearance());
        };

        void Open(int index)
        {
            if (chatMode == ChatMode.Playlist)
                PlayFrom(shown, index, modeKey);
            else if (chatMode == ChatMode.Gallery)
                _ = ShowQuickLookAsync(shown, index, keepTypedPlaylist: true); // Photos and videos in one row, as they are shown.
            else
                OpenItem(shown, index, infoLine);
        }

        // Space: a look at the file, or play and pause in a playlist.
        void Preview(int index)
        {
            if (chatMode == ChatMode.Files)
                _ = ShowQuickLookAsync(shown, index);
            else if (chatMode == ChatMode.Playlist && _isBarActive && _queue.Current?.Key == shown[index].Key)
                TogglePlay();
            else
                Open(index);
        }

        void SetChatMode(ChatMode mode)
        {
            foreach (var (key, button) in modeButtons)
                button.IsChecked = key == mode; // A click on the active button must not switch it off.
            if (mode == chatMode || modeKey is null)
                return;
            chatMode = mode;
            if (mode == ChatMode.Files)
                _chatModes.Remove(modeKey);
            else
                _chatModes[modeKey] = (int)mode;
            SavePreferences();
            ApplyChatMode();
            _ = FetchNextPageAsync(reset: true);
            fileList.Focus(FocusState.Programmatic);
        }

        void ApplyChatMode()
        {
            var filesOnly = chatMode == ChatMode.Files ? Visibility.Visible : Visibility.Collapsed;
            typeFilter.Visibility = filesOnly;
            viewModeBox.Visibility = filesOnly;
            listenButtons.Visibility = chatMode == ChatMode.Playlist ? Visibility.Visible : Visibility.Collapsed;
            _onViewModeChanged = chatMode == ChatMode.Files ? nextMode => viewModeBox.SelectedIndex = (int)nextMode : null;
            _onTrackChanged = chatMode == ChatMode.Playlist ? fileList.RefreshItems : null;
            _onZoom = chatMode == ChatMode.Gallery ? Zoom : null;
            RenderHeader();
            fileList.SetItems([]);
            fileList.SetAppearance(CurrentAppearance());
        }

        void Zoom(int direction)
        {
            var size = Math.Clamp(_gallerySize + direction, 0, GalleryTileSizes.Length - 1);
            if (size == _gallerySize)
                return;
            _gallerySize = size;
            SavePreferences();
            fileList.SetAppearance(CurrentAppearance());
        }

        foreach (var (glyph, label, shuffle) in new[] { ("\uE768", "Слушать", false), ("\uE8B1", "Перемешать", true) })
        {
            var button = new Button { Content = IconLabel(glyph, label), Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            button.Click += (_, _) =>
            {
                _queue.SetShuffle(shuffle);
                PlayFrom(shown, shuffle ? Random.Shared.Next(shown.Count) : 0, modeKey);
            };
            listenButtons.Children.Add(button);
        }

        var page = new FilePage(chat, topic, infoLine, SelectedFiles, removed =>
        {
            if (ct.IsCancellationRequested)
                return;
            _loadedItems.RemoveAll(i => removed.Contains((i.ChatId, i.MessageId)));
            RenderItems();
            if (!isFetching)
                ShowTotals();
        }, () => _ = FetchNextPageAsync(reset: true), Open, () => chatMode == ChatMode.Playlist);
        _filePage = page;
        if (chat is not null)
        {
            AttachFileDrop(listHost, page);
            sendBtn.Click += (_, _) => _ = PickAndSendFilesAsync(page);
        }

        fileList.SelectionChanged += UpdateSelection;
        fileList.PreviewRequested += Preview;
        fileList.OpenRequested += Open;
        fileList.MenuRequested += (index, target, position) =>
            BuildFileMenu(page, shown, index).ShowAt(target, position);
        foreach (var (mode, button) in modeButtons)
            button.Click += (_, _) => SetChatMode(mode);
        ApplyChatMode();

        exportBtn.Click += (_, _) => _ = ExportFilesAsync(SelectedFiles());
        loadMoreBtn.Click += (_, _) =>
        {
            if (isFetching)
            {
                StopLoading();
                return;
            }
            stoppedLoading = false;
            _ = FetchNextPageAsync(reset: false);
        };

        fileList.NearBottom += () =>
        {
            if (!isFetching && hasMore && !WantsWholeChat())
                _ = FetchNextPageAsync(reset: false);
        };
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
        if (_heading is not null)
            _heading.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (visible)
            return;
        _workspaceHost.Children.Clear();
        _onViewModeChanged = null;
        _onTrackChanged = null;
        _onZoom = null;
        _refreshWorkspace = null;
        _filePage = null;
        _fileList = null;
        _searchBox = null;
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

    private static readonly double[] GalleryTileSizes = [110, 170, 260];

    private static readonly ExplorerViewMode[] ViewModeZoomOrder =
    [
        ExplorerViewMode.List,
        ExplorerViewMode.Table,
        ExplorerViewMode.Tiles,
        ExplorerViewMode.Grid
    ];

    private void OnWorkspacePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_showingSettings || _quickLookOverlay is not null || _onViewModeChanged is null && _onZoom is null)
            return;

        if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
            return;

        var delta = e.GetCurrentPoint(_workspaceHost).Properties.MouseWheelDelta;
        if (delta == 0)
            return;

        e.Handled = true;
        if (_onZoom is not null)
        {
            _onZoom(Math.Sign(delta));
            return;
        }
        var currentIdx = Array.IndexOf(ViewModeZoomOrder, _viewMode);
        if (currentIdx < 0)
            currentIdx = 1;

        var nextIdx = Math.Clamp(currentIdx + (delta > 0 ? 1 : -1), 0, ViewModeZoomOrder.Length - 1);
        if (nextIdx == currentIdx)
            return;

        _onViewModeChanged?.Invoke(ViewModeZoomOrder[nextIdx]);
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
            else if (e.Key == VirtualKey.Back && e.OriginalSource is not (TextBox or PasswordBox))
            {
                GoBack();
                e.Handled = true;
            }
            else if (!e.KeyStatus.WasKeyDown && e.OriginalSource is not (TextBox or PasswordBox))
            {
                e.Handled = OnFileShortcut(e.Key,
                    InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down));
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
            StepViewer(-1);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Right)
        {
            StepViewer(1);
            e.Handled = true;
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

    private Task DownloadAndOpenAsync(TelegramMediaItem item, TextBlock status) =>
        DownloadOneAsync(item, $"Открытие «{item.Name}»", status, keep: false, async path =>
            await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path))
                ? new TransferResult($"Файл «{item.Name}» открыт.")
                : new TransferResult("Windows не смогла открыть этот тип файла.", HasProblem: true));

    private async Task SaveFileAsAsync(TelegramMediaItem item, TextBlock status)
    {
        StorageFile? target;
        try
        {
            var safeName = SanitizeFileName(item.Name);
            var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(safeName) };
            var ext = Path.GetExtension(safeName);
            picker.FileTypeChoices.Add("Файл", [string.IsNullOrWhiteSpace(ext) ? ".bin" : ext]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            target = await picker.PickSaveFileAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            status.Text = "Windows не смогла открыть окно сохранения.";
            return;
        }
        if (target is null)
            return;

        await DownloadOneAsync(item, $"Сохранение «{item.Name}»", status, keep: true, async path =>
        {
            await Task.Run(() => File.Copy(path, target.Path, overwrite: true));
            return new TransferResult($"Сохранено: {target.Path}", Folder: Path.GetDirectoryName(target.Path));
        });
    }

    private Task RevealInExplorerAsync(TelegramMediaItem item, TextBlock status) =>
        DownloadOneAsync(item, $"Показ в Проводнике «{item.Name}»", status, keep: false, path =>
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return Task.FromResult(new TransferResult($"Файл «{item.Name}» показан в Проводнике."));
        });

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
                    await _transfers.CancelAllAsync(TimeSpan.FromSeconds(5));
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
                    _history.Reset(new NavLocation(NavKind.Settings));
                    UpdateNavigationBar();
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
            Navigate(new NavLocation(NavKind.Chat, ChatId: savedId), replace: _history.Current.Kind == NavKind.Settings);
            return;
        }

        UpdateNavigationBar();
        if (_onSourcesChanged is not null)
            _onSourcesChanged();
        else if (_history.Current.Kind == NavKind.Home && !_showingSettings && IsConnected)
            ShowLocation(NavLocation.Home, null);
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
            Navigate(new NavLocation(NavKind.Settings));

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
            Navigate(new NavLocation(NavKind.Settings));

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
