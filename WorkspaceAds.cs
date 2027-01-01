using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;
using Windows.System;

namespace TExplorer;

// Official sponsored messages of Telegram. The terms of the API oblige every client that shows channels to show them,
// so there is no switch for them and nothing hides them except the user's own report.
public sealed partial class MainWindow
{
    private sealed class ShownAd(Ad ad, TelegramMediaItem? media, TelegramMediaItem? photo)
    {
        public Ad Ad { get; } = ad;
        public TelegramMediaItem? Media { get; } = media;
        public TelegramMediaItem? Photo { get; } = photo;
        public bool IsViewed { get; set; }
        public bool IsBuilt { get; set; }
    }

    // The seven colors a sponsor can choose, for light and dark cards.
    private static readonly (string Light, string Dark)[] SponsorColors =
        [("#C03D33", "#FF9A92"), ("#A85A10", "#FFB070"), ("#7A4CC8", "#C2A3FF"), ("#2A7D2A", "#7FD67F"), ("#17788A", "#6FD0E0"), ("#2467AB", "#82BFFF"), ("#B83A70", "#FF9CC2")];

    private ShownAd? _adInViewer;
    private readonly HashSet<(long ChatId, long Id)> _reportedAds = []; // TDLib gives them again for a few minutes.
    private bool _areAdsHidden;

    private static bool HasAds(TelegramChat? chat) => chat is { Category: ChatCategory.Channel } or { IsBot: true };

    private Brush SponsorBrush(Ad ad) => ad.ColorId is >= 0 and < 7 && SponsorColors[ad.ColorId] is var (light, dark)
        ? new SolidColorBrush(ResolveHexColor(_darkTheme ? dark : light))
        : ThemeBrush("AccentBrush");

    /// <summary>A sponsored message as a post of the feed, or as a low bar under the files.</summary>
    /// <param name="removed">Told when the user has reported it; true when all of them are to go.</param>
    private FrameworkElement BuildAd(ShownAd shown, bool isBar, Action<bool> removed, CancellationToken ct)
    {
        var ad = shown.Ad;
        void Open(bool isMedia) => _ = OpenAdAsync(shown, isMedia, isFullscreen: false);

        var card = Card();
        AutomationProperties.SetName(card, $"{ad.Label}: {ad.Title}");
        // In a bot the mark is blue and begins the title: a rule of Telegram.
        var isOfBot = FindChat(ad.ChatId) is { IsBot: true };
        var label = new TextBlock { Text = ad.Label, FontSize = 12, Foreground = ThemeBrush("MutedBrush"), Visibility = isOfBot ? Visibility.Collapsed : Visibility.Visible };
        var title = new TextBlock { Text = ad.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = SponsorBrush(ad), TextTrimming = TextTrimming.CharacterEllipsis };
        if (isOfBot)
        {
            title.Text = "";
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ad.Label + "  ", Foreground = new SolidColorBrush(ResolveHexColor(_darkTheme ? "#82BFFF" : "#2467AB")) });
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ad.Title });
        }
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Colors.Transparent), Children = { label, title } };
        name.Tapped += (_, _) => Open(false);
        var text = BuildPostText(ad.Text, url => _ = OpenAdAsync(shown, false, false, url));
        var action = new Button
        {
            Content = ad.ButtonText.Length > 0 ? ad.ButtonText : Tr("Открыть"),
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(16, 0, 16, 0),
            HorizontalAlignment = isBar ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(action, ad.Url);
        action.Click += (_, _) => Open(false);
        var menu = BuildAdMenu(shown, removed);

        FrameworkElement Picture(TelegramMediaItem item, double width, double height, double corner, bool isMedia)
        {
            var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var picture = new Grid { Children = { image } };
            if (isMedia && item.Kind == "Видео")
                picture.Children.Add(Icon("\uE768", isBar ? 14 : 28, new SolidColorBrush(Colors.White)));
            var button = new Button
            {
                Content = picture,
                Width = width,
                Height = height,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(corner),
                Background = ThemeBrush("SubtleBrush"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            AutomationProperties.SetName(button, isMedia ? Tr("Картинка рекламы") : ad.Title);
            button.Click += (_, _) => Open(isMedia);
            _ = LoadThumbnailIntoImageAsync(item.Kind == "Изображение" && !isBar && isMedia ? item with { ThumbnailFileId = item.FileId } : item, image, ct, decodeWidth: isBar || !isMedia ? 120 : 1280);
            return button;
        }

        if (isBar)
        {
            var row = new Grid();
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            void Add(FrameworkElement element, int column)
            {
                Grid.SetColumn(element, column);
                row.Children.Add(element);
            }
            if ((shown.Media ?? shown.Photo) is { } picture)
            {
                var small = Picture(picture, 48, 48, 8, isMedia: shown.Media is not null);
                small.Margin = new Thickness(0, 0, 12, 0);
                Add(small, 0);
            }
            // A long text opens on demand, so that it never takes the place of the files.
            text.FontSize = 13;
            text.LineHeight = 18;
            text.MaxLines = 2;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var whole = new HyperlinkButton { Content = Tr("Показать целиком"), FontSize = 12, Padding = new Thickness(0), Visibility = Visibility.Collapsed };
            text.IsTextTrimmedChanged += (_, _) => whole.Visibility = text.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
            whole.Click += (_, _) => text.MaxLines = 0;
            Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, text, whole } }, 1);
            action.Margin = new Thickness(16, 0, 6, 0);
            Add(action, 2);
            Add(menu, 3);
            card.Padding = new Thickness(14, 10, 10, 10);
            card.Child = row;
        }
        else
        {
            var head = new Grid();
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            if (shown.Photo is { } photo)
            {
                var face = Picture(photo, 36, 36, 18, isMedia: false);
                face.Margin = new Thickness(0, 0, 10, 0);
                head.Children.Add(face);
            }
            Grid.SetColumn(name, 1);
            head.Children.Add(name);
            Grid.SetColumn(menu, 2);
            head.Children.Add(menu);
            var body = new StackPanel { Spacing = 10, Children = { head } };
            if (shown.Media is { } media)
                body.Children.Add(Picture(media, double.NaN, Math.Clamp(FeedWidth * media.Height / Math.Max(1, media.Width), 160, 340), 8, isMedia: true));
            if (ad.Text.Count > 0)
                body.Children.Add(text);
            body.Children.Add(action);
            card.Padding = new Thickness(18, 14, 18, 16);
            card.Child = body;
        }
        WatchAd(shown, ad.Text.Count > 0 ? text : title);
        return card;
    }

    private Button BuildAdMenu(ShownAd shown, Action<bool> removed, Brush? color = null)
    {
        var button = Quiet(new Button { Content = Icon("\uE712", 14, color), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(button, Tr("Ещё о рекламе"));
        ToolTipService.SetToolTip(button, Tr("Ещё"));
        var menu = new MenuFlyout();
        void Add(string text, Action action)
        {
            var entry = new MenuFlyoutItem { Text = text };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
        if (shown.Ad.About.Length > 0)
            Add(Tr("О рекламодателе"), () => _ = SayAsync(Tr("О рекламодателе"), shown.Ad.About));
        if (shown.Ad.CanBeReported)
            Add(Tr("Пожаловаться…"), () => _ = ReportAdAsync(shown, removed));
        button.Flyout = menu;
        button.Visibility = menu.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        return button;
    }

    private Task<bool> SayAsync(string title, string text) =>
        AskAsync(title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, string.Empty, configure: dialog => dialog.CloseButtonText = Tr("Закрыть"));

    /// <summary>Tells Telegram about the view once the whole text has been in front of the user, and only then.</summary>
    private void WatchAd(ShownAd shown, TextBlock text, bool isInViewer = false)
    {
        var isWhole = false;
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        text.EffectiveViewportChanged += (_, e) =>
        {
            var view = e.EffectiveViewport;
            isWhole = text.ActualHeight > 0 && view.Left <= 0.5 && view.Top <= 0.5 && view.Right >= text.ActualWidth - 0.5 && view.Bottom >= text.ActualHeight - 0.5;
        };
        clock.Tick += (_, _) =>
        {
            if (shown.IsViewed)
            {
                clock.Stop();
                return;
            }
            var isSeen = isWhole && !text.IsTextTrimmed && AppWindow.IsVisible && isInViewer == _quickLookOverlay is not null &&
                AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
            if (!isSeen || _telegramService is not { IsReady: true, IsOffline: false } service)
                return;
            shown.IsViewed = true;
            clock.Stop();
            _ = QuietlyAsync(() => service.ViewAdAsync(shown.Ad));
        };
        text.Loaded += (_, _) => clock.Start();
        text.Unloaded += (_, _) => clock.Stop();
    }

    // A failed report of a view or a click is no reason to stop the user.
    private static async Task QuietlyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
        }
    }

    /// <param name="url">Of a link inside the text; otherwise the address of the sponsor.</param>
    private async Task OpenAdAsync(ShownAd shown, bool isMedia, bool isFullscreen, string? url = null)
    {
        if (_telegramService is { } service)
            _ = QuietlyAsync(() => service.ClickAdAsync(shown.Ad, isMedia, isFullscreen));
        if (isMedia && !isFullscreen && shown.Media is { Kind: "Видео" } video)
        {
            _adInViewer = shown; // A video with sound opens in the viewer; its button leads to the sponsor.
            await ShowQuickLookAsync([video], 0, keepTypedPlaylist: true);
            return;
        }
        if (shown.Ad.Source == AdSource.Search && FindChat(shown.Ad.FoundChatId) is { } chat)
        {
            Navigate(new NavLocation(NavKind.Chat, ChatId: chat.Id));
            return;
        }
        if (Ads.LinkOf(url ?? shown.Ad.Url) is not { } link)
        {
            await SayAsync(shown.Ad.Label, Tr("У этой рекламы нет ссылки, которую можно открыть."));
            return;
        }
        if (Ads.NeedsQuestion(link) && !await AskAsync(Tr("Открыть ссылку?"), new TextBlock { Text = link.AbsoluteUri, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, Tr("Открыть")))
            return;
        await Launcher.LaunchUriAsync(link);
    }

    private async Task ReportAdAsync(ShownAd shown, Action<bool> removed)
    {
        if (_telegramService is not { } service)
            return;
        var option = string.Empty;
        try
        {
            while (true)
            {
                var (result, title, options) = await service.ReportAdAsync(shown.Ad, option);
                if (result == AdReport.Choose && options.Count > 0)
                {
                    var choice = new RadioButtons { ItemsSource = options.Select(o => o.Text).ToList(), SelectedIndex = 0 };
                    if (!await AskAsync(title.Length > 0 ? title : Tr("Пожаловаться"), choice, Tr("Продолжить")) || choice.SelectedIndex < 0)
                        return;
                    option = options[choice.SelectedIndex].Id;
                    continue;
                }
                if (result is AdReport.Done or AdReport.Hidden)
                {
                    _reportedAds.Add((shown.Ad.ChatId, shown.Ad.Id));
                    _areAdsHidden |= result == AdReport.Hidden;
                    removed(result == AdReport.Hidden);
                }
                await SayAsync(Tr("Жалоба на рекламу"), result switch
                {
                    AdReport.Done => Tr("Спасибо, жалоба отправлена в Telegram."),
                    AdReport.Hidden => Tr("Telegram больше не будет показывать вам рекламу."),
                    AdReport.NeedsPremium => Tr("Скрыть рекламу можно только с подпиской Telegram Premium."),
                    _ => Tr("Telegram не принял жалобу: реклама устарела.")
                });
                return;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            await SayAsync(Tr("Жалоба на рекламу"), Tr("Не удалось отправить жалобу. Попробуйте позже."));
        }
    }

    private async Task<(List<ShownAd> Ads, int Between)> LoadAdsAsync(TelegramChat chat, CancellationToken ct)
    {
        if (_telegramService is not { IsOffline: false } service)
            return ([], 0);
        try
        {
            var (ads, between) = await service.GetAdsAsync(chat.Id, ct);
            return (ads.Where(a => !_areAdsHidden && !_reportedAds.Contains((a.Ad.ChatId, a.Ad.Id))).Select(a => new ShownAd(a.Ad, a.Media, a.Photo)).ToList(), between);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return ([], 0);
        }
    }

    // ---- Over a video of a channel

    // They belong to the open viewer, not to one video: the next video of the same channel goes on with them.
    private (long ChatId, AdSchedule Schedule)? _videoAds;
    private ShownAd? _videoAd;

    private async Task ShowVideoAdsAsync(TelegramMediaItem item, MediaPlayerElement element, CancellationToken ct)
    {
        if (_telegramService is not { IsOffline: false } service || FindChat(item.ChatId) is not { Category: ChatCategory.Channel })
            return;
        AdSchedule schedule;
        try
        {
            if (_videoAds is { } going && going.ChatId == item.ChatId)
                schedule = going.Schedule;
            else
            {
                _videoAds = null;
                if (await service.GetVideoAdsAsync(item.ChatId, item.MessageId, ct) is not { } offered || ct.IsCancellationRequested)
                    return;
                _videoAds = (item.ChatId, schedule = offered);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return;
        }
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        Border? box = null;
        Ad? drawn = null;
        Button? hide = null;
        clock.Tick += (_, _) =>
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(element.MediaPlayer, _mediaPlayer) || schedule.IsOver)
            {
                clock.Stop();
                (box?.Parent as Panel)?.Children.Remove(box);
                return;
            }
            if (_mediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                schedule.Tick(clock.Interval.TotalSeconds);
            if (!ReferenceEquals(schedule.Current, drawn))
            {
                (box?.Parent as Panel)?.Children.Remove(box);
                drawn = schedule.Current;
                box = null;
                // Inside the controls of the player it stays in view when the video fills the screen.
                if (drawn is not null && FindPart(element.TransportControls, "RootGrid") is Panel stage)
                {
                    if (_videoAd?.Ad != drawn)
                        _videoAd = new ShownAd(drawn, null, null); // One view, even when it goes on over the next video.
                    (box, hide) = BuildVideoAd(_videoAd, schedule.Hide, all =>
                    {
                        if (all)
                            schedule.End();
                        else
                            schedule.Hide();
                    });
                    stage.Children.Add(box);
                    Motion.Enter(box, fromY: -12);
                }
            }
            if (hide is not null && box is not null)
            {
                hide.IsEnabled = schedule.CanHide;
                hide.Content = schedule.CanHide ? Tr("Скрыть") : Tr($"Скрыть через {schedule.SecondsToHide}");
            }
        };
        clock.Start();
    }

    private (Border Box, Button Hide) BuildVideoAd(ShownAd shown, Action hidden, Action<bool> removed)
    {
        var ad = shown.Ad;
        var white = new SolidColorBrush(Colors.White);
        var text = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = white };
        text.Text = string.Concat(ad.Text.Select(r => r.Text));
        var words = new StackPanel { Spacing = 2, Background = new SolidColorBrush(Colors.Transparent) };
        words.Children.Add(new TextBlock { Text = ad.Label, FontSize = 12, Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 200, 200, 200)) });
        words.Children.Add(new TextBlock { Text = ad.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = white, TextWrapping = TextWrapping.Wrap });
        words.Children.Add(text);
        words.Tapped += (_, e) =>
        {
            e.Handled = true;
            _ = OpenAdAsync(shown, false, false);
        };
        var hide = new Button { Height = 30, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(15), RequestedTheme = ElementTheme.Dark };
        hide.Click += (_, _) => hidden();
        var open = new Button { Content = Tr("Открыть"), Height = 30, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(15), RequestedTheme = ElementTheme.Dark };
        AutomationProperties.SetName(open, Tr($"Открыть рекламу «{ad.Title}»"));
        open.Click += (_, _) => _ = OpenAdAsync(shown, false, false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0), Children = { open, hide, BuildAdMenu(shown, removed, white) } };
        WatchAd(shown, text, isInViewer: true);
        return (new Border
        {
            Child = new StackPanel { Children = { words, buttons } },
            Background = new SolidColorBrush(ColorHelper.FromArgb(225, 24, 26, 32)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 12, 12, 10),
            Margin = new Thickness(16),
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        }, hide);
    }

    private static FrameworkElement? FindPart(DependencyObject owner, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(owner); i++)
        {
            var child = VisualTreeHelper.GetChild(owner, i);
            if (child is FrameworkElement element && element.Name == name)
                return element;
            if (FindPart(child, name) is { } found)
                return found;
        }
        return null;
    }

    // ---- The setting of the account

    /// <summary>Null without Premium: then Telegram shows sponsored messages always and the switch would do nothing.</summary>
    private FrameworkElement? BuildAdSetting()
    {
        if (_telegramService is not { IsReady: true, IsPremium: true } service)
            return null;
        var toggle = new ToggleSwitch { Header = Tr("Показывать рекламу Telegram"), OnContent = Tr("Да"), OffContent = Tr("Нет"), IsEnabled = false };
        AutomationProperties.SetName(toggle, Tr("Показывать рекламу Telegram"));
        var note = new TextBlock { FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };
        var usual = Tr("Это настройка вашего аккаунта Premium, она действует во всех приложениях Telegram.");
        var isOwnChange = true;

        void Set(bool isOn)
        {
            isOwnChange = true;
            toggle.IsOn = isOn;
            isOwnChange = false;
        }

        async Task LoadAsync()
        {
            try
            {
                if (service.IsOffline)
                    throw new IOException();
                Set(await service.AreAdsAllowedAsync(CancellationToken.None));
                (toggle.IsEnabled, note.Text) = (true, usual);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
            {
                note.Text = Tr("Не удалось узнать настройку рекламы. Откройте настройки позже.");
            }
        }

        toggle.Toggled += async (_, _) =>
        {
            if (isOwnChange)
                return;
            var isOn = toggle.IsOn;
            toggle.IsEnabled = false;
            try
            {
                await service.AllowAdsAsync(isOn);
                ForgetNewsAds(); // What is shown next is asked for anew.
                note.Text = usual;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
            {
                Set(!isOn);
                note.Text = Tr("Telegram не выполнил запрос. Попробуйте позже.");
            }
            toggle.IsEnabled = true;
        };
        _ = LoadAsync();
        return new StackPanel { Spacing = 6, Children = { toggle, note } };
    }
}
