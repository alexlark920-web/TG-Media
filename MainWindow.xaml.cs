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
    private readonly MainViewModel _vm = new(builtIn: AppKeys.BuiltIn);
    private readonly Grid _layout = new();
    private readonly StackPanel _content = new();
    private readonly TextBlock _status = new();

    private ScrollViewer? _mainScroll;
    private readonly Grid _workspaceHost = new() { RowSpacing = 10, Visibility = Visibility.Collapsed };
    private FileListView? _fileList;
    private Action? _refreshWorkspace;
    private TextBox? _searchBox;
    private Action<ExplorerViewMode>? _onViewModeChanged;
    private bool _micaEnabled;
    private StackPanel? _sourceTreeHost;
    private HashSet<string> _treeKeys = [];
    private Func<string, bool> _isNewInTree = _ => false;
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
    private readonly HashSet<long> _expandedForumChatIds = [];
    private readonly Dictionary<long, IReadOnlyList<TelegramForumTopic>> _forumTopicsCache = [];

    private Button? _signInButton;
    private TextBox? _settingsApiId;
    private PasswordBox? _settingsApiHash;
    private TextBlock? _settingsResult;
    private StackPanel? _cacheStatsHost;

    private readonly UISettings _uiSettings = new();
    private readonly Dictionary<string, SolidColorBrush> _brushes = [];
    private AppTheme _theme;
    private ColorTheme _colorTheme = ColorThemes.Find(null);
    private bool _darkTheme;
    private bool _showingSettings;
    private int _sortIndex;
    private ExplorerViewMode _viewMode;
    private Dictionary<string, int> _chatModes = [];
    private Button? _createChannel;
    private bool _showsArchive = true;
    private List<ChatMode> _modeOrder = ChatModes.Order(null);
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
        Title = Tr("TG-Media — файлы из Telegram");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "assets", "app.ico"));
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
        _language = viewPrefs.Language;
        _sortIndex = Math.Clamp(viewPrefs.SortIndex, 0, (int)SortOption.KindAsc);
        _viewMode = Enum.IsDefined(typeof(ExplorerViewMode), viewPrefs.ViewModeIndex)
            ? (ExplorerViewMode)viewPrefs.ViewModeIndex
            : ExplorerViewMode.Table;
        _chatModes = viewPrefs.ChatModes ?? [];
        _modeOrder = ChatModes.Order(viewPrefs.ModeOrder);
        _showsArchive = viewPrefs.ShowsArchive;
        _playsInBackground = viewPrefs.PlaysInBackground;
        _levelsVolume = viewPrefs.LevelsVolume;
        _chatList = viewPrefs.ChatList;
        StartOnlineCovers(viewPrefs);
        _gallerySize = Math.Clamp(viewPrefs.GallerySize, 0, GalleryTileSizes.Length - 1);
        _volume = Math.Clamp(viewPrefs.Volume, 0, 1);
        _colorTheme = ColorThemes.Find(viewPrefs.ColorTheme);
        StartCacheClock(viewPrefs);
        StartOffline();
        StartUpdates(viewPrefs);
        _botRecords = viewPrefs.BotRecords ?? [];
        _radio = RadioMemory.Load(RadioPath);
        ApplyTheme(_vm.Theme);
        Root.ActualThemeChanged += (_, _) => RefreshThemeColors();
        _uiSettings.ColorValuesChanged += OnSystemColorsChanged;
        Root.Background = ThemeBrush("WindowBrush");
        Root.Loaded += (_, _) =>
        {
            LimitWindowWidth();
            Root.XamlRoot.Changed += (_, _) => LimitWindowWidth(); // Another screen may have another scale.
        };

        Root.KeyDown += OnRootKeyDown;
        AppWindow.Closing += OnAppWindowClosing;
        Activated += OnMainActivated;

        BuildShell();
        AttachNavigationInput();
        CleanOutbox();
#if DEBUG
        StartBotProbe();
        if (DemoTdClient.IsRequested)
        {
            ShowConnect();
            _pendingPostLoginNavigate = true;
            StartTelegramService(new TelegramCredentials(1, "demo"), null, new DemoTdClient(_vm.DataDirectory, signedOut: Environment.GetEnvironmentVariable("TEXPLORER_DEMO_SIGNED_OUT") == "1"));
            return;
        }
#endif
        if (_vm.HasSession())
            AutoConnectSavedCredentials();
        else
            ShowConnect();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosing)
            return;

        args.Cancel = true;
        if (HideToTray())
            return;
        _setupToRun = null; // Closed by hand: the update waits until it is asked for.
        RequestClose();
    }

    private async void RequestClose(bool restart = false)
    {
        if (!await ConfirmClosingAsync() || _isClosing)
            return;
        SavePlayback();
        _isClosing = true;
        RemoveTray();
        CloseMiniPlayer();
        Instance?.Dispose();
        _workspaceLifetime.Cancel();
        _uiSettings.ColorValuesChanged -= OnSystemColorsChanged;
        _workspaceCts?.Cancel();
        DisposeActiveMedia();
        _taskbarButtons?.Dispose();
        _taskbarButtons = null;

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
            RunSetup();
            if (restart)
                System.Diagnostics.Process.Start(Environment.ProcessPath!);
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
        service.ChatChanged -= OnChatChanged;
        service.ConnectionRestored -= OnConnectionRestored;
        service.TagsChanged -= OnTagsChanged;
        service.ReactionsChanged -= OnReactionsChanged;
        service.ChatReactionsChanged -= OnChatReactionsChanged;
        service.NewsAccessChanged -= OnNewsAccessChanged;
        service.UsedTagsChanged -= OnUsedTags;
    }

    private void ResetQrUiState()
    {
        _qrImage = null;
        _qrStatusText = null;
        _lastQrLink = null;
        Interlocked.Increment(ref _qrRenderVersion);
    }

    private void LimitWindowWidth()
    {
        const int narrowest = 700; // Below it the player bar is cut off and the buttons of a playlist cover the tabs.
        var width = (int)Math.Ceiling(narrowest * Root.XamlRoot.RasterizationScale); // The window counts in pixels of the screen.
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.PreferredMinimumWidth != width)
            presenter.PreferredMinimumWidth = width;
    }

    private void SetWindowSize(int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        AppWindow.GetFromWindowId(windowId).Resize(new SizeInt32(width, height));
    }

    private void AutoConnectSavedCredentials()
    {
        ShowConnect(Tr("Подключаемся к Telegram…"));
        try
        {
            var creds = _vm.ReadCredentials();
            if (creds is not null)
                StartTelegramService(creds, null);
        }
        catch
        {
            ShowConnect(Tr("Не удалось прочитать сохранённые ключи приложения. Введите их заново в настройках."));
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
            Text = "TG-Media",
            FontSize = 12,
            Foreground = ThemeBrush("MutedBrush"),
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
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(8, 0, 0, 8)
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
        topNav.Children.Add(NavButton("home", "\uE80F", Tr("Обзор"), () => Navigate(NavLocation.Home)));
        topNav.Children.Add(NavButton("global", "\uE721", Tr("Поиск"), () => Navigate(new NavLocation(NavKind.GlobalSearch))));
        var news = NavButton("news", "\uE12A", Tr("Новости"), () => Navigate(new NavLocation(NavKind.News)));
        news.Visibility = Visibility.Collapsed; // Until Telegram opens them to the account.
        topNav.Children.Add(news);
        topNav.Children.Add(NavButton("saved", "\uE734", Tr("Избранное"), () =>
            Navigate(new NavLocation(NavKind.Chat, ChatId: _telegramService?.SavedMessagesChatId ?? 0))));
        topNav.Children.Add(NavButton("my-audio", "\uE8D6", TelegramService.MyAudioTitle, () => Navigate(new NavLocation(NavKind.MyAudio))));
        topNav.Children.Add(NavButton("radio", "\uEC05", Tr("Радио"), () => Navigate(new NavLocation(NavKind.Radio))));
        var archive = NavButton("archive", "\uE7B8", Tr("Архив"), () => Navigate(new NavLocation(NavKind.Section, ChatLists.Archive)));
        archive.ContextFlyout = BuildArchiveMenu();
        topNav.Children.Add(archive);

        topNav.Children.Add(new Border { Height = 1, Background = ThemeBrush("BorderBrush"), Margin = new Thickness(8, 8, 8, 6) });

        var filter = BuildSearchField(Tr("Найти чат"), 34);
        var filterRow = new Grid { ColumnSpacing = 6, Margin = new Thickness(2, 0, 2, 2) };
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sourceFilterBox = filter.Box;
        _sourceFilterBox.TextChanged += (_, _) => RenderSourceTree();
        filterRow.Children.Add(filter.Host);
        _createChannel = new Button { Content = Icon("\uE710", 13), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17) };
        AutomationProperties.SetName(_createChannel, Tr("Создать канал"));
        ToolTipService.SetToolTip(_createChannel, Tr("Создать закрытый канал: плейлист, галерею, папку с файлами или ленту"));
        _createChannel.Click += (_, _) => _ = CreateChannelsAsync();
        Grid.SetColumn(_createChannel, 1);
        filterRow.Children.Add(_createChannel);
        topNav.Children.Add(filterRow);
        topNav.Children.Add(BuildChatListPicker());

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
        (_updateButton.Parent as Panel)?.Children.Remove(_updateButton);
        _updateButton.Style = AccentButtonStyle;
        foot.Children.Add(_updateButton);
        foot.Children.Add(NavButton("settings", "\uE713", Tr("Настройки"), () => Navigate(new NavLocation(NavKind.Settings))));
        Grid.SetRow(foot, 3);
        sidebar.Children.Add(foot);
        ApplyActiveNavHighlight();

        Grid.SetColumn(sidebar, 0);
        _layout.Children.Add(sidebar);

        // Main Workspace
        var main = new Grid();
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_playerHost, 2);
        main.Children.Add(_playerHost);

        var top = new StackPanel { Margin = new Thickness(24, 12, 32, 6), Spacing = 10 };

        _status.Text = IsSignedOut ? Tr("Вы не вошли в Telegram") : "";
        _status.FontSize = 12;
        _status.Foreground = ThemeBrush("MutedBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.MaxWidth = 340;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(BuildNavigationBar());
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

        ShowNewsButton();
        _topNavButtons["archive"].Button.Visibility = _showsArchive && _sourceTree?.ArchiveChats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyActiveNavHighlight();
        if (_createChannel is not null)
            _createChannel.Visibility = _sourceTree is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateChatListPicker();
        _sourceTreeHost.Children.Clear();
        var before = _treeKeys;
        _treeKeys = [];
        _isNewInTree = key => _treeKeys.Add(key) && before.Count > 0 && !before.Contains(key);
        if (_sourceTree is null)
        {
            _sourceTreeHost.Children.Add(new TextBlock
            {
                Text = Tr("Чаты появятся после входа в Telegram"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = ThemeBrush("MutedBrush"),
                Margin = new Thickness(10, 6, 8, 0)
            });
            return;
        }

        var filter = _sourceFilterBox?.Text.Trim() ?? string.Empty;
        // One list, so that no chat stands here twice. A search goes past the choice above it.
        var savedId = _telegramService?.SavedMessagesChatId ?? 0;
        var list = ChatLists.Choose(_sourceTree, _chatList, savedId);
        var archived = _sourceTree.ArchiveChats.Select(c => c.Id).ToHashSet();
        foreach (var chat in filter.Length > 0 ? ChatLists.Find(_sourceTree, filter, savedId) : ChatLists.Pick(_sourceTree, list, savedId))
            AddChatTreeNode(chat, new NavLocation(NavKind.Chat, filter.Length == 0 ? list : archived.Contains(chat.Id) ? ChatLists.Archive : ChatLists.All, chat.Id));

        if (_sourceTreeHost.Children.Count == 0)
        {
            _sourceTreeHost.Children.Add(new TextBlock
            {
                Text = filter.Length > 0 ? Tr("Ничего не найдено") : Tr("Здесь пока нет чатов."),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = ThemeBrush("MutedBrush"),
                Margin = new Thickness(10, 8, 8, 0)
            });
        }
    }

    private void AddChatTreeNode(TelegramChat chat, NavLocation location)
    {
        if (_sourceTreeHost is null)
            return;

        var title = location.List == ChatLists.Archive ? Tr($"{chat.Title} (архив)") : chat.Title;
        if (!chat.IsForum)
        {
            _sourceTreeHost.Children.Add(TreeItemButton(NavKeyOf(location), BuildRowAvatar(chat), title, 0, () => Navigate(location), isKept: _offline.Sets.Any(s => s.ChatId == chat.Id)));
            return;
        }

        var expanded = _expandedForumChatIds.Contains(chat.Id);
        _sourceTreeHost.Children.Add(TreeItemButton(NavKeyOf(location), BuildRowAvatar(chat), title, 0,
            () => Navigate(location), expanded ? "\uE70D" : "\uE76C", () => ToggleForum(chat)));

        if (expanded && _forumTopicsCache.TryGetValue(chat.Id, out var topics))
        {
            foreach (var topic in topics)
            {
                var topicLocation = location with { Kind = NavKind.Topic, TopicId = topic.ForumTopicId };
                _sourceTreeHost.Children.Add(TreeItemButton(NavKeyOf(topicLocation), null, topic.Name, 20, () => Navigate(topicLocation),
                    isKept: _offline.Sets.Any(s => s.ChatId == chat.Id && s.TopicId == topic.ForumTopicId)));
            }
        }
    }

    private FrameworkElement TreeItemButton(string navKey, FrameworkElement? picture, string label, int leftIndent, Action action, string? chevronGlyph = null, Action? toggle = null, bool isKept = false)
    {
        var isActive = string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal);
        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9)
        };

        var grid = NavRow(b, isActive, new Thickness(8 + leftIndent, 5, 8, 5));
        grid.ColumnSpacing = 8; grid.MinHeight = 32;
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

        if (picture is null)
        {
            picture = Icon("\uE8BD", 14, isActive ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush")); // A topic has no photo.
            picture.Margin = new Thickness(0, 1, 0, 0);
        }
        Grid.SetColumn(picture, col++);
        grid.Children.Add(picture);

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
        if (isKept)
        {
            var mark = Icon("\uE896", 11, ThemeBrush("AccentBrush"));
            ToolTipService.SetToolTip(mark, Tr("Доступно без интернета"));
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(mark, col + 1);
            grid.Children.Add(mark);
            text.MaxWidth -= 20;
        }

        b.Content = grid;
        void Highlight(object sender, PointerRoutedEventArgs e)
        {
            if (!string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal))
                grid.Background = ThemeBrush("HoverBrush");
        }
        void Calm(object sender, PointerRoutedEventArgs e)
        {
            grid.Background = string.Equals(_selectedNavKey, navKey, StringComparison.Ordinal)
                ? ThemeBrush("AccentSubtleBrush")
                : ThemeBrush("HoverOffBrush");
        }
        b.PointerEntered += Highlight;
        b.PointerExited += Calm;
        AutomationProperties.SetName(b, label);
        b.Click += (_, _) => action();
        // What has just been unfolded comes out from under its folder.
        var isNew = _isNewInTree($"{navKey}/{leftIndent}") && leftIndent > 0;
        if (chevronGlyph is null || toggle is null)
        {
            if (isNew)
                Motion.Enter(b, fromY: -10);
            return b;
        }

        // The name opens the folder, the chevron only expands it.
        var chevron = Quiet(new Button
        {
            Content = Icon(chevronGlyph, 10, ThemeBrush("SubtleTextBrush")),
            Width = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(13 + leftIndent, 3, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(0)
        });
        AutomationProperties.SetName(chevron, Tr($"Раскрыть или свернуть «{label}»"));
        chevron.Click += (_, _) => toggle();
        // It lies on the row: the row must not go dark when the pointer gets to it.
        chevron.PointerEntered += Highlight;
        chevron.PointerExited += Calm;
        var host = new Grid();
        host.Children.Add(b);
        host.Children.Add(chevron);
        if (isNew)
            Motion.Enter(host, fromY: -10);
        return host;
    }

    // The row paints itself: the button's own hover colour would cover the selection under the pointer.
    private Grid NavRow(Button button, bool isActive, Thickness padding)
    {
        var clear = new SolidColorBrush(Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
            button.Resources[$"ButtonBackground{state}"] = clear;
        return new Grid
        {
            Padding = padding,
            CornerRadius = button.CornerRadius,
            Background = ThemeBrush(isActive ? "AccentSubtleBrush" : "HoverOffBrush"),
            BackgroundTransition = Motion.Hover()
        };
    }

    private Button NavButton(string navKey, string iconGlyph, string label, Action action)
    {
        var isActive = IsActiveNav(navKey);
        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9)
        };

        var grid = NavRow(b, isActive, new Thickness(8, 8, 8, 8));
        grid.ColumnSpacing = 10; grid.MinHeight = 38;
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
            if (!IsActiveNav(navKey))
                grid.Background = ThemeBrush("HoverBrush");
        };
        b.PointerExited += (_, _) =>
        {
            grid.Background = IsActiveNav(navKey)
                ? ThemeBrush("AccentSubtleBrush")
                : ThemeBrush("HoverOffBrush");
        };
        AutomationProperties.SetName(b, label);
        b.Click += (_, _) => action();
        _topNavButtons[navKey] = (b, indicator, icon, text);
        return b;
    }

    // A chat opened from the archive has no row in the sidebar, so the archive itself stays marked.
    private bool IsActiveNav(string key) =>
        string.Equals(_selectedNavKey, key, StringComparison.Ordinal) || key == "archive" && _history.Current.List == ChatLists.Archive;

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
        var isSignedOut = IsSignedOut;
        foreach (var (key, pair) in _topNavButtons)
        {
            var active = IsActiveNav(key);
            ((Grid)pair.Button.Content).Background = active ? ThemeBrush("AccentSubtleBrush") : ThemeBrush("HoverOffBrush");
            pair.Indicator.Opacity = active ? 1 : 0;
            pair.Icon.Foreground = active ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush");
            pair.Label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            var isLocked = isSignedOut && key is not ("home" or "settings");
            if (isLocked)
                pair.Label.Foreground = ThemeBrush("MutedBrush");
            else
                pair.Label.ClearValue(TextBlock.ForegroundProperty);
            ToolTipService.SetToolTip(pair.Button, isLocked ? Tr("Откроется после входа в Telegram") : null);
        }
        if (_sourceFilterBox is not null)
            _sourceFilterBox.IsEnabled = !isSignedOut;
    }

    /// <summary>The app logo: a folder with a paper plane cut out of it, so it fits any theme and background.</summary>
    private FrameworkElement BuildLogo(double width)
    {
        const string folder = "M5,3 H17 A4,4 0 0 1 19.9,4.2 L23.5,8 H43 A5,5 0 0 1 48,13 V34 A5,5 0 0 1 43,39 H5 A5,5 0 0 1 0,34 V8 A5,5 0 0 1 5,3 Z";
        const string plane = "M36,12 L10,21 20,25 Z M36,12 L23,27 30,34 Z M20,25 L23,27 21,32 Z"; // As in assets\app.ico.
        static Geometry Parse(string data) =>
            (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data);

        var planeGeometry = Parse(plane);
        var shape = new GeometryGroup { FillRule = FillRule.EvenOdd };
        shape.Children.Add(Parse(folder));
        shape.Children.Add(planeGeometry);

        var logo = new Viewbox
        {
            Width = width,
            Child = new Microsoft.UI.Xaml.Shapes.Path { Data = shape, Fill = ThemeBrush("AccentBrush"), Width = 48, Height = 42 }
        };
        AutomationProperties.SetName(logo, "TG-Media");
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

    /// <summary>A button without a background of its own: it only gets a veil under the pointer.</summary>
    private Button Quiet(Button button)
    {
        button.Background = ThemeBrush("HoverOffBrush");
        button.Resources["ButtonBackgroundDisabled"] = ThemeBrush("HoverOffBrush");
        SetHover(button, "HoverBrush", "PressBrush");
        return button;
    }

    private void SetHover(Button button, string brush, string? pressed = null)
    {
        button.Resources["ButtonBackgroundPointerOver"] = ThemeBrush(brush);
        button.Resources["ButtonBackgroundPressed"] = ThemeBrush(pressed ?? brush);
    }

    private static Style AccentButtonStyle => (Style)Application.Current.Resources["AccentPillButtonStyle"];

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
        // A veil with a drop of the accent: it is seen on any surface.
        if (key == "HoverBrush" && !_accessibility.HighContrast)
            return ToColor(ColorThemes.Mix(_darkTheme ? 0xDCE6F5u : 0x1B2A44u, ToRgb(Accent(255)), 0.3), _darkTheme ? (byte)0x1A : (byte)0x14);
        if (key == "HoverBrush")
            return ResolveColor("SubtleBrush");
        // The same colour, only transparent. Colors.Transparent is a transparent white: fading from it flashes.
        if (key == "HoverOffBrush")
            return ResolveColor("HoverBrush") with { A = 0 };
        if (key == "PressBrush")
            return _accessibility.HighContrast ? ResolveColor("HoverBrush") : ResolveColor("HoverBrush") with { A = _darkTheme ? (byte)0x2A : (byte)0x22 };
        // Under the pointer on something that is SubtleBrush itself.
        if (key == "SubtleHoverBrush")
        {
            var (subtle, veil) = (ResolveColor("SubtleBrush"), ResolveColor("HoverBrush"));
            return _accessibility.HighContrast ? subtle : ToColor(ColorThemes.Mix(ToRgb(subtle), ToRgb(veil), veil.A / 255.0));
        }

        if (!_accessibility.HighContrast)
        {
            switch (key)
            {
                case "AccentBrush": return Accent(255);
                case "AccentSubtleBrush": return Accent(_darkTheme ? (byte)0x33 : (byte)0x1F);
                case "AccentStrongBgBrush": return Accent(_darkTheme ? (byte)0x4D : (byte)0x33);
                case "WindowBrush" when _micaEnabled && _colorTheme.FollowsWindows: return Colors.Transparent;
                case "WindowBrush" when _micaEnabled: return ToColor(_colorTheme.Surface("CanvasBrush", _darkTheme) ?? 0, 0xD0); // Mica shines through.
            }
            if (_colorTheme.Surface(key, _darkTheme) is { } surface)
                return ToColor(surface, key == "SidebarBrush" && _micaEnabled ? (byte)0xCC : (byte)255);
        }
        if (key == "WindowBrush")
        {
            key = "CanvasBrush";
            if (!_accessibility.HighContrast && _colorTheme.Surface(key, _darkTheme) is { } canvas)
                return ToColor(canvas);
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

    // For the Windows theme the same shades WinUI uses for AccentFillColorDefault in each mode.
    private Windows.UI.Color Accent(byte alpha)
    {
        var color = _colorTheme.FollowsWindows
            ? _uiSettings.GetColorValue(_darkTheme ? UIColorType.AccentLight2 : UIColorType.AccentDark1)
            : ToColor(_colorTheme.Accent(_darkTheme));
        color.A = alpha;
        return color;
    }

    private static uint ToRgb(Windows.UI.Color color) => (uint)(color.R << 16 | color.G << 8 | color.B);

    private static Windows.UI.Color ToColor(uint rgb, byte alpha = 255) =>
        Microsoft.UI.ColorHelper.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private void ShowConnect(string? message = null)
    {
        _showingSettings = false;
        ShowWorkspaceHost(false);
        SetSelectedNav("home");
        ResetQrUiState();
        _content.Children.Clear();

        var hero = new Border
        {
            Background = ThemeBrush("AccentSubtleBrush"),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(26)
        };
        var heroGrid = new Grid();
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var copy = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 680 };
        copy.Children.Add(new TextBlock
        {
            Text = Tr("Файлы из ваших чатов Telegram"),
            FontSize = 23,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        copy.Children.Add(new TextBlock
        {
            Text = Tr("Фото, видео, музыка и документы из ваших каналов, групп и личных чатов. Слушайте треки подряд или радио, которое подбирает музыку из ваших каналов."),
            FontSize = 14,
            Foreground = ThemeBrush("SecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21
        });

        if (_telegramService is null)
            copy.Children.Add(new TextBlock
            {
                Text = _vm.HasCredentials()
                    ? Tr("TG-Media работает через Telegram API, но это не официальная программа Telegram.")
                    : Tr("Для входа нужны ключи api_id и api_hash с сайта my.telegram.org. Как их получить, написано на следующем шаге."),
                FontSize = 13,
                Foreground = ThemeBrush("MutedBrush"),
                TextWrapping = TextWrapping.Wrap
            });

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var connect = new Button
        {
            Content = _telegramService is not null && IsSignedOut ? Tr("Продолжить вход") : _vm.HasSession() ? Tr("Настройки подключения") : Tr("Войти в Telegram"),
            Style = AccentButtonStyle,
            Padding = new Thickness(16, 10, 16, 10)
        };
        connect.Click += async (_, _) =>
        {
            Navigate(new NavLocation(NavKind.Settings));
            if (_telegramService is null && _vm.HasCredentials() && _settingsApiId is not null && _settingsApiHash is not null && _settingsResult is not null)
                await ConnectTelegramAsync(_settingsApiId, _settingsApiHash, _settingsResult);
        };
        if (message is null)
            connect.Loaded += (_, _) => connect.Focus(FocusState.Programmatic);
        actionsRow.Children.Add(connect);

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
        hero.SizeChanged += (_, e) =>
        {
            // The text comes first: the picture shrinks, then goes.
            icon.Visibility = e.NewSize.Width < 480 ? Visibility.Collapsed : Visibility.Visible;
            icon.Width = icon.Height = e.NewSize.Width < 700 ? 120 : 156;
            icon.Margin = e.NewSize.Width < 700 ? new Thickness(24, 0, 0, 0) : new Thickness(32);
        };
        _content.Children.Add(hero);

        if (!string.IsNullOrWhiteSpace(message))
            AddNotice(message);

    }

    private async Task RenderExplorerWorkspaceAsync(
        bool isGlobalSearch,
        TelegramChat? chat,
        TelegramForumTopic? topic,
        PageState? restore,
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
        List<ChatMode> Modes() => isGlobalSearch ? [ChatMode.Feed, ChatMode.Files, ChatMode.Gallery, ChatMode.Playlist] : _modeOrder;
        var queueKey = modeKey; // None for the search of all chats: results of one search must not change a queue made from another.
        var chatMode = isGlobalSearch ? ChatModes.OfSearch(restore) : ChatModes.Of(_chatModes, modeKey, Modes());
        var modeTabs = new ContentControl();
        var listenButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var chatMenu = new Button { Content = Icon("\uE712", 15), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17) };
        AutomationProperties.SetName(chatMenu, Tr("Ещё действия с чатом"));
        ToolTipService.SetToolTip(chatMenu, Tr("Ещё действия с чатом"));
        var modeRow = new Grid();
        var modeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { listenButtons, chatMenu } };
        _onOfflineChanged = null;
        if (chat is not null || isGlobalSearch)
        {
            modeRow.Children.Add(modeTabs);
            modeRow.Children.Add(modeButtons);
            modeRow.SizeChanged += (_, _) => FitModeRow();
            AddRow(modeRow, GridLength.Auto);
        }

        // 1. Toolbar (Search, Type Filter, Sort, View Mode) — unified height & rounded corners
        const double toolbarHeight = 38;
        var toolbar = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var (searchHost, searchBox, searchBtn) = BuildSearchField(isGlobalSearch
            ? Tr("Найти чат, пост или файл")
            : (topic is null ? Tr("Найти файл в этом чате: имя или подпись, затем Enter") : Tr("Найти файл в этом топике: имя или подпись, затем Enter")), toolbarHeight);
        toolbar.Children.Add(searchHost);
        var filePlaceholder = searchBox.PlaceholderText;

        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var viewModeBox = BuildViewModeBox();
        toolbar.Children.Add(filters);
        Action? fitFilters = null;
        toolbar.SizeChanged += (_, e) =>
        {
            // In a narrow window the search field gets a line of its own instead of disappearing.
            var narrow = e.NewSize.Width < 820;
            filters.Spacing = narrow ? 6 : 8;
            fitFilters?.Invoke();
            Grid.SetColumnSpan(searchHost, narrow ? 2 : 1);
            Grid.SetRow(filters, narrow ? 1 : 0);
            Grid.SetColumn(filters, narrow ? 0 : 1);
            Grid.SetColumnSpan(filters, narrow ? 2 : 1);
        };

        var typeFilter = new ComboBox
        {
            Width = 156,
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            SelectedIndex = 0
        };
        foreach (var opt in new[] { Tr("Все файлы"), Tr("Документы"), Tr("Фото и видео"), Tr("Аудио") })
            typeFilter.Items.Add(opt);
        var duplicatesIndex = -1;
        if (chat is not null)
        {
            duplicatesIndex = typeFilter.Items.Count;
            typeFilter.Items.Add(Tr("Повторы"));
        }
        filters.Children.Add(typeFilter);

        var sortBox = new ComboBox
        {
            Width = 166,
            Height = toolbarHeight,
            MinHeight = toolbarHeight,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            SelectedIndex = _sortIndex
        };
        foreach (var opt in new[]
        {
            Tr("Сначала новые"),
            Tr("Сначала старые"),
            Tr("Имя (А → Я)"),
            Tr("Имя (Я → А)"),
            Tr("Сначала большие"),
            Tr("Сначала маленькие"),
            Tr("По типу")
        })
            sortBox.Items.Add(opt);
        filters.Children.Add(sortBox);

        filters.Children.Add(viewModeBox);
        // Long choices end in "…" when the boxes shrink.
        typeFilter.ItemTemplate = sortBox.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding}' TextTrimming='CharacterEllipsis'/></DataTemplate>");
        fitFilters = () =>
        {
            var narrow = toolbar.ActualWidth < 820;
            var shown = new[] { (Box: typeFilter, Full: 156.0, Part: 11), (Box: sortBox, Full: 166.0, Part: 14) }.Where(b => b.Box.Visibility == Visibility.Visible).ToList();
            if (toolbar.ActualWidth <= 0 || shown.Count == 0)
                return;
            var fullView = viewModeBox.Visibility == Visibility.Collapsed ? 0 : narrow ? 140 : 168;
            var (view, share) = narrow ? NarrowColumns.Filters(toolbar.ActualWidth, shown.Select(b => b.Full).ToList(), fullView, filters.Spacing) : (fullView, 1);
            if (view > 0)
                viewModeBox.Width = view;
            // What is left is divided by the length of the usual texts: "All files" is shorter than "Newest first".
            var left = share * shown.Sum(b => b.Full);
            foreach (var (box, full, part) in shown)
            {
                box.Width = share >= 1 ? full : Math.Floor(left * part / shown.Sum(b => b.Part));
                if (share >= 1)
                    box.ClearValue(Control.PaddingProperty);
                else
                    box.Padding = new Thickness(8, 5, 0, 7); // 4 less on the left than the style has.
            }
        };
        AddRow(toolbar, GridLength.Auto);
        var tag = restore?.Tag; // The one the files are filtered by.
        var tagHost = new Border();
        AddRow(tagHost, GridLength.Auto);
        if (isGlobalSearch)
            AddRow(BuildFoundChats(searchBox, searchBtn, ct), GridLength.Auto);
        _searchBox = searchBox;

        // Files, pictures and music have no posts, so an advertisement of a channel stands under them. In a bot it stands above the chat in every mode: a rule of Telegram.
        var adHost = new Border { Margin = new Thickness(0, 4, 0, 10), Visibility = Visibility.Collapsed };
        var isBot = chat is { IsBot: true };
        if (isBot)
            AddRow(adHost, GridLength.Auto);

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
        Motion.FadeIn(emptyText);
        listHost.Children.Add(emptyText);
        // Only for a wait that is felt: a line that flashes for a moment is worse than none.
        var loadingBar = new ProgressBar { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(loadingBar, Tr("Загружаем…"));
        Motion.FadeIn(loadingBar);
        Motion.FadeOut(loadingBar);
        var loadingDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        loadingDelay.Tick += (_, _) =>
        {
            loadingDelay.Stop();
            if (!ct.IsCancellationRequested)
                (loadingBar.IsIndeterminate, loadingBar.Visibility) = (true, Visibility.Visible);
        };
        AddRow(listHost, new GridLength(1, GridUnitType.Star));
        if (!isBot)
            AddRow(adHost, GridLength.Auto);

        // 3. Status bar. Its height is constant, so selecting a file never moves the list under the pointer.
        var statusBar = new Grid { Height = 40, ColumnSpacing = 12, BorderBrush = ThemeBrush("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 0) };
        statusBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var selectionLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(selectionLabel, "SelectionSummary");
        selectionLabel.Visibility = Visibility.Collapsed;
        // On the left, far from the buttons for the chosen files: it takes the chat, not the choice.
        var statusStart = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { selectionLabel } };
        statusBar.Children.Add(statusStart);
        Action? labelOffline = null;
        int OfflineRoom() => _selectedItems.Count > 0 ? 0 : statusBar.ActualWidth is > 0 and < 760 ? 1 : 2;
        var infoLine = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(infoLine, "StatusText");
        Grid.SetColumn(infoLine, 1);
        statusBar.Children.Add(infoLine);

        var statusButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var loadMoreBtn = new Button { Content = Tr("Загрузить ещё"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        var exportBtn = new Button { Content = Tr("Сохранить в папку…"), Style = AccentButtonStyle, Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        statusButtons.Children.Add(loadMoreBtn);
        var forwardBtn = new Button { Content = Tr("Отправить в чат…"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        statusButtons.Children.Add(forwardBtn);
        Motion.FadeIn(forwardBtn);
        var markBtn = new Button { Content = Tr("Отметить лишние"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        ToolTipService.SetToolTip(markBtn, Tr("В каждой группе останется одна копия: самая большая, а среди равных самая старая"));
        statusButtons.Children.Add(markBtn);
        var deleteBtn = new Button { Content = Tr("Удалить…"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Visibility = Visibility.Collapsed };
        statusButtons.Children.Add(deleteBtn);
        statusButtons.Children.Add(exportBtn);
        Motion.FadeIn(exportBtn);
        Grid.SetColumn(statusButtons, 2);
        statusBar.Children.Add(statusButtons);
        statusBar.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 760;
            forwardBtn.Content = narrow ? Tr("Отправить…") : Tr("Отправить в чат…");
            exportBtn.Content = narrow ? Tr("Сохранить…") : Tr("Сохранить в папку…");
            labelOffline?.Invoke();
        };
        AddRow(statusBar, GridLength.Auto);

        long nextFromMessageId = 0;
        var nextGlobalOffset = string.Empty;
        var hasMore = true;
        var isFetching = false;
        var stoppedLoading = false;
        var isLocal = false; // No connection: only what is kept on this PC is shown.
        var searched = string.Empty;
        var wasSearched = false;
        var loadedKeys = new HashSet<(long, long, int)>();

        IReadOnlyList<TelegramMediaItem> shown = [];
        List<List<TelegramMediaItem>> duplicates = [];
        var pageRequests = new LatestRequest(ct);
        CheckBox? headerCheck = null;
        TelegramMediaItem? picked = null; // The file of the feed whose menu is being built.
        var feed = chat is null && !isGlobalSearch ? null : new FeedView(this, OpenFromFeed, ShowFeedMenu, (element, item) => MakeDraggable(element, item), ct) { Info = infoLine };
        if (feed is not null)
            listHost.Children.Insert(1, feed.View);
        listHost.Children.Add(loadingBar);

        List<TelegramMediaItem> SelectedFiles() => chatMode == ChatMode.Feed ? picked is null ? [] : [picked] : fileList.SelectedItems.Cast<TelegramMediaItem>().ToList();

        void UpdateSelection()
        {
            _selectedItems.Clear();
            foreach (var item in SelectedFiles())
                _selectedItems[(item.ChatId, item.MessageId, item.FileId)] = item;

            var count = _selectedItems.Count;
            selectionLabel.Text = count == 0
                ? string.Empty
                : Tr($"Выбрано: {count} · {FormatSize(_selectedItems.Values.Sum(x => Math.Max(0, x.Size)))}");
            selectionLabel.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            labelOffline?.Invoke();
            exportBtn.Visibility = selectionLabel.Visibility;
            forwardBtn.Visibility = ShowsDuplicates() ? Visibility.Collapsed : exportBtn.Visibility;
            deleteBtn.Visibility = ShowsDuplicates() ? exportBtn.Visibility : Visibility.Collapsed;
            if (headerCheck is not null)
                headerCheck.IsChecked = count == 0 ? false : count == fileList.Items.Count ? true : null;
        }

        SortOption CurrentSort() => (SortOption)Math.Max(0, sortBox.SelectedIndex);

        bool ShowsTable() => chatMode == ChatMode.Files && _viewMode == ExplorerViewMode.Table;

        bool ShowsDuplicates() => chatMode == ChatMode.Files && typeFilter.SelectedIndex == duplicatesIndex && duplicatesIndex > 0;

        // Groups stand in the chosen order by the file that stays, and inside a group that file is the first.
        IReadOnlyList<FileSection>? FindDuplicates(ref List<TelegramMediaItem> sorted)
        {
            var place = sorted.Select((item, i) => (item.Key, i)).ToDictionary(x => x.Key, x => x.i);
            duplicates = Duplicates.Find(sorted.Where(i => i.IsPlayable).ToList(), i =>
            {
                var (title, performer) = ChatModes.TrackText(i.Name, i.PerformerOrTitle);
                return new FileTraits(i.FileId, i.Kind, i.Extension, i.Name, i.Size, i.DurationSeconds, performer, title, i.Date);
            }).OrderBy(g => place[g[0].Key]).ToList();
            sorted = duplicates.SelectMany(g => g).ToList();
            var sections = new List<FileSection>();
            var start = 0;
            foreach (var group in duplicates)
            {
                sections.Add(new FileSection(start, Tr($"Копий: {group.Count} · лишнее {FormatSize(group.Skip(1).Sum(i => Math.Max(0, i.Size)))}")));
                start += group.Count;
            }
            return sections;
        }

        void RenderItems()
        {
            markBtn.Visibility = Visibility.Collapsed;
            if (chatMode == ChatMode.Feed)
            {
                shown = feed!.Files;
                emptyText.Text = isGlobalSearch && !wasSearched ? Tr("Введите слово: найдутся чаты, посты и файлы из всех чатов.")
                    : isGlobalSearch ? Tr("Постов с такими словами нет. Посмотрите в других категориях.")
                    : searched.Trim().Length > 0 || tag is not null ? Tr("Ничего не найдено.") : Tr("Здесь пока нет сообщений.");
                emptyText.Visibility = feed.PostCount == 0 && !isFetching ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            var sorted = FileSorting.Sort(_loadedItems, CurrentSort());
            var groups = ShowsDuplicates() ? FindDuplicates(ref sorted) : null;
            markBtn.Visibility = groups is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            RenderHeader();
            shown = sorted;
            fileList.SetItems(sorted, groups ?? (chatMode == ChatMode.Gallery && CurrentSort() is SortOption.DateDesc or SortOption.DateAsc
                ? ChatModes.Months(sorted.Select(i => i.Date.LocalDateTime).ToList())
                : null));
            var playable = chatMode == ChatMode.Playlist ? sorted.Where(i => i.IsPlayable).ToList() : [];
            foreach (var button in listenButtons.Children.OfType<Button>())
                button.IsEnabled = playable.Count > 0;
            // The queue grows with the page it came from, but never shrinks because a page is still loading or is filtered.
            if (chatMode == ChatMode.Playlist && queueKey is not null && queueKey == _queueSource && tag is null && string.IsNullOrWhiteSpace(searchBox.Text) &&
                (!hasMore || playable.Count >= _queue.Items.Count) && _queue.Update(playable))
            {
                _queueTail = Tail();
                UpdatePlayerButtons();
            }
            emptyText.Text = isGlobalSearch && string.IsNullOrWhiteSpace(searchBox.Text)
                ? Tr("Введите слово: найдутся чаты, посты и файлы из всех чатов.")
                : isGlobalSearch ? Tr("Здесь ничего не нашлось. Посмотрите в других категориях.")
                : !string.IsNullOrWhiteSpace(searchBox.Text) ? Tr("Файлов не найдено.")
                : tag is not null ? Tr("Файлов с этой меткой здесь нет.")
                : chatMode == ChatMode.Gallery ? Tr("Здесь нет фото и видео.")
                : _telegramService is { IsOffline: true } && !isLocal ? Tr("Нет связи с Telegram.")
                : chatMode == ChatMode.Playlist ? Tr("Здесь нет музыки.")
                : ShowsDuplicates() ? hasMore ? Tr("Среди загруженного повторов нет.") : Tr("Повторов не нашлось.")
                : typeFilter.SelectedIndex > 0 ? Tr("Таких файлов здесь нет.")
                : Tr("Здесь пока нет файлов.");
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
            ToolTipService.SetToolTip(headerCheck, Tr("Выбрать все загруженные файлы (Ctrl+A)"));
            AutomationProperties.SetName(headerCheck, Tr("Выбрать все загруженные файлы"));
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

            AddColumn(1, isGlobalSearch ? Tr("Имя файла / Чат") : Tr("Имя файла"), SortOption.NameAsc, SortOption.NameDesc, () => ToggleSort(SortOption.NameAsc, SortOption.NameDesc));
            AddColumn(2, Tr("Тип"), SortOption.KindAsc, SortOption.KindAsc, () => sortBox.SelectedIndex = (int)SortOption.KindAsc);
            AddColumn(3, Tr("Размер"), SortOption.SizeAsc, SortOption.SizeDesc, () => ToggleSort(SortOption.SizeAsc, SortOption.SizeDesc));
            AddColumn(4, Tr("Дата"), SortOption.DateAsc, SortOption.DateDesc, () => ToggleSort(SortOption.DateAsc, SortOption.DateDesc));
            headerHost.Child = header;
        }

        FileListAppearance CurrentAppearance() => chatMode switch
        {
            ChatMode.Gallery => new(GalleryTileSizes[_gallerySize], 0, 2, VerticalAlignment.Top, e => BuildPhotoTile((TelegramMediaItem)e), HeaderHeight: 44),
            ChatMode.Playlist => new(0, 54, 2, VerticalAlignment.Center, e => BuildTrackRow((TelegramMediaItem)e)),
            _ => AppearanceOf(_viewMode) with { HeaderHeight = ShowsDuplicates() ? 44 : 0 }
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

        // The cache may have been cleaned and the kept files removed since the list was loaded.
        bool IsHere(TelegramMediaItem item) => IsKept(item) || item.IsDownloaded && File.Exists(item.LocalPath);

        FontIcon DownloadedMark(TelegramMediaItem item, Brush? brush = null)
        {
            var mark = Icon("\uE896", 11, brush ?? ThemeBrush("AccentBrush"));
            var text = IsKept(item) ? Tr("Скачано для работы без интернета") : Tr("Есть на этом компьютере");
            AutomationProperties.SetName(mark, text);
            ToolTipService.SetToolTip(mark, text);
            return mark;
        }

        // Icon and name of a row: the part that can be dragged out of the window.
        Grid NameCell(TelegramMediaItem item, double iconSize, TextBlock? secondLine)
        {
            var cell = new Grid { ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Colors.Transparent) };
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cell.Children.Add(Icon(GetMediaGlyph(item.Kind), iconSize, ThemeBrush("AccentBrush")));

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            if (secondLine is not null)
                text.Children.Add(secondLine);
            Grid.SetColumn(text, 1);
            cell.Children.Add(text);

            if (IsHere(item))
            {
                var mark = DownloadedMark(item);
                Grid.SetColumn(mark, 2);
                cell.Children.Add(mark);
            }
            if (item.Kind == "Аудио")
            {
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var mine = BuildMyAudioButton(item, 28);
                Grid.SetColumn(mine, 3);
                cell.Children.Add(mine);
            }
            AddTags(cell, item);
            return MakeDraggable(cell, item);
        }

        // In a column of its own after the others.
        void AddTags(Grid row, TelegramMediaItem item)
        {
            if (!IsSaved(item))
                return;
            var marks = BuildTagMarks([item]);
            Grid.SetColumn(marks, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(marks);
        }

        void AddTagsOnPicture(Grid picture, TelegramMediaItem item, HorizontalAlignment side, VerticalAlignment edge)
        {
            if (!IsSaved(item))
                return;
            var marks = BuildTagMarks([item], onPicture: true);
            (marks.HorizontalAlignment, marks.VerticalAlignment) = (side, edge);
            picture.Children.Add(marks);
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

        void SetLine(TextBlock line, params string[] parts)
        {
            line.Text = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
            line.Visibility = line.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        string SizeOrKind(TelegramMediaItem item) => item.Size > 0 ? FormatSize(item.Size) : Tr(item.Kind);

        UIElement BuildTableRow(TelegramMediaItem item)
        {
            // Under the name stand the size and the date, too, when their columns are hidden.
            var details = Muted("", 11);
            var row = TableGrid(hidden => SetLine(details,
                isGlobalSearch ? Tr($"Чат: {item.ChatTitle}") : "",
                hidden.Contains(3) && item.Size > 0 ? FormatSize(item.Size) : "",
                hidden.Contains(4) ? item.Date.LocalDateTime.ToString("dd.MM.yyyy") : "",
                item.Caption.ReplaceLineEndings(" ")));
            var name = NameCell(item, 18, details);
            ToolTipService.SetToolTip(name, $"{item.Name}\n{SizeOrKind(item)}\n{item.Date.LocalDateTime:dd.MM.yyyy HH:mm}" + (isGlobalSearch ? Tr($"\nЧат: {item.ChatTitle}") : ""));
            var cells = new FrameworkElement[]
            {
                name,
                Muted($"{Tr(item.Kind)} ({item.Extension})"),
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
            ToolTipService.SetToolTip(row, $"{item.Name}\n{SizeOrKind(item)}" + (isGlobalSearch ? Tr($"\nЧат: {item.ChatTitle}") : ""));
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
            var second = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
            second.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            second.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            second.Children.Add(Muted(isGlobalSearch ? $"{item.ChatTitle} · {SizeOrKind(item)}" : $"{item.Extension} · {SizeOrKind(item)}", 11));
            if (IsHere(item))
            {
                var mark = DownloadedMark(item);
                Grid.SetColumn(mark, 1);
                second.Children.Add(mark);
            }
            AddTags(second, item);
            text.Children.Add(second);
            Grid.SetColumn(text, 1);
            tile.Children.Add(text);
            if (item.Kind == "Аудио")
            {
                tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var mine = BuildMyAudioButton(item, 28);
                Grid.SetColumn(mine, 2);
                tile.Children.Add(mine);
            }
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
            if (IsHere(item))
            {
                card.Children.Add(new Border
                {
                    Child = DownloadedMark(item),
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = ThemeBrush("CardBrush"), // Readable on any cover.
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(6)
                });
            }
            if (item.Kind == "Аудио")
            {
                var mine = BuildMyAudioButton(item);
                mine.HorizontalAlignment = HorizontalAlignment.Right;
                mine.VerticalAlignment = VerticalAlignment.Bottom;
                mine.Margin = new Thickness(6);
                mine.Background = ThemeBrush("CardBrush"); // Readable on any cover.
                SetHover(mine, "SubtleBrush");
                card.Children.Add(mine);
            }
            AddTagsOnPicture(card, item, HorizontalAlignment.Left, VerticalAlignment.Bottom);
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
            // Every picture that was looked at is in the cache, so here only what was downloaded on purpose is marked.
            if (IsKept(item))
            {
                tile.Children.Add(new Border
                {
                    Child = DownloadedMark(item, new SolidColorBrush(Colors.White)),
                    Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(5, 3, 5, 3),
                    Margin = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom
                });
            }
            AddTagsOnPicture(tile, item, HorizontalAlignment.Right, VerticalAlignment.Top);
            ToolTipService.SetToolTip(tile, (string.IsNullOrWhiteSpace(item.Caption) ? item.Name : item.Caption) + $"\n{item.Date.LocalDateTime:dd.MM.yyyy HH:mm}");
            return MakeDraggable(tile, item);
        }

        UIElement BuildTrackRow(TelegramMediaItem item)
        {
            var isCurrent = IsCurrentTrack(item);
            var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);

            var row = new Grid { ColumnSpacing = 12 };
            foreach (var width in new[] { new GridLength(28), new GridLength(1, GridUnitType.Star), new GridLength(90), new GridLength(90), new GridLength(60), new GridLength(32) })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            var details = Muted("");
            var clock = item.DurationSeconds > 0 ? ChatModes.Clock(TimeSpan.FromSeconds(item.DurationSeconds)) : "";
            KeepNameReadable(row, 200, hidden => SetLine(details, performer, hidden.Contains(4) ? clock : ""), 2, 3, 4);

            var name = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Colors.Transparent) };
            name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cover = new Grid { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Background = ThemeBrush("AccentSubtleBrush") };
            cover.Children.Add(item.IsPlayable ? BuildTrackCover(item, 18) : item.IsStillLoading ? Icon("\uE916", 18, ThemeBrush("MutedBrush")) : Icon("\uE783", 18, ThemeBrush("WarningTextBrush")));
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
            if (!item.IsPlayable)
            {
                titleText.Foreground = ThemeBrush("MutedBrush");
                text.Children.Add(new TextBlock { Text = item.Problem, FontSize = 12, Foreground = ThemeBrush(item.IsStillLoading ? "MutedBrush" : "WarningTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
                ToolTipService.SetToolTip(name, item.Problem);
            }
            else
            {
                var second = new Grid { ColumnSpacing = 6 };
                if (IsHere(item))
                {
                    second.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    second.Children.Add(DownloadedMark(item));
                }
                second.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(details, second.ColumnDefinitions.Count - 1);
                second.Children.Add(details);
                text.Children.Add(second);
                ToolTipService.SetToolTip(name, string.Join("\n", new[] { title, performer, clock }.Where(t => t.Length > 0)));
            }
            Grid.SetColumn(text, 1);
            name.Children.Add(text);
            AddTags(name, item);

            var cells = new FrameworkElement[]
            {
                MakeDraggable(name, item),
                Muted(item.Size > 0 && item.IsPlayable ? FormatSize(item.Size) : "—"),
                Muted(item.Date.LocalDateTime.ToString("dd.MM.yyyy")),
                Muted(clock.Length > 0 ? clock : "—"),
                BuildMyAudioButton(item)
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

        // A channel may hold years of music: the playlist is loaded while scrolling, and whole only when it has been downloaded.
        bool WantsWholeChat() => chat is not null && chatMode != ChatMode.Feed && (FileSorting.NeedsWholeChat(CurrentSort()) || ShowsDuplicates() ||
            chatMode == ChatMode.Playlist && _offline.Find(chat.Id, topic?.ForumTopicId ?? 0, (int)MediaFilterKind.Audio) is { IsComplete: true });

        QueueTail? Tail() => chat is not null && hasMore && tag is null && !FileSorting.NeedsWholeChat(CurrentSort())
            ? new(chat.Id, topic?.ForumTopicId ?? 0, searched.Trim(), nextFromMessageId)
            : null;

        bool LoadsWholeChat() => WantsWholeChat() && !stoppedLoading;

        bool IsReturning() => restore is { } state && _loadedItems.Count < state.Count;

        void ShowTotals() => infoLine.Text = (isLocal ? Tr("Нет связи, показано скачанное · ") : "") + Totals();

        string Totals() => chatMode == ChatMode.Feed
            ? feed!.PostCount == 0 ? string.Empty : Tr($"Постов: {feed.PostCount}{(hasMore ? Tr(" · есть ещё") : "")}")
            : chatMode == ChatMode.Playlist && _loadedItems.Count > 0
            ? Tr($"Треков: {_loadedItems.Count(i => i.IsPlayable)} · {ChatModes.TotalTime(_loadedItems.Where(i => i.IsPlayable).Sum(i => (long)i.DurationSeconds))}{(hasMore ? Tr(" · есть ещё") : "")}")
            : ShowsDuplicates()
            ? (duplicates.Count == 0 ? Tr($"Проверено файлов: {_loadedItems.Count}") : Tr($"Групп: {duplicates.Count} · лишних файлов: {duplicates.Sum(g => g.Count - 1)} · {FormatSize(duplicates.Sum(g => g.Skip(1).Sum(i => Math.Max(0, i.Size))))}")) + (hasMore ? Tr(" · проверен не весь чат") : "")
            : _loadedItems.Count == 0
            ? (hasMore
                ? Tr("Среди загруженного ничего нет, дальше могут быть. Нажмите «Загрузить ещё».")
                : string.Empty)
            : hasMore && FileSorting.NeedsWholeChat(CurrentSort())
                ? Tr($"Отсортированы только загруженные файлы: {_loadedItems.Count}. Есть и другие.")
                : Tr($"Файлов: {_loadedItems.Count}{(hasMore ? Tr(" · есть ещё") : "")}");

        void UpdateLoadButton()
        {
            if (!isFetching)
            {
                loadingDelay.Stop();
                (loadingBar.IsIndeterminate, loadingBar.Visibility) = (false, Visibility.Collapsed);
            }
            else if (loadingBar.Visibility == Visibility.Collapsed && !loadingDelay.IsEnabled)
                loadingDelay.Start();
            var canStop = isFetching && LoadsWholeChat();
            loadMoreBtn.Content = canStop ? Tr("Остановить") : WantsWholeChat() ? Tr("Загрузить весь чат") : Tr("Загрузить ещё");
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
            if (restore is { } state)
                fileList.RestoreView(state.Top, state.Selected);
            restore = null;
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
                page = await service.SearchGlobalMediaAsync(nextGlobalOffset, GetSelectedFilter(), searched.Trim(), pageCt);
            else if (chat is not null)
            {
                var topicId = topic?.ForumTopicId ?? 0;
                var kept = tag is null && _offline.FilesOf(chat.Id, topicId).Count > 0; // Tags are not kept with the files.
                var request = kept && service.IsOffline ? null
                    : service.SearchChatMediaAsync(chat.Id, topicId, nextFromMessageId, GetSelectedFilter(), searchBox.Text.Trim(), pageCt, tag);
                if (request is null || !await service.AnswersAsync(request, pageCt))
                {
                    if (!kept)
                        throw new InvalidOperationException(tag is null ? Tr("Нет связи с Telegram. Без неё открываются только скачанные чаты.") : Tr("Нет связи с Telegram."));
                    isLocal = true;
                    page = new TelegramMediaPage(OfflineItems(chat.Id, topicId, GetSelectedFilter(), searchBox.Text.Trim()), 0, string.Empty, HasMore: false);
                }
                else
                {
                    page = await request;
                    page = page with { Items = page.Items.Select(WithLocalCopy).ToList() };
                }
            }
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
            if (chatMode == ChatMode.Feed)
            {
                await FetchFeedAsync(service, reset);
                return;
            }

            if (reset)
            {
                isFetching = false;
                stoppedLoading = false;
                isLocal = false;
                searched = searchBox.Text;
                wasSearched = true;
                if (searched != restore?.Query || typeFilter.SelectedIndex != restore.TypeIndex || tag != restore.Tag)
                    restore = null; // Something else is wanted already.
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
                ? Tr("Ищем по всем чатам…")
                : Tr("Загружаем файлы…");
            UpdateLoadButton();

            try
            {
                do
                {
                    if (await FetchPageAsync(service, pageCt) is not { } page)
                        return;
                    hasMore = page.HasMore;
                    _loadedItems.AddRange(page.Items.Where(i => loadedKeys.Add(i.Key)));
                    if (!hasMore || !LoadsWholeChat() && !IsReturning())
                        break;

                    // The list is not sorted again on every page: files would jump under the pointer.
                    if (_loadedItems.Count > 0 && !ShowsDuplicates() && (fileList.Items.Count == 0 || !FileSorting.NeedsWholeChat(CurrentSort())))
                        RenderItems();
                    infoLine.Text = (!LoadsWholeChat() ? Tr("Возвращаемся к месту, где вы были, файлов: ") : ShowsDuplicates() ? Tr("Ищем повторы, проверено файлов: ") : chatMode == ChatMode.Playlist ? Tr("Собираем плейлист, треков: ") : Tr("Для сортировки загружаем весь чат, файлов: ")) + _loadedItems.Count +
                                    (page.Items.Count > 0 ? Tr($", дошли до {page.Items[^1].Date.LocalDateTime:dd.MM.yyyy}…") : "…");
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
                infoLine.Text = _loadedItems.Count == 0 ? ex.Message : Tr($"{ex.Message} Загружено файлов: {_loadedItems.Count}.");
            }
        }

        async Task FetchFeedAsync(TelegramService service, bool reset)
        {
            if (reset)
            {
                stoppedLoading = false;
                searched = searchBox.Text;
                wasSearched = true;
                if (searched != restore?.Query || tag != restore.Tag)
                    restore = null;
                _loadedItems.Clear();
                loadedKeys.Clear();
                _selectedItems.Clear();
                nextFromMessageId = 0;
                nextGlobalOffset = string.Empty;
                hasMore = true;
                feed!.Clear();
                emptyText.Visibility = Visibility.Collapsed;
            }
            if (!hasMore)
                return;

            var pageCt = pageRequests.Begin();
            isFetching = true;
            infoLine.Text = isGlobalSearch ? Tr("Ищем по всем чатам…") : Tr("Загружаем ленту…");
            UpdateLoadButton();
            var problem = string.Empty;
            try
            {
                do
                {
                    if (isGlobalSearch)
                    {
                        var (found, nextOffset, moreFound) = await service.SearchPostsAsync(nextGlobalOffset, searched.Trim(), pageCt);
                        pageCt.ThrowIfCancellationRequested();
                        (nextGlobalOffset, hasMore) = (nextOffset, moreFound);
                        feed!.Add(found.Select(m => m.File is null ? m : m with { File = WithLocalCopy(m.File) }).ToList());
                        continue;
                    }
                    var request = service.GetFeedAsync(chat!.Id, topic?.ForumTopicId ?? 0, nextFromMessageId, searched.Trim(), pageCt, tag);
                    if (service.IsOffline || !await service.AnswersAsync(request, pageCt))
                        throw new InvalidOperationException(Tr("Нет связи с Telegram. Скачанные файлы видны в других режимах."));
                    var (messages, next, more) = await request;
                    pageCt.ThrowIfCancellationRequested();
                    (nextFromMessageId, hasMore) = (next, more);
                    feed!.Add(messages.Select(m => m.File is null ? m : m with { File = WithLocalCopy(m.File) }).ToList());
                }
                while (hasMore && restore is { } state && feed.Count < state.Count);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
            {
                if (pageCt.IsCancellationRequested)
                    return;
                stoppedLoading = true;
                problem = ex.Message;
            }
            isFetching = false;
            RenderItems();
            ShowTotals();
            UpdateLoadButton();
            if (problem.Length > 0)
            {
                infoLine.Text = problem;
                emptyText.Text = problem;
            }
            if (restore?.Top is { } top)
                feed.ScrollTo(top);
            restore = null;
        }

        void OpenFromFeed(TelegramMediaItem item)
        {
            if (_isBarActive && IsCurrentTrack(item))
                TogglePlay();
            else
                Open(shown.ToList().IndexOf(item));
        }

        void ShowFeedMenu(TelegramMediaItem item, FrameworkElement target, Windows.Foundation.Point at)
        {
            picked = item;
            BuildFileMenu(_filePage!, shown, shown.ToList().IndexOf(item)).ShowAt(target, at);
            picked = null; // The menu has taken it; the keys must not act on a file that is not marked in any way.
        }

        // Wire controls
        _onUsedTags = null;
        if (chat is { IsSavedMessages: true } && _telegramService is { IsPremium: true })
        {
            tagHost.Child = BuildTagFilter(() => tag, chosen =>
            {
                tag = chosen;
                _ = FetchNextPageAsync(reset: true);
            });
            _ = LoadUsedTagsAsync(ct);
        }
        searchBox.Text = restore?.Query ?? string.Empty;
        typeFilter.SelectedIndex = Math.Clamp(restore?.TypeIndex ?? 0, 0, typeFilter.Items.Count - 1);
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
                _ = FetchNextPageAsync(reset: true);
        };
        searchBtn.Click += (_, _) => _ = FetchNextPageAsync(reset: true);
        if (isGlobalSearch)
        {
            // Posts and files follow the chats, which are found at once, after a pause in typing.
            var typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            typing.Tick += (_, _) =>
            {
                typing.Stop();
                var text = searchBox.Text.Trim();
                if (!ct.IsCancellationRequested && text.Length >= 2 && !(wasSearched && text == searched.Trim()))
                    _ = FetchNextPageAsync(reset: true);
            };
            searchBox.TextChanged += (_, _) =>
            {
                typing.Stop();
                typing.Start();
            };
        }
        typeFilter.SelectionChanged += (_, _) =>
        {
            fileList.SetItems([]);
            fileList.SetAppearance(CurrentAppearance()); // Groups need room for their headings.
            _ = FetchNextPageAsync(reset: true);
        };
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
            if (index < 0)
                return;
            if (!shown[index].IsPlayable)
            {
                infoLine.Text = shown[index].Problem;
                return;
            }
            if (chatMode == ChatMode.Playlist)
                PlayFrom(shown, index, queueKey, Tail());
            else if (chatMode == ChatMode.Feed && IsAudioItem(shown[index]))
            {
                var tracks = shown.Where(IsAudioItem).ToList();
                PlayFrom(tracks, tracks.IndexOf(shown[index]), null, null);
            }
            else if (chatMode == ChatMode.Gallery)
                _ = ShowQuickLookAsync(shown, index, keepTypedPlaylist: true); // Photos and videos in one row, as they are shown.
            else
                OpenItem(shown, index, infoLine);
        }

        // Space: a look at the file, or play and pause in a playlist.
        void Preview(int index)
        {
            if (chatMode == ChatMode.Files && shown[index].IsPlayable)
                _ = ShowQuickLookAsync(shown, index);
            else if (chatMode == ChatMode.Playlist && _isBarActive && _queue.Current?.Key == shown[index].Key)
                TogglePlay();
            else
                Open(index);
        }

        void SetChatMode(ChatMode mode)
        {
            if (mode == chatMode || (modeKey is null && !isGlobalSearch))
                return;
            chatMode = mode;
            if (modeKey is not null)
            {
                _chatModes[modeKey] = (int)mode;
                SavePreferences();
            }
            ApplyChatMode();
            Motion.Enter(listHost, fromY: 12);
            if (isGlobalSearch && !wasSearched && string.IsNullOrWhiteSpace(searchBox.Text))
                RenderItems(); // Nothing has been searched for yet.
            else
                _ = FetchNextPageAsync(reset: true);
            fileList.Focus(FocusState.Programmatic);
        }

        void ApplyChatMode()
        {
            var filesOnly = chatMode == ChatMode.Files ? Visibility.Visible : Visibility.Collapsed;
            typeFilter.Visibility = filesOnly;
            viewModeBox.Visibility = filesOnly;
            var isFeed = chatMode == ChatMode.Feed;
            sortBox.Visibility = isFeed ? Visibility.Collapsed : Visibility.Visible;
            fileList.Visibility = sortBox.Visibility;
            fitFilters?.Invoke();
            ShowAdBar();
            if (feed is not null)
                feed.View.Visibility = isFeed ? Visibility.Visible : Visibility.Collapsed;
            if (chat is not null)
                searchBox.PlaceholderText = isFeed ? Tr("Найти в ленте: слово из текста, затем Enter") : filePlaceholder;
            listenButtons.Visibility = chatMode == ChatMode.Playlist ? Visibility.Visible : Visibility.Collapsed;
            FitModeRow();
            _onViewModeChanged = chatMode == ChatMode.Files ? nextMode => viewModeBox.SelectedIndex = (int)nextMode : null;
            _onTrackChanged = chatMode == ChatMode.Playlist ? fileList.RefreshItems : isFeed ? feed!.MarkCurrent : null;
            _onZoom = chatMode == ChatMode.Gallery ? Zoom : null;
            RenderHeader();
            fileList.SetItems([]);
            _onOfflineChanged?.Invoke();
            fileList.SetAppearance(CurrentAppearance());
        }

        void ShowAdBar() => adHost.Visibility = adHost.Child is not null && (isBot || chatMode != ChatMode.Feed) ? Visibility.Visible : Visibility.Collapsed;

        async Task AddAdsAsync()
        {
            var (ads, between) = await LoadAdsAsync(chat!, ct);
            if (ct.IsCancellationRequested || ads.Count == 0)
                return;
            void Fill(List<ShownAd> left)
            {
                Action<bool> Without(ShownAd ad) => all => Fill(all ? [] : left.Where(a => a != ad).ToList());
                feed!.SetAds(isBot ? [] : left, (posts, count) => Ads.Places(posts.Count, count, between), Without);
                adHost.Child = left.Count == 0 ? null : BuildAd(left[0], isBar: true, Without(left[0]), ct);
                ShowAdBar();
            }
            Fill(ads);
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

        void Listen(bool shuffle)
        {
            var playable = shown.Where(i => i.IsPlayable).ToList();
            if (playable.Count == 0)
                return;
            _queue.SetShuffle(shuffle);
            PlayFrom(playable, shuffle ? Random.Shared.Next(playable.Count) : 0, queueKey, Tail());
        }

        // Whatever does not fit gives way one by one: the word "listen", then shuffling, then the names of the other modes.
        void FitModeRow()
        {
            if (modeTabs.Content is not PillTabs tabs || listenButtons.Children is not [Button { Content: StackPanel { Children: [_, var word] } }, var shuffleButton])
                return;
            var endless = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            for (var step = 0; step < 4; step++)
            {
                word.Visibility = step < 1 ? Visibility.Visible : Visibility.Collapsed;
                shuffleButton.Visibility = step < 2 ? Visibility.Visible : Visibility.Collapsed;
                tabs.ShowsOnlySelectedName = step == 3;
                chatMenu.Visibility = chat is { CanPost: true } || chatMode == ChatMode.Playlist && step >= 2 ? Visibility.Visible : Visibility.Collapsed;
                modeTabs.Measure(endless);
                modeButtons.Measure(endless);
                if (modeRow.ActualWidth == 0 || modeTabs.DesiredSize.Width + 16 + modeButtons.DesiredSize.Width <= modeRow.ActualWidth)
                    return;
            }
        }

        var listenBtn = new Button { Content = IconLabel("\uE768", Tr("Слушать")), Height = 34, MinWidth = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(12, 0, 12, 0), IsEnabled = false };
        AutomationProperties.SetName(listenBtn, Tr("Слушать"));
        ToolTipService.SetToolTip(listenBtn, Tr("Слушать"));
        listenBtn.Click += (_, _) => Listen(shuffle: false);
        var shuffleBtn = new Button { Content = Icon("\uE8B1", 15), Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(0), IsEnabled = false };
        AutomationProperties.SetName(shuffleBtn, Tr("Перемешать и слушать"));
        ToolTipService.SetToolTip(shuffleBtn, Tr("Перемешать и слушать"));
        shuffleBtn.Click += (_, _) => Listen(shuffle: true);
        listenButtons.Children.Add(listenBtn);
        listenButtons.Children.Add(shuffleBtn);

        var page = new FilePage(chat, topic, infoLine, SelectedFiles, removed =>
        {
            if (ct.IsCancellationRequested)
                return;
            feed?.Remove(removed);
            _loadedItems.RemoveAll(i => removed.Contains((i.ChatId, i.MessageId)));
            RenderItems();
            if (!isFetching)
                ShowTotals();
        }, () => _ = FetchNextPageAsync(reset: true), Open, () => chatMode == ChatMode.Playlist, added =>
        {
            if (chatMode == ChatMode.Feed && !ct.IsCancellationRequested && added.Count > 0)
            {
                _ = FetchNextPageAsync(reset: true);
                return;
            }
            if (ct.IsCancellationRequested || isFetching || searched.Length > 0 || tag is not null || !added.Any(i => loadedKeys.Add(i.Key)))
                return;
            var known = _loadedItems.Select(i => i.Key).ToHashSet();
            _loadedItems.InsertRange(0, added.Where(i => !known.Contains(i.Key)).Select(WithLocalCopy));
            loadedKeys.UnionWith(added.Select(i => i.Key));
            RenderItems();
            ShowTotals();
        });
        _filePage = page;
        if (chat is not null)
        {
            AttachFileDrop(listHost, page);
            statusStart.Children.Insert(0, BuildOfflineButton(page, () => chatMode is ChatMode.Files or ChatMode.Feed ? MediaFilterKind.All : GetSelectedFilter(), OfflineRoom, out labelOffline));
            var chatActions = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
            chatActions.Opening += (_, _) =>
            {
                chatActions.Items.Clear();
                void Add(string glyph, string text, Action action, bool isOn = true)
                {
                    var entry = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = isOn };
                    entry.Click += (_, _) => action();
                    chatActions.Items.Add(entry);
                }
                if (chatMode == ChatMode.Playlist && shuffleBtn.Visibility == Visibility.Collapsed)
                    Add("\uE8B1", Tr("Перемешать и слушать"), () => Listen(shuffle: true), shuffleBtn.IsEnabled);
                if (chatMode == ChatMode.Playlist && chat.CanPost)
                    Add("\uE710", Tr("Добавить треки…"), () => _ = FindTracksAsync(page));
                if (chat.CanPost)
                    Add("\uE898", Tr("Отправить файлы в этот чат…"), () => _ = PickAndSendFilesAsync(page));
            };
            chatMenu.Flyout = chatActions;
        }

        fileList.SelectionChanged += UpdateSelection;
        fileList.PreviewRequested += Preview;
        fileList.OpenRequested += Open;
        fileList.MenuRequested += (index, target, position) =>
            BuildFileMenu(page, shown, index).ShowAt(target, position);
        if (chat is not null || isGlobalSearch)
            BuildModeTabs();
        void BuildModeTabs()
        {
            var modes = Modes();
            string NameOf(ChatMode mode) => !isGlobalSearch ? ModeLabel(mode).Name : mode switch
            {
                ChatMode.Gallery => Tr("Фото и видео"),
                ChatMode.Playlist => Tr("Музыка"),
                ChatMode.Feed => Tr("Посты"),
                _ => ModeLabel(mode).Name
            };
            var tabs = new PillTabs(modes.Select(m => ((object)IconLabel(ModeLabel(m).Glyph, NameOf(m)), isGlobalSearch ? Tr($"Искать: {NameOf(m)}") : Tr($"Режим: {NameOf(m)}"))), modes.IndexOf(chatMode), ThemeBrush);
            tabs.SelectionChanged += index => SetChatMode(modes[index]);
            tabs.MenuRequested += (index, target) =>
            {
                if (isGlobalSearch)
                    return; // The order is that of the modes of chats.
                var mode = _modeOrder[index];
                var menu = new MenuFlyout();
                foreach (var (text, to) in new[] { (Tr("Сделать первым"), 0), (Tr("Сдвинуть влево"), index - 1), (Tr("Сдвинуть вправо"), index + 1) })
                {
                    var entry = new MenuFlyoutItem { Text = text, IsEnabled = to >= 0 && to < _modeOrder.Count && to != index };
                    entry.Click += (_, _) =>
                    {
                        MoveMode(mode, to);
                        BuildModeTabs();
                    };
                    menu.Items.Add(entry);
                }
                menu.ShowAt(target);
            };
            modeTabs.Content = tabs;
            FitModeRow();
        }
        ApplyChatMode();

        markBtn.Click += (_, _) => fileList.SelectOnly(duplicates.SelectMany(g => g.Skip(1)).Select(i => i.Key));
        deleteBtn.Click += (_, _) => _ = DeleteFilesAsync(page, SelectedFiles());
        forwardBtn.Click += (_, _) => _ = ForwardFilesAsync(page, SelectedFiles());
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

        void LoadMore()
        {
            if (!isFetching && hasMore && !stoppedLoading)
                _ = FetchNextPageAsync(reset: false);
        }
        fileList.NearBottom += LoadMore;
        if (feed is not null)
            feed.NearBottom += LoadMore;
        _refreshWorkspace = () => _ = FetchNextPageAsync(reset: true);

        // Left before it was shown again: the old view is still the one to come back to.
        _capturePage = () => restore ?? (chatMode == ChatMode.Feed ? new PageState(wasSearched ? searched : searchBox.Text, wasSearched, 0, feed!.Count, feed.Top, Tag: tag, Mode: chatMode) : null) ?? new PageState(wasSearched ? searched : searchBox.Text, wasSearched, typeFilter.SelectedIndex, _loadedItems.Count, fileList.TopItem, fileList.CurrentKey, tag, chatMode);

        if (HasAds(chat) && topic is null)
            _ = AddAdsAsync();
        if (!isGlobalSearch || restore is { WasSearched: true })
            await FetchNextPageAsync(reset: true);
        else
            RenderItems();
    }

    private static Grid TableGrid(Action<IReadOnlyList<int>>? onHidden = null)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        foreach (var width in new[] { new GridLength(28), new GridLength(1, GridUnitType.Star), new GridLength(150), new GridLength(90), new GridLength(125) })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        KeepNameReadable(grid, 220, onHidden, 2, 3, 4); // The icon and the name tell the type, so it goes first.
        return grid;
    }

    /// <summary>The second column is the name. The columns in <paramref name="first"/> give way to it in this order and come back in a wide window.</summary>
    private static void KeepNameReadable(Grid row, double name, Action<IReadOnlyList<int>>? onHidden, params int[] first)
    {
        const int nameColumn = 1;
        var widths = row.ColumnDefinitions.Select(c => c.Width).ToList();
        var others = widths.Select((w, i) => i == nameColumn ? 0 : w.Value).ToList();
        onHidden?.Invoke([]);
        row.SizeChanged += (_, e) =>
        {
            var hidden = NarrowColumns.Hidden(e.NewSize.Width, name, others, first, row.ColumnSpacing * (widths.Count - 1));
            foreach (var column in first)
            {
                var isHidden = hidden.Contains(column);
                row.ColumnDefinitions[column].Width = isHidden ? new GridLength(0) : widths[column];
                foreach (var cell in row.Children.OfType<FrameworkElement>().Where(c => Grid.GetColumn(c) == column))
                    cell.Visibility = isHidden ? Visibility.Collapsed : Visibility.Visible;
            }
            onHidden?.Invoke(hidden);
        };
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

        var btn = Quiet(new Button
        {
            Content = panel,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Left
        });
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private async Task LoadThumbnailIntoImageAsync(TelegramMediaItem item, Image target, CancellationToken ct, int decodeWidth = 400)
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
                // Without a connection a photo is its own preview; decoded small, it takes little memory.
                target.Source = item.ThumbnailFileId == item.FileId
                    ? new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = new Uri(thumbPath) }
                    : new BitmapImage(new Uri(thumbPath));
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

        if (OnPhotoKey(e.Key, InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)))
        {
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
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
        else if (e.Key == VirtualKey.Space && !e.KeyStatus.WasKeyDown && _quickLookItems is { } items && _quickLookIndex >= 0 && IsAudioItem(items[_quickLookIndex]))
        {
            TogglePlay();
            e.Handled = true;
        }
    }

    private StackPanel MetaRow(string label, string value)
    {
        var sp = new StackPanel { Spacing = 1 };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = ThemeBrush("MutedBrush") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        return sp;
    }

    private TextBlock HeaderText(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = ThemeBrush("MutedBrush")
    };

    private Task DownloadAndOpenAsync(TelegramMediaItem item, TextBlock status) =>
        DownloadOneAsync(item, Tr($"Открытие «{item.Name}»"), status, keep: false, async path =>
            await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path))
                ? new TransferResult(Tr($"Файл «{item.Name}» открыт."))
                : new TransferResult(Tr("Windows не смогла открыть этот тип файла."), HasProblem: true));

    private async Task SaveFileAsAsync(TelegramMediaItem item, TextBlock status)
    {
        StorageFile? target;
        try
        {
            var safeName = SanitizeFileName(item.Name);
            var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(safeName) };
            var ext = Path.GetExtension(safeName);
            picker.FileTypeChoices.Add(Tr("Файл"), [string.IsNullOrWhiteSpace(ext) ? ".bin" : ext]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            target = await picker.PickSaveFileAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            status.Text = Tr("Windows не смогла открыть окно сохранения.");
            return;
        }
        if (target is null)
            return;

        await DownloadOneAsync(item, Tr($"Сохранение «{item.Name}»"), status, keep: true, async path =>
        {
            await Task.Run(() => File.Copy(path, target.Path, overwrite: true));
            return new TransferResult(Tr($"Сохранено: {target.Path}"), Folder: Path.GetDirectoryName(target.Path));
        });
    }

    private Task RevealInExplorerAsync(TelegramMediaItem item, TextBlock status) =>
        DownloadOneAsync(item, Tr($"Показ в Проводнике «{item.Name}»"), status, keep: false, path =>
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return Task.FromResult(new TransferResult(Tr($"Файл «{item.Name}» показан в Проводнике.")));
        });

    private void ShowSettings()
    {
        _showingSettings = true;
        ShowWorkspaceHost(false);
        SetSelectedNav("settings");
        ResetQrUiState();
        _content.Children.Clear();
        var groups = AddSettingsGroups();
        foreach (var built in new[] { BuildAppearanceCard(), BuildLanguageCard(), BuildModeOrderCard(), BuildSidebarCard() })
            groups[SettingsGroup.View].Children.Add(built);
        groups[SettingsGroup.Music].Children.Add(BuildMusicCard());

        StackPanel AddCard(SettingsGroup group, string title)
        {
            var section = new StackPanel { Spacing = 14, MaxWidth = 780, HorizontalAlignment = HorizontalAlignment.Left };
            section.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var card = Card();
            card.Child = section;
            groups[group].Children.Add(card);
            return section;
        }

        TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };

        // 1. Account. Keys are rarely needed, so they stand here only when there is no signing in without them.
        var panel = AddCard(SettingsGroup.Account, Tr("Аккаунт Telegram"));
        var isSignedIn = _telegramService is { IsReady: true };
        var keys = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Left };
        keys.Children.Add(Note(_vm.HasSavedCredentials()
            ? Tr("Ключи приложения уже сохранены. Заполняйте поля, только если хотите их заменить.")
            : _vm.HasBuiltInCredentials ? Tr("Ключи уже есть в программе. Свои api_id и api_hash с сайта my.telegram.org нужны, только если с ними не получается войти.")
            : Tr("Нужны ключи приложения: api_id и api_hash. Их выдаёт my.telegram.org, раздел API development tools. На этом компьютере они хранятся зашифрованными.")));
        var isFolded = _telegramService is not null || _vm.HasBuiltInCredentials;
        var inset = isFolded ? 34 : 0; // Folded keys stand inside the padding of the expander.
        var apiId = AtMost(new TextBox { Header = "api_id", PlaceholderText = Tr("Число") }, 340, inset);
        var apiHash = AtMost(new PasswordBox { Header = "api_hash", PlaceholderText = Tr("Секретный ключ") }, 340, inset);
        keys.Children.Add(apiId);
        keys.Children.Add(apiHash);
        var connect = new Button
        {
            Content = _telegramService is not null ? Tr("Подключиться заново") : isFolded ? Tr("Войти со своими ключами") : Tr("Войти в Telegram"),
            Padding = new Thickness(16, 9, 16, 9)
        };
        if (!isFolded)
            connect.Style = AccentButtonStyle;
        keys.Children.Add(connect);
        var keysResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("WarningTextBrush"), FontSize = 12 };
        if (_vm is { HasBuiltInCredentials: true } && _vm.HasSavedCredentials())
        {
            var forget = new Button { Content = Tr("Вернуть ключи программы"), Padding = new Thickness(14, 8, 14, 8) };
            forget.Click += async (_, _) =>
            {
                try { _vm.ForgetSavedCredentials(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    keysResult.Text = Tr("Не удалось прочитать или сохранить ключи приложения.");
                    return;
                }
                forget.Visibility = Visibility.Collapsed;
                (apiId.Text, apiHash.Password) = ("", "");
                await ConnectTelegramAsync(apiId, apiHash, _settingsResult!, keysResult);
            };
            keys.Children.Add(forget);
        }
        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("MutedBrush"), FontSize = 12 };
        if (isSignedIn)
        {
            panel.Children.Add(Note(Tr("Вы вошли в аккаунт.")));
            if (BuildAdSetting() is { } adSetting)
                panel.Children.Add(adSetting);
            panel.Children.Add(BuildSignOutButton(result));
        }
        if (_telegramService is null && isFolded)
        {
            var signIn = new Button { Content = Tr("Войти в Telegram"), Style = AccentButtonStyle, Padding = new Thickness(16, 9, 16, 9) };
            signIn.Click += async (_, _) =>
            {
                (apiId.Text, apiHash.Password) = ("", "");
                await ConnectTelegramAsync(apiId, apiHash, result);
            };
            panel.Children.Add(signIn);
            _signInButton = signIn;
        }
        if (!isFolded)
        {
            panel.Children.Add(keys);
            apiId.Loaded += (_, _) => apiId.Focus(FocusState.Programmatic);
        }

        connect.Click += async (_, _) => await ConnectTelegramAsync(apiId, apiHash, result, isFolded ? keysResult : null);
        var feedback = new StackPanel { Spacing = 14 };
        panel.Children.Add(feedback);
        feedback.Children.Add(result);
        _authActions = new StackPanel { Spacing = 10 };
        feedback.Children.Add(_authActions);
        _authErrorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("WarningTextBrush"), FontSize = 12 };
        feedback.Children.Add(_authErrorText);
        foreach (var message in new[] { result, _authErrorText, keysResult })
        {
            // An empty line would still take the spacing.
            void Hide() => message.Visibility = message.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            message.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => Hide());
            Hide();
        }
        _settingsApiId = apiId;
        _settingsApiHash = apiHash;
        _settingsResult = result;
        if (!isSignedIn)
            _signInStep?.Invoke(); // The page was left in the middle of signing in.

        // 2. Files on this PC
        panel = AddCard(SettingsGroup.Storage, Tr("Скачанные файлы"));
        panel.Children.Add(Note(Tr("Всё, что вы открывали или перетаскивали, хранится на этом компьютере, чтобы не скачивать заново. Если удалить эти копии, в Telegram ничего не пропадёт.")));

        _cacheStatsHost = new StackPanel { Spacing = 6 };
        panel.Children.Add(_cacheStatsHost);

        var cleanCacheBtn = new Button { Content = Tr("Удалить скачанные файлы…"), Padding = new Thickness(14, 8, 14, 8) };
        cleanCacheBtn.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                Title = Tr("Удалить скачанные файлы?"),
                Content = Tr("Копии исчезнут с этого компьютера, кроме скачанных в последнюю минуту и тех, что вы скачали для доступа без интернета. В Telegram все файлы останутся, вход тоже."),
                PrimaryButtonText = Tr("Удалить"),
                CloseButtonText = Tr("Отмена"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await RefreshCacheStatsUiAsync(clean: true);
        };
        panel.Children.Add(cleanCacheBtn);
        panel.Children.Add(BuildCacheRules());

        if (_telegramService is not null && _telegramService.IsReady)
            _ = RefreshCacheStatsUiAsync(clean: false);
        else
            _cacheStatsHost.Children.Add(new TextBlock { Text = Tr("Размер появится после входа в Telegram."), FontSize = 12, Foreground = ThemeBrush("MutedBrush") });

        // 3. New versions
        FillUpdateCard(AddCard(SettingsGroup.About, Tr("Обновления")), Note);

        // 4. Where the photos of performers come from
        FillPhotoSources(AddCard(SettingsGroup.About, Tr("Фото исполнителей")), Note);

        // 5. Own keys
        if (isFolded)
        {
            keys.Children.Add(keysResult);
            groups[SettingsGroup.About].Children.Add(new Expander
            {
                Header = Tr("Ключи приложения"),
                Content = keys,
                HorizontalAlignment = HorizontalAlignment.Stretch, // As wide as the cards above.
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(14)
            });
        }

        // 6. Delete all local data
        panel = AddCard(SettingsGroup.Storage, Tr("Данные на этом компьютере"));
        // Apart from the clean-up above: this one signs out. Parent is still empty while the window is opening.
        ((FrameworkElement)groups[SettingsGroup.Storage].Children[^1]).Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(Note(Tr("Удаляет вход в аккаунт, ключи приложения и скачанные файлы. Чаты и файлы в Telegram останутся. Чтобы освободить место и остаться в аккаунте, хватит кнопки «Удалить скачанные файлы…» выше.")));
        var delete = new Button { Content = Tr("Удалить все данные…"), Padding = new Thickness(14, 9, 14, 9) };
        var deleteError = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("WarningTextBrush"), FontSize = 12 };
        delete.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                Title = Tr("Удалить все данные с этого компьютера?"),
                Content = Tr("Вход в аккаунт, ключи приложения и скачанные файлы будут удалены. Чтобы пользоваться приложением, придётся войти заново. Этот сеанс останется в списке устройств Telegram. Чтобы завершить и его, сначала выйдите из аккаунта."),
                PrimaryButtonText = Tr("Удалить"),
                CloseButtonText = Tr("Отмена"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                try
                {
                    await ForgetSessionAsync();
                    _vm.DeleteLocalData();
                    _offline.Load();
                    _status.Text = Tr("Вы не вошли в Telegram");
                    RenderSourceTree();
                    ShowSettings();
                    _settingsResult!.Text = Tr("Данные удалены с этого компьютера.");
                }
                catch
                {
                    deleteError.Text = Tr("Не удалось удалить данные.");
                }
            }
        };
        panel.Children.Add(delete);
        panel.Children.Add(deleteError);
    }

    private async Task RefreshCacheStatsUiAsync(bool clean)
    {
        if (_cacheStatsHost is null)
            return;

        if (_telegramService is null || !_telegramService.IsReady)
        {
            _cacheStatsHost.Children.Clear();
            _cacheStatsHost.Children.Add(new TextBlock { Text = Tr("Сначала войдите в Telegram."), FontSize = 12, Foreground = ThemeBrush("WarningTextBrush") });
            return;
        }

        _cacheStatsHost.Children.Clear();
        _cacheStatsHost.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new ProgressRing { IsActive = true, Width = 20, Height = 20 },
                new TextBlock
                {
                    Text = clean ? Tr("Удаляем скачанные файлы…") : Tr("Считаем размер…"),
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
            _cacheStatsHost.Children.Clear();
            _cacheStatsHost.Children.Add(new TextBlock
            {
                Text = Tr($"Занято на диске: {FormatSize(stats.TotalSizeBytes)} · Файлов: {stats.TotalFileCount}"),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });

            if (_offline.Sets.Count > 0)
            {
                _cacheStatsHost.Children.Add(new TextBlock
                {
                    Text = Tr($"Доступно без интернета: {FormatSize(_offline.Sets.Sum(s => s.Size))}. Очистка это не удаляет: ") +
                           string.Join(", ", _offline.Sets.Select(s => Tr($"«{s.TopicName ?? s.Title}»")).Distinct()),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("AccentBrush")
                });
            }
            foreach (var chatStat in stats.TopChats.Take(6))
            {
                _cacheStatsHost.Children.Add(new TextBlock
                {
                    Text = Tr($"• {chatStat.ChatTitle}: {FormatSize(chatStat.SizeBytes)} · файлов: {chatStat.FileCount}"),
                    FontSize = 12,
                    Foreground = ThemeBrush("MutedBrush")
                });
            }
            if (clean)
                OnCacheCleaned();
        }
        catch
        {
            _cacheStatsHost.Children.Clear();
            _cacheStatsHost.Children.Add(new TextBlock
            {
                Text = Tr("Не удалось посчитать или удалить скачанные файлы."),
                FontSize = 12,
                Foreground = ThemeBrush("WarningTextBrush")
            });
        }
    }

    /// <param name="keysResult">Set when the keys are entered away from the account: what is wrong with them is said there, and signing in goes on in the account.</param>
    private async Task ConnectTelegramAsync(TextBox apiIdInput, PasswordBox apiHashInput, TextBlock result, TextBlock? keysResult = null)
    {
        var errors = keysResult ?? result;
        errors.Text = string.Empty;
        TelegramCredentials? credentials;
        try
        {
            var apiIdText = apiIdInput.Text;
            var apiHashText = apiHashInput.Password;
            if (!string.IsNullOrWhiteSpace(apiHashText))
            {
                if (!int.TryParse(apiIdText, out var id) || id <= 0)
                {
                    errors.Text = Tr("Введите корректный числовой api_id и api_hash.");
                    return;
                }
                _vm.SaveCredentials(id, apiHashText);
                apiHashInput.Password = string.Empty;
            }
            credentials = _vm.ReadCredentials();
        }
        catch
        {
            errors.Text = Tr("Не удалось прочитать или сохранить ключи приложения.");
            return;
        }

        if (credentials is null)
        {
            errors.Text = Tr("Сначала укажите api_id и api_hash.");
            return;
        }

        if (_telegramService is not null)
        {
            UnsubscribeTelegramEvents(_telegramService);
            await _telegramService.DisposeAsync();
            _telegramService = null;
        }

        if (keysResult is not null)
            _openSettingsGroup?.Invoke(SettingsGroup.Account);
        StartTelegramService(credentials, result);
    }

    private void StartTelegramService(TelegramCredentials credentials, TextBlock? result, ITdClient? client = null)
    {
        try
        {
            ResetQrUiState();
            _telegramService = new TelegramService(_vm, credentials, client);
            if (_signInButton is not null)
                _signInButton.Visibility = Visibility.Collapsed; // The next steps come below it.
            SetSignInStep(null, isQr: false);
            _isPlaybackRestored = false;
            _telegramService.StatusChanged += SetTelegramStatus;
            _telegramService.ErrorOccurred += ShowTelegramError;
            _telegramService.AuthorizationInputRequired += ShowAuthorizationInput;
            _telegramService.QrCodeLinkUpdated += ShowQrCode;
            _telegramService.SourcesUpdated += OnSourcesUpdated;
            _telegramService.ChatChanged += OnChatChanged;
            _telegramService.ConnectionRestored += OnConnectionRestored;
            _telegramService.TagsChanged += OnTagsChanged;
            _telegramService.ReactionsChanged += OnReactionsChanged;
            _telegramService.ChatReactionsChanged += OnChatReactionsChanged;
            _telegramService.NewsAccessChanged += OnNewsAccessChanged;
            _telegramService.UsedTagsChanged += OnUsedTags;
            _authActions?.Children.Clear();
            if (_authErrorText is not null)
                _authErrorText.Text = string.Empty;
            if (result is not null)
                result.Text = Tr("Подключаемся к Telegram…");
            _telegramService.Start();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            if (result is not null)
                result.Text = ex.Message;
            else
                _status.Text = Tr("Не удалось запустить модуль Telegram (tdjson.dll)");
        }
    }

    private void OnSourcesUpdated(TelegramSourceTree tree) => DispatcherQueue.TryEnqueue(() =>
    {
        _sourceTree = tree;
        SetSignInStep(null, isQr: false);
        RenderSourceTree();
        _authActions?.Children.Clear();
        if (_authErrorText is not null)
            _authErrorText.Text = string.Empty;
        ResetQrUiState();

        if (_settingsResult is not null)
            _settingsResult.Text = Tr($"Подключено. Загружено чатов: {tree.MainChats.Count}, папок: {tree.Folders.Count}.");

        if (_pendingPostLoginNavigate)
        {
            _pendingPostLoginNavigate = false;
            if (_history.Current.Kind == NavKind.Settings)
            {
                Navigate(NavLocation.Home, replace: true);
                return;
            }
        }

        _ = RestorePlaybackAsync();
        OfferTaste();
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

    private Action? _signInStep; // Shows again what Telegram is waiting for; null: for nothing.
    private bool _isQrStep;

    /// <summary>Known for sure: while the saved session is being opened this is false.</summary>
    private bool IsSignedOut => _telegramService is { } service ? !service.IsReady && _signInStep is not null : !_vm.HasSession();

    private void SetSignInStep(Action? show, bool isQr)
    {
        _signInStep = show;
        _isQrStep = isQr;
        ApplyActiveNavHighlight();
    }

    /// <summary>The next step is here, so "connecting" is no longer true. Other messages stay.</summary>
    private void ClearProgress()
    {
        if (_settingsResult is not null && (_settingsResult.Text == Tr("Подключаемся к Telegram…") || _settingsResult.Text == Tr("Переключаемся на вход по номеру телефона…")))
            _settingsResult.Text = string.Empty;
    }

    private void ShowAuthorizationInput(string state) => DispatcherQueue.TryEnqueue(() =>
    {
        _signInStep = null; // Opening the settings would bring the old step back.
        if (!_showingSettings)
            Navigate(new NavLocation(NavKind.Settings));

        if (_authActions is null || _telegramService is null)
            return;

        SetSignInStep(() => ShowAuthorizationInput(state), isQr: false);
        _openSettingsGroup?.Invoke(SettingsGroup.Account);
        ResetQrUiState();
        _authActions.Children.Clear();
        ClearProgress();
        if (_authErrorText is not null)
            _authErrorText.Text = string.Empty;
        _pendingPostLoginNavigate = true;

        if (state == "registration")
        {
            _authActions.Children.Add(new TextBlock
            {
                Text = Tr("Telegram запросил регистрацию нового аккаунта. Зарегистрируйте аккаунт в официальном клиенте Telegram и повторите вход."),
                Foreground = ThemeBrush("WarningTextBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            var resetBtn = new Button { Content = Tr("Вернуться к входу"), Padding = new Thickness(14, 8, 14, 8) };
            resetBtn.Click += async (_, _) => await ResetAuthorizationToPhoneAsync();
            _authActions.Children.Add(resetBtn);
            return;
        }

        Control inputControl;
        Func<Task> submit;
        if (state == "phone")
        {
            var input = AtMost(new TextBox { Header = Tr("Номер телефона с кодом страны"), PlaceholderText = "+" }, 340);
            inputControl = input;
            submit = () => _telegramService.SubmitPhoneAsync(input.Text);
            _authActions.Children.Add(input);
        }
        else if (state == "code")
        {
            var input = AtMost(new TextBox { Header = Tr("Код подтверждения Telegram") }, 340);
            inputControl = input;
            submit = () => _telegramService.SubmitCodeAsync(input.Text);
            _authActions.Children.Add(input);
        }
        else if (state == "password")
        {
            var hint = _telegramService.LastPasswordHint;
            var header = string.IsNullOrWhiteSpace(hint)
                ? Tr("Пароль двухэтапной проверки (2FA)")
                : Tr($"Пароль двухэтапной проверки (подсказка: {hint})");
            var input = AtMost(new PasswordBox { Header = header }, 340);
            inputControl = input;
            submit = () => _telegramService.SubmitPasswordAsync(input.Password);
            _authActions.Children.Add(input);
        }
        else if (state == "email")
        {
            var input = AtMost(new TextBox { Header = Tr("Адрес электронной почты") }, 340);
            inputControl = input;
            submit = () => _telegramService.SubmitEmailAsync(input.Text);
            _authActions.Children.Add(input);
        }
        else
        {
            var input = AtMost(new TextBox { Header = Tr("Код из письма") }, 340);
            inputControl = input;
            submit = () => _telegramService.SubmitEmailCodeAsync(input.Text);
            _authActions.Children.Add(input);
        }

        var button = new Button
        {
            Content = Tr("Продолжить"),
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
                    _authErrorText.Text = Tr("Не удалось отправить данные в Telegram.");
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
            secondaryBtn = new Button { Content = Tr("Войти по QR-коду"), Padding = new Thickness(14, 8, 14, 8) };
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
            secondaryBtn = new Button { Content = Tr("Назад к вводу номера"), Padding = new Thickness(14, 8, 14, 8) };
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
            _settingsResult.Text = Tr("Переключаемся на вход по номеру телефона…");

        var oldService = _telegramService;
        _telegramService = null;
        UnsubscribeTelegramEvents(oldService);
        await oldService.LogOutAsync();
        await oldService.DisposeAsync();

        StartTelegramService(credentials, _settingsResult);
    }

    private void ShowQrCode(string link) => DispatcherQueue.TryEnqueue(async () =>
    {
        // Telegram sends a new code twice a minute. Only the first one may open this page.
        var isRefresh = _isQrStep;
        _signInStep = null;
        if (!_showingSettings && !isRefresh)
            Navigate(new NavLocation(NavKind.Settings));

        if (_authActions is null || _telegramService is null)
            return;

        SetSignInStep(() => ShowQrCode(link), isQr: true);
        if (!_showingSettings)
            return;
        if (!isRefresh)
            _openSettingsGroup?.Invoke(SettingsGroup.Account);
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

            if (_qrImage is not null && _qrStatusText is not null)
            {
                _qrImage.Source = bitmap;
                return;
            }

            _authActions.Children.Clear();
            ClearProgress();
            _qrImage = new Image { Width = 200, Height = 200, Stretch = Stretch.Uniform, Source = bitmap };
            AutomationProperties.SetName(_qrImage, Tr("QR-код для входа"));
            var qrFrame = new Border
            {
                Background = new SolidColorBrush(Colors.White), // Cameras want it white in the dark theme too.
                BorderBrush = ThemeBrush("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(6), // The code has a white edge of its own.
                Child = _qrImage
            };
            var steps = new StackPanel { Spacing = 12, Width = 300 };
            steps.Children.Add(new TextBlock { Text = Tr("Вход по QR-коду"), FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            steps.Children.Add(new TextBlock
            {
                Text = Tr("1. Откройте Telegram на телефоне.\n2. Выберите «Настройки», «Устройства», «Подключить устройство».\n3. Наведите камеру на код."),
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 22
            });
            _qrStatusText = new TextBlock
            {
                Text = Tr("Код обновляется сам. Если в Telegram включён пароль, программа спросит его потом."),
                FontSize = 12,
                Foreground = ThemeBrush("MutedBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            steps.Children.Add(_qrStatusText);
            _authActions.Children.Add(new FlowPanel { Spacing = 24, Children = { qrFrame, steps } });

            var qrActions = new FlowPanel { Spacing = 10 };
            var copyLinkBtn = new Button { Content = Tr("Скопировать ссылку входа"), Padding = new Thickness(12, 7, 12, 7) };
            copyLinkBtn.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(_lastQrLink))
                    return;
                var pkg = new DataPackage();
                pkg.SetText(_lastQrLink);
                Clipboard.SetContent(pkg);
                if (_qrStatusText is not null)
                    _qrStatusText.Text = Tr("Ссылка скопирована. Откройте её на устройстве, где вы уже вошли в Telegram.");
            };

            var switchPhoneBtn = new Button { Content = Tr("Войти по номеру телефона"), Padding = new Thickness(12, 7, 12, 7) };
            switchPhoneBtn.Click += async (_, _) =>
            {
                switchPhoneBtn.IsEnabled = false;
                copyLinkBtn.IsEnabled = false;
                await ResetAuthorizationToPhoneAsync();
            };

            qrActions.Children.Add(switchPhoneBtn);
            qrActions.Children.Add(copyLinkBtn);
            _authActions.Children.Add(qrActions);
        }
        catch
        {
            if (_authErrorText is not null)
                _authErrorText.Text = Tr("Не удалось отрисовать QR-код. Попробуйте вход по номеру телефона.");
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
        string[] units = [Tr("Б"), Tr("КБ"), Tr("МБ"), Tr("ГБ"), Tr("ТБ")];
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

    private void AddNotice(string text)
    {
        _content.Children.Add(new Border
        {
            Background = ThemeBrush("SubtleBrush"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 11, 16, 11),
            Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 }
        });
    }

    // Raised on a background thread when the user changes the Windows accent or mode.
    private void OnSystemColorsChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        RefreshThemeColors();
        _taskbarButtons?.Refresh(); // The taskbar has its own light and dark mode.
    });

    private SolidColorBrush Brush(string hex) => ThemeBrush(hex);

    private Windows.UI.Color ResolveHexColor(string hex)
    {
        // Literal accent shades from older markup follow the system accent too.
        switch (hex.ToUpperInvariant())
        {
            case "#5148D8": return ResolveColor("AccentBrush");
            case "#EDEBFF": return ResolveColor("AccentSubtleBrush");
            case "#DCD8FF": return ResolveColor("AccentStrongBgBrush");
            case "#E8EAF0": return ResolveColor("BorderBrush");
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
