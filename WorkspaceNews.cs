using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace TExplorer;

// The newsfeed of Telegram: posts it recommends and posts of the user's channels. Shown only while Telegram opens it to the account.
public sealed partial class MainWindow
{
    private enum NewsKind
    {
        Recommended,
        Mine,
        Found
    }

    private sealed class NewsTab(NewsKind kind, string query = "")
    {
        public NewsKind Kind { get; } = kind;
        public string Query { get; } = query;
        public List<FeedMessage<TelegramMediaItem>> Messages { get; } = [];
        public NewsPosition? Last { get; set; }
        public NewsPosition? Read { get; set; } // As it was when the tab was opened: the line must not run away while reading.
        public bool IsMarkedRead { get; set; }
        public bool HasMore { get; set; } = true;
        public bool IsLoading { get; set; }
        public string Problem { get; set; } = "";
        public bool WasOffline { get; set; }
        public NewsFilter Filter { get; set; }
        public ((long, long, int) Key, double Past)? Top { get; set; }
        public (long, long)? CategoriesAbove { get; set; }
        public List<ShownAd> Ads { get; set; } = [];
        public int AdsFirst { get; set; }
        public int AdsBetween { get; set; }
        public bool AreAdsOver { get; set; } = kind == NewsKind.Found;
    }

    private const int NewsPagesAtOnce = 5;
    private NewsTab[] _news = [];

    private void ForgetNews() => _news = [];

    /// <summary>The setting of ads has changed in the account: the next look at the newsfeed asks for them anew.</summary>
    private void ForgetNewsAds()
    {
        foreach (var tab in _news)
            (tab.Ads, tab.AreAdsOver) = ([], false);
    }

    private void OnNewsAccessChanged() => DispatcherQueue.TryEnqueue(ShowNewsButton);

    private void ShowNewsButton()
    {
        if (_topNavButtons.TryGetValue("news", out var news))
            news.Button.Visibility = _telegramService is { IsNewsOpen: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="state">Null when the page is opened anew; then the posts are asked for again.</param>
    private void ShowNews(PageState? state, CancellationToken ct)
    {
        if (_telegramService is not { } service)
            return;
        _workspaceHost.Children.Clear();
        _workspaceHost.RowDefinitions.Clear();
        ShowWorkspaceHost(true);
        _onOfflineChanged = null;
        _onViewModeChanged = null;
        _onZoom = null;
        _fileList = null;
        if (state is null || _news.Length == 0)
            _news = [new(NewsKind.Recommended), new(NewsKind.Mine)];
        NewsTab? found = state is { Query.Length: > 0 } ? new(NewsKind.Found, state.Query) : null;
        var current = service.IsRecommendedNewsSelected ? 0 : 1;
        NewsTab Tab() => found is not null && current == 0 ? found : _news[current];

        void AddRow(FrameworkElement element, GridLength height)
        {
            Grid.SetRow(element, _workspaceHost.RowDefinitions.Count);
            _workspaceHost.RowDefinitions.Add(new RowDefinition { Height = height });
            _workspaceHost.Children.Add(element);
        }

        // The tabs, then what to look for in them.
        const double height = 38;
        var tabs = new PillTabs([(IconLabel("\uE734", Tr("Для вас")), Tr("Для вас")), (IconLabel("\uE789", Tr("Мои каналы")), Tr("Мои каналы"))], current, ThemeBrush);
        var refresh = Quiet(new Button { Content = Icon("\uE72C", 15), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(0) });
        AutomationProperties.SetName(refresh, Tr("Обновить новости"));
        ToolTipService.SetToolTip(refresh, Tr("Обновить новости") + " (F5)");
        var more = Quiet(new Button { Content = Icon("\uE712", 15), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(0) });
        AutomationProperties.SetName(more, Tr("Ещё"));
        ToolTipService.SetToolTip(more, Tr("Ещё"));
        var tune = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        var topics = new MenuFlyoutItem { Text = Tr("Выбрать темы…") };
        var hiddenChats = new MenuFlyoutItem { Text = Tr("Скрытые каналы…") };
        var refreshEntry = new MenuFlyoutItem { Text = Tr("Обновить новости"), KeyboardAcceleratorTextOverride = "F5" };
        tune.Items.Add(refreshEntry);
        tune.Items.Add(topics);
        tune.Items.Add(hiddenChats);
        more.Flyout = tune;
        var (searchHost, searchBox, searchButton) = BuildSearchField(Tr("Найти посты на любую тему, затем Enter"), height);
        searchBox.Text = found?.Query ?? "";
        var filter = new ComboBox { Width = 146, Height = height, MinHeight = height, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(filter, Tr("Что показывать"));
        foreach (var name in new[] { Tr("Всё"), Tr("Музыка"), Tr("Файлы"), Tr("Фото и видео") })
            filter.Items.Add(name);
        var listen = new Button { Content = IconLabel("\uE768", Tr("Слушать")), Height = height, Padding = new Thickness(16, 0, 18, 0), CornerRadius = new CornerRadius(height / 2), Style = AccentButtonStyle, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(listen, Tr("Слушать"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { listen, filter, refresh, more } };
        var top = new Grid { Children = { tabs, buttons } };
        // In a narrow window the word "listen" gives way first, then the name of the other tab, then the button that is in the menu, too.
        void FitTop()
        {
            var endless = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            for (var step = 0; step < 4; step++)
            {
                ((StackPanel)listen.Content).Children[1].Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
                tabs.ShowsOnlySelectedName = step >= 2;
                refresh.Visibility = step < 3 ? Visibility.Visible : Visibility.Collapsed;
                filter.Width = step < 3 ? 146 : 126;
                tabs.Measure(endless);
                buttons.Measure(endless);
                if (tabs.DesiredSize.Width + buttons.DesiredSize.Width + 12 <= top.ActualWidth)
                    return;
            }
        }
        top.SizeChanged += (_, _) => FitTop();
        AddRow(top, GridLength.Auto);
        AddRow(searchHost, GridLength.Auto);

        var info = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MinHeight = 18 };
        AutomationProperties.SetAutomationId(info, "StatusText");
        AutomationProperties.SetLiveSetting(info, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        (long, long)? markerAbove = null;
        var emptyText = new TextBlock { FontSize = 14, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var emptyButton = new Button { HorizontalAlignment = HorizontalAlignment.Center, Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(16, 0, 16, 0) };
        Action? emptyAction = null;
        emptyButton.Click += (_, _) => emptyAction?.Invoke();
        var empty = new StackPanel { Spacing = 14, MaxWidth = 440, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { emptyText, emptyButton } };
        TelegramMediaItem? picked = null;
        FilePage page = null!; // Both are used by what is given to them.
        FeedView feed = null!;
        feed = new FeedView(this, OpenFile, ShowMenu, LetDrag, ct) { PostMenu = BuildPostMenu, OpenChat = OpenChat, Above = BuildAbove, Info = info };
        feed.View.Visibility = Visibility.Visible;
        AddRow(new Grid { Children = { feed.View, empty } }, new GridLength(1, GridUnitType.Star));
        AddRow(info, GridLength.Auto);

        page = new FilePage(null, null, info, () => picked is null ? [] : [picked], RemovePosts, () => _ = FetchAsync(), index => OpenAt(feed.Files, index), () => false, _ => { });
        _filePage = page;
        _onTrackChanged = feed.MarkCurrent;
        _refreshWorkspace = () => Refresh();
        _searchBox = searchBox;
        _capturePage = () =>
        {
            Tab().Top = feed.Top;
            return new PageState(found?.Query ?? "");
        };

        // ---- What is shown

        List<FeedMessage<TelegramMediaItem>> Fitting(IEnumerable<FeedMessage<TelegramMediaItem>> messages) =>
            messages.Where(m => Newsfeed.Suits(m.File?.Kind, Tab().Filter)).ToList();

        void ShowTab()
        {
            var tab = Tab();
            var isMine = tab.Kind == NewsKind.Mine;
            searchHost.Visibility = isMine ? Visibility.Collapsed : Visibility.Visible;
            topics.Visibility = hiddenChats.Visibility = searchHost.Visibility;
            filter.SelectedIndex = (int)tab.Filter;
            markerAbove = null;
            feed.Clear();
            feed.SetAds(tab.Ads, PlacesOf, Without);
            feed.Add(Fitting(tab.Messages));
            MarkReadLine();
            ShowState();
            if (tab.Top is { } place)
                feed.ScrollTo(place);
            tab.Top = null;
            if (tab.Messages.Count == 0 && tab.HasMore)
                _ = FetchAsync();
        }

        void ShowState()
        {
            var tab = Tab();
            listen.Visibility = tab.Filter == NewsFilter.Music && feed.Files.Any(f => f.IsPlayable) ? Visibility.Visible : Visibility.Collapsed;
            if (top.ActualWidth > 0)
                FitTop();
            var isEmpty = feed.PostCount == 0;
            empty.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            feed.View.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
            if (!isEmpty)
            {
                info.Text = tab.Problem.Length > 0 ? tab.Problem : tab.IsLoading ? Tr("Загружаем…") : tab.HasMore ? Tr($"Постов: {feed.PostCount} · есть ещё") : Tr($"Постов: {feed.PostCount} · дальше постов нет");
                return;
            }
            info.Text = "";
            (emptyText.Text, var action, emptyAction) = tab switch
            {
                { Problem.Length: > 0 } => (tab.Problem, Tr("Повторить"), () => _ = FetchAsync()),
                { IsLoading: true } => (Tr("Загружаем новости…"), "", null),
                { HasMore: true, Messages.Count: > 0 } => (Tr("В загруженных постах такого нет."), Tr("Искать дальше"), () => _ = FetchAsync()),
                { Kind: NewsKind.Found } => (Tr("Постов с такими словами нет. Попробуйте другие слова."), "", null),
                { Messages.Count: > 0 } => (Tr("В загруженных постах такого нет."), "", null),
                { Kind: NewsKind.Mine } => (Tr("Новых постов нет. Посты ваших каналов появятся здесь."), "", null),
                _ => (Tr("Рекомендаций пока нет. Выберите темы, чтобы Telegram знал, что вам интересно."), Tr("Выбрать темы…"), (Action?)(() => _ = ChooseTopicsAsync()))
            };
            emptyButton.Content = action;
            emptyButton.Visibility = action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // The line between new posts and those read before.
        void MarkReadLine()
        {
            var tab = Tab();
            if (tab.Kind != NewsKind.Mine || tab.Filter != NewsFilter.All)
                return;
            var at = Newsfeed.ReadFrom(feed.Posts.Select(PositionOf).ToList(), tab.Read);
            var above = at > 0 ? feed.Posts[at].Key : ((long, long)?)null;
            if (above == markerAbove)
                return;
            var changed = new[] { above, markerAbove }.OfType<(long, long)>().ToHashSet();
            markerAbove = above;
            feed.Rebuild(changed);
        }

        NewsPosition PositionOf(FeedPost<TelegramMediaItem> post) => new(post.Date.ToUnixTimeSeconds(), post.ChatId, post.Id);

        UIElement? BuildAbove(FeedPost<TelegramMediaItem> post)
        {
            if (post.Key == markerAbove)
            {
                var line = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 4) };
                foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) })
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                line.Children.Add(new Border { Height = 1, Background = ThemeBrush("BorderBrush"), VerticalAlignment = VerticalAlignment.Center });
                var words = new TextBlock { Text = Tr("Вы остановились здесь"), FontSize = 12, Foreground = ThemeBrush("MutedBrush") };
                Grid.SetColumn(words, 1);
                line.Children.Add(words);
                var right = new Border { Height = 1, Background = ThemeBrush("BorderBrush"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(right, 2);
                line.Children.Add(right);
                return line;
            }
            if (Tab() is not { Kind: NewsKind.Recommended, Filter: NewsFilter.All } tab || tab.CategoriesAbove != post.Key)
                return null;
            var choose = new Button { Content = Tr("Выбрать темы…"), Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(16, 0, 16, 0) };
            choose.Click += (_, _) => _ = ChooseTopicsAsync();
            var card = Card();
            card.Padding = new Thickness(18, 14, 18, 16);
            card.Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = Tr("Что вам интересно?"), FontSize = 14, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = Tr("Telegram подбирает посты по темам, которые вы выберете."), FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap },
                    choose
                }
            };
            return card;
        }

        // ---- Loading

        async Task FetchAsync(bool refreshes = false)
        {
            var tab = Tab();
            if (tab.IsLoading || !tab.HasMore)
                return;
            bool IsGone() => ct.IsCancellationRequested || tab != Tab();
            (tab.IsLoading, tab.Problem, tab.WasOffline) = (true, "", false);
            ShowState();
            var before = feed.PostCount;
            try
            {
                if (service.IsOffline)
                    throw new InvalidOperationException();
                if (tab.Ads.Count == 0 && !tab.AreAdsOver || tab.Ads.Count > 0 && tab.Ads.All(a => a.IsBuilt) && !tab.AreAdsOver)
                    await AddAdsAsync(tab);
                // A filter may leave little of a page.
                for (var turn = 0; turn < NewsPagesAtOnce && tab.HasMore && !ct.IsCancellationRequested; turn++)
                {
                    var loaded = tab.Kind switch
                    {
                        NewsKind.Mine => await service.GetNewsAsync(tab.Last, ct),
                        NewsKind.Found => await service.SearchNewsAsync(tab.Query, ct),
                        _ => await service.GetRecommendedNewsAsync(refreshes && turn == 0, ct)
                    };
                    if (tab.Kind == NewsKind.Mine && tab.Last is null)
                        tab.Read = service.NewsReadPosition;
                    var known = tab.Messages.Select(m => m.Key).ToHashSet();
                    var fresh = loaded.Messages.Where(m => known.Add(m.Key)).ToList();
                    if (loaded.HasCategories && tab.CategoriesAbove is null && fresh.Count > 0 && (await service.GetNewsCategoriesAsync(ct)).All(c => !c.IsSelected))
                        tab.CategoriesAbove = Feed.Posts(fresh) is [_, _, var third, ..] ? third.Key : null;
                    tab.Messages.AddRange(fresh);
                    tab.Last = loaded.Last ?? tab.Last;
                    // The recommendations end when nothing new comes.
                    tab.HasMore = tab.Kind != NewsKind.Found && loaded.Count > 0 && (tab.Kind == NewsKind.Mine || fresh.Count > 0);
                    if (IsGone())
                        break; // Kept for the next time the tab is open.
                    feed.Add(Fitting(fresh));
                    MarkReadLine();
                    if (feed.PostCount - before >= 10)
                        break;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or System.Text.Json.JsonException)
            {
                tab.WasOffline = service.IsOffline;
                tab.Problem = service.IsOffline ? Tr("Нет связи. Новости обновятся, когда она вернётся.") : Tr("Не удалось загрузить новости.");
            }
            catch (OperationCanceledException)
            {
            }
            tab.IsLoading = false;
            if (IsGone())
                return;
            feed.PlaceAds(); // The end of the feed may be known now.
            ShowState();
        }

        void Refresh()
        {
            var old = Tab();
            if (old.IsLoading)
                return;
            var next = new NewsTab(old.Kind, old.Query) { Filter = old.Filter };
            if (old == found)
                found = next;
            else
                _news[current] = next;
            feed.Clear();
            feed.SetAds([], PlacesOf, Without);
            _ = FetchAsync(refreshes: true);
        }

        // ---- Advertisements: the rules are in Newsfeed.AdPlaces

        async Task AddAdsAsync(NewsTab tab)
        {
            try
            {
                var (ads, first, between) = await service.GetNewsAdsAsync(tab.Kind == NewsKind.Recommended, ct);
                if (tab.Ads.Count == 0)
                    (tab.AdsFirst, tab.AdsBetween) = (first, between);
                tab.AreAdsOver = ads.Count == 0; // Not asked for again until the newsfeed is opened anew.
                var known = tab.Ads.Select(a => a.Ad.Id).ToHashSet();
                tab.Ads = [.. tab.Ads, .. ads.Where(a => !_areAdsHidden && !_reportedAds.Contains((0, a.Ad.Id)) && known.Add(a.Ad.Id)).Select(a => new ShownAd(a.Ad, a.Media, a.Photo))];
                if (tab == Tab() && !ct.IsCancellationRequested)
                    feed.SetAds(tab.Ads, PlacesOf, Without);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or System.Text.Json.JsonException)
            {
                // The posts are shown all the same; the next page asks again.
            }
        }

        List<int> PlacesOf(IReadOnlyList<FeedPost<TelegramMediaItem>> posts, int count)
        {
            var tab = Tab();
            // The whole screen counts, so the places stay right when the window grows.
            var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea.Height / (Root.XamlRoot?.RasterizationScale ?? 1);
            var heights = posts.Select(p =>
            {
                var pictures = p.Files.Count(f => f.Kind == "Изображение" || IsVideoItem(f));
                return Newsfeed.LowestHeight(p.Text.Sum(r => r.Text.Length), pictures, p.Files.Count - pictures);
            }).ToList();
            return Newsfeed.AdPlaces(heights, count, tab.AdsFirst, tab.AdsBetween, screen, !tab.HasMore);
        }

        Action<bool> Without(ShownAd ad) => all =>
        {
            var tab = Tab();
            tab.Ads = all ? [] : tab.Ads.Where(a => a != ad).ToList();
            tab.AreAdsOver |= all;
            feed.SetAds(tab.Ads, PlacesOf, Without);
        };

        // ---- Posts

        void OpenAt(IReadOnlyList<TelegramMediaItem> files, int index)
        {
            if (index < 0)
                return;
            if (!IsAudioItem(files[index]))
            {
                OpenItem(files, index, info);
                return;
            }
            var tracks = files.Where(IsAudioItem).ToList();
            PlayFrom(tracks, tracks.IndexOf(files[index]), null, null);
        }

        void OpenFile(TelegramMediaItem item)
        {
            if (_isBarActive && IsCurrentTrack(item))
                TogglePlay();
            else
                OpenAt(feed.Files, feed.Files.ToList().IndexOf(item));
        }

        void ShowMenu(TelegramMediaItem item, FrameworkElement target, Windows.Foundation.Point at)
        {
            picked = item;
            BuildFileMenu(page, feed.Files, feed.Files.ToList().IndexOf(item)).ShowAt(target, at);
            picked = null;
        }

        void RemovePosts(IReadOnlySet<(long, long)> messages)
        {
            if (ct.IsCancellationRequested)
                return;
            Tab().Messages.RemoveAll(m => messages.Contains(m.Key));
            feed.Remove(messages);
            ShowState();
        }

        void OpenChat(FeedPost<TelegramMediaItem> post)
        {
            if (FindChat(post.ChatId) is not null)
                Navigate(new NavLocation(NavKind.Chat, ChatId: post.ChatId));
            else
                _ = ShowInTelegramAsync(post.ChatId, post.Id, info); // The user has not joined the channel.
        }

        MenuFlyout BuildPostMenu(FeedPost<TelegramMediaItem> post)
        {
            var menu = new MenuFlyout();
            void Add(string text, Action action)
            {
                var entry = new MenuFlyoutItem { Text = text };
                entry.Click += (_, _) => action();
                menu.Items.Add(entry);
            }
            if (FindChat(post.ChatId) is not null)
                Add(Tr($"Перейти в чат «{post.ChatTitle}»"), () => OpenChat(post));
            Add(Tr("Показать в Telegram"), () => _ = ShowInTelegramAsync(post.ChatId, post.Id, info));
            Add(Tr("Копировать ссылку на пост"), () => _ = CopyLinkAsync(post));
            if (Tab().Kind == NewsKind.Mine)
                return menu;
            menu.Items.Add(new MenuFlyoutSeparator());
            Add(Tr("Интересно"), () => _ = RateAsync(post, true));
            Add(Tr("Не интересно"), () => _ = RateAsync(post, false));
            Add(Tr("Скрыть канал из рекомендаций"), () => _ = HideAsync(post));
            if (FindChat(post.ChatId) is null)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                Add(Tr("Подписаться только для новостей…"), () => _ = JoinAsync(post));
            }
            return menu;
        }

        // Says what went wrong instead of letting it pass unseen.
        async Task TryAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
            {
                info.Text = service.IsOffline ? Tr("Нет связи с Telegram.") : Tr("Telegram не выполнил запрос. Попробуйте позже.");
            }
        }

        Task CopyLinkAsync(FeedPost<TelegramMediaItem> post) => TryAsync(async () =>
        {
            var data = new DataPackage();
            data.SetText(await service.GetMessageLinkAsync(post.ChatId, post.Id, ct));
            Clipboard.SetContent(data);
            info.Text = Tr("Ссылка на пост скопирована.");
        });

        Task RateAsync(FeedPost<TelegramMediaItem> post, bool isInteresting) => TryAsync(async () =>
        {
            await service.SetNewsInterestAsync(post.ChatId, post.Id, isInteresting);
            if (!isInteresting)
                RemovePosts(KeysOf(m => m.ChatId == post.ChatId && m.Id >= post.FirstId && m.Id <= post.Id));
            info.Text = isInteresting ? Tr("Спасибо, таких постов будет больше.") : Tr("Спасибо, таких постов будет меньше.");
        });

        HashSet<(long, long)> KeysOf(Func<FeedMessage<TelegramMediaItem>, bool> suits) => Tab().Messages.Where(suits).Select(m => m.Key).ToHashSet();

        Task HideAsync(FeedPost<TelegramMediaItem> post) => TryAsync(async () =>
        {
            await service.HideFromNewsAsync(post.ChatId, true);
            var (tab, before) = (Tab(), Tab().Messages.ToList());
            RemovePosts(KeysOf(m => m.ChatId == post.ChatId));
            SayWithUndo(info, Tr($"Канал «{post.ChatTitle}» скрыт из рекомендаций."), () => TryAsync(async () =>
            {
                await service.HideFromNewsAsync(post.ChatId, false);
                if (tab == Tab() && !ct.IsCancellationRequested)
                {
                    var known = before.Select(m => m.Key).ToHashSet();
                    var later = tab.Messages.Where(m => !known.Contains(m.Key)).ToList(); // Loaded since then.
                    tab.Messages.Clear();
                    tab.Messages.AddRange(before.Concat(later));
                    tab.Top = feed.Top;
                    ShowTab();
                }
                info.Text = Tr($"Канал «{post.ChatTitle}» снова может появляться в рекомендациях.");
            }));
        });

        Task JoinAsync(FeedPost<TelegramMediaItem> post) => TryAsync(async () =>
        {
            if (await service.IsMemberAsync(post.ChatId, ct))
            {
                info.Text = Tr("Вы уже подписаны на этот канал.");
                return;
            }
            var about = Tr($"Вы подпишетесь на канал «{post.ChatTitle}». Его посты будут на вкладке «Мои каналы», а в списках чатов канала не будет.");
            if (!await AskAsync(Tr("Подписаться только для новостей?"), new TextBlock { Text = about, TextWrapping = TextWrapping.Wrap }, Tr("Подписаться")))
                return;
            info.Text = await service.JoinForNewsAsync(post.ChatId) switch
            {
                NewsJoin.Done => Tr($"Вы подписались на «{post.ChatTitle}»."),
                NewsJoin.Requested => Tr("Заявка отправлена. Канал появится, когда её одобрят."),
                _ => Tr("Подписаться не получилось. Попробуйте в приложении Telegram.")
            };
        });

        // ---- What is recommended

        Task ChooseTopicsAsync() => TryAsync(async () =>
        {
            var categories = await service.GetNewsCategoriesAsync(ct);
            var boxes = categories.Select(c => new CheckBox { Content = $"{c.Emoji} {c.Title}".Trim(), IsChecked = c.IsSelected, Tag = c.Id }).ToList();
            var panel = new StackPanel { Spacing = 2 };
            boxes.ForEach(panel.Children.Add);
            if (!await AskAsync(Tr("Что вам интересно?"), new ScrollViewer { Content = panel, MaxHeight = 420 }, Tr("Готово")))
                return;
            await service.SetNewsCategoriesAsync(boxes.Where(b => b.IsChecked == true).Select(b => (int)b.Tag));
            if (ct.IsCancellationRequested || current != 0)
                return;
            (found, searchBox.Text) = (null, "");
            Refresh();
        });

        Task ShowHiddenAsync() => TryAsync(async () =>
        {
            var hidden = await service.GetHiddenNewsChatsAsync(ct);
            var panel = new StackPanel { Spacing = 4 };
            if (hidden.Count == 0)
                panel.Children.Add(new TextBlock { Text = Tr("Скрытых каналов нет."), Foreground = ThemeBrush("MutedBrush") });
            foreach (var (id, title) in hidden)
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                var back = new Button { Content = Tr("Вернуть") };
                AutomationProperties.SetName(back, Tr($"Вернуть «{title}»"));
                back.Click += (_, _) => _ = TryAsync(async () =>
                {
                    back.IsEnabled = false;
                    await service.HideFromNewsAsync(id, false);
                    back.Content = Tr("Возвращён");
                });
                Grid.SetColumn(back, 1);
                row.Children.Add(back);
                panel.Children.Add(row);
            }
            await AskAsync(Tr("Скрытые каналы"), new ScrollViewer { Content = panel, MaxHeight = 420, MinWidth = 320 }, string.Empty, configure: dialog => dialog.CloseButtonText = Tr("Закрыть"));
        });

        // ---- Controls

        void LetDrag(UIElement element, TelegramMediaItem item)
        {
            element.CanDrag = true;
            element.DragStarting += async (_, args) => await HandleOutboundDragStartingAsync(args, [item], info);
        }

        void Search()
        {
            var query = searchBox.Text.Trim();
            if (query == (found?.Query ?? ""))
                return;
            if (found is null)
                _news[0].Top = feed.Top;
            found = query.Length == 0 ? null : new(NewsKind.Found, query) { Filter = Tab().Filter };
            ShowTab();
        }

        tabs.SelectionChanged += index =>
        {
            Tab().Top = feed.Top;
            current = index;
            _ = QuietlyAsync(() => service.SelectNewsTabAsync(index == 0));
            ShowTab();
        };
        refresh.Click += (_, _) => Refresh();
        refreshEntry.Click += (_, _) => Refresh();
        topics.Click += (_, _) => _ = ChooseTopicsAsync();
        hiddenChats.Click += (_, _) => _ = ShowHiddenAsync();
        searchButton.Click += (_, _) => Search();
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
                searchBox.Text = "";
            if (e.Key is VirtualKey.Enter or VirtualKey.Escape)
                Search();
        };
        searchBox.TextChanged += (_, _) =>
        {
            if (searchBox.Text.Length == 0)
                Search(); // Cleared: back to the feed.
        };
        filter.SelectionChanged += (_, _) =>
        {
            if (filter.SelectedIndex < 0 || filter.SelectedIndex == (int)Tab().Filter)
                return;
            Tab().Filter = (NewsFilter)filter.SelectedIndex;
            ShowTab();
            if (feed.PostCount < 10)
                _ = FetchAsync();
        };
        listen.Click += (_, _) =>
        {
            _queue.SetShuffle(false);
            PlayFrom(feed.Files.Where(f => IsAudioItem(f) && f.IsPlayable).ToList(), 0, null, null);
        };
        feed.NearBottom += () =>
        {
            if (Tab().Problem.Length == 0)
                _ = FetchAsync();
        };

        // What is in front of the user counts as seen, and a tab read down to the line as read.
        var seen = new HashSet<(long, long)>();
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        watch.Tick += (_, _) =>
        {
            if (ct.IsCancellationRequested)
            {
                watch.Stop();
                return;
            }
            var tab = Tab();
            if (tab.WasOffline && !service.IsOffline)
                _ = FetchAsync();
            if (!AppWindow.IsVisible || _quickLookOverlay is not null || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
                return;
            var (first, last) = feed.Visible();
            if (last < first || service.IsOffline)
                return;
            foreach (var chat in feed.Posts.Skip(first).Take(last - first + 1).Where(p => seen.Add(p.Key)).GroupBy(p => p.ChatId))
                _ = QuietlyAsync(() => service.ViewNewsAsync(chat.Key, chat.SelectMany(p => p.Files.Select(f => f.MessageId).Append(p.Id)).Distinct()));
            if (tab is not { Kind: NewsKind.Mine, Filter: NewsFilter.All, IsMarkedRead: false })
                return;
            var line = feed.Posts.ToList().FindIndex(p => p.Key == markerAbove);
            var isRead = line >= 0 ? last >= line : !tab.HasMore && last == feed.PostCount - 1;
            if (!isRead || tab.Messages.Count == 0)
                return;
            tab.IsMarkedRead = true;
            _ = QuietlyAsync(() => service.MarkNewsReadAsync(PositionOf(feed.Posts[0])));
        };
        watch.Start();
        ShowTab();
    }
}
