using System.Collections.ObjectModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.Text;

namespace TExplorer;

// The feed of a chat: posts one under another, with their texts, pictures and files.
public sealed partial class MainWindow
{
    private const double FeedWidth = 640;

    /// <summary>Lays out pictures in even rows; see <see cref="Feed.Arrange"/>.</summary>
    private sealed partial class PictureRows(IReadOnlyList<(int Width, int Height)> sizes) : Panel
    {
        private IReadOnlyList<FeedPlace> _places = [];

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? FeedWidth : availableSize.Width;
            (_places, var height) = Feed.Arrange(sizes, width, gap: 4, maxHeight: 560);
            for (var i = 0; i < Children.Count; i++)
                Children[i].Measure(new Size(_places[i].Width, _places[i].Height));
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            for (var i = 0; i < Children.Count && i < _places.Count; i++)
                Children[i].Arrange(new Rect(_places[i].X, _places[i].Y, _places[i].Width, _places[i].Height));
            return finalSize;
        }
    }

    /// <param name="open">Opens a file, which is then shown among the other files of the feed.</param>
    /// <param name="menu">Shows the menu of a file.</param>
    /// <param name="drag">Lets a file be dragged out of the window.</param>
    private sealed class FeedView(
        MainWindow window,
        Action<TelegramMediaItem> open,
        Action<TelegramMediaItem, FrameworkElement, Point> menu,
        Action<UIElement, TelegramMediaItem> drag,
        CancellationToken ct)
    {
        private readonly List<FeedMessage<TelegramMediaItem>> _messages = [];
        private readonly ObservableCollection<FeedPost<TelegramMediaItem>> _posts = [];
        private readonly ItemsRepeater _list = new() { Layout = new StackLayout { Spacing = 12 }, MaxWidth = FeedWidth, Margin = new Thickness(0, 4, 0, 16) };
        private readonly List<WeakReference<Button>> _tracks = []; // Tag: marks the row when its track plays. Posts come and go while scrolling.
        private ScrollViewer? _view;
        private List<ShownAd> _ads = [];
        private Dictionary<(long, long), (ShownAd Ad, bool IsAfter)> _places = []; // By the post an advertisement stands before or after.
        private Func<IReadOnlyList<FeedPost<TelegramMediaItem>>, int, List<int>>? _placesOf;
        private Func<ShownAd, Action<bool>>? _removed;

        public event Action? NearBottom;

        /// <summary>What a post can be used for besides its files; without it a card has no button for more.</summary>
        public Func<FeedPost<TelegramMediaItem>, MenuFlyout>? PostMenu { get; init; }

        /// <summary>Opens the chat of a post. Without it the chat opens here.</summary>
        public Action<FeedPost<TelegramMediaItem>>? OpenChat { get; init; }

        /// <summary>What stands above a post, such as the line where the user stopped reading.</summary>
        public Func<FeedPost<TelegramMediaItem>, UIElement?>? Above { get; init; }

        /// <summary>Where the page tells what has become of a reaction.</summary>
        public TextBlock? Info { get; init; }

        public IReadOnlyList<FeedPost<TelegramMediaItem>> Posts => _posts;

        public int Count => _messages.Count;
        public int PostCount => _posts.Count;

        /// <summary>From the newest post to the oldest, inside a post in its own order.</summary>
        public IReadOnlyList<TelegramMediaItem> Files => _posts.SelectMany(p => p.Files).ToList();

        public ScrollViewer View
        {
            get
            {
                if (_view is not null)
                    return _view;
                _list.ItemTemplate = new DelegateElementFactory(() => new Border(), (element, post) => ((Border)element).Child = BuildWithAd((FeedPost<TelegramMediaItem>)post));
                _list.ItemsSource = _posts;
                _view = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = true, Visibility = Visibility.Collapsed };
                AutomationProperties.SetName(_view, Tr("Лента"));
                _view.ViewChanged += (_, _) => AskForMore();
                _list.SizeChanged += (_, _) => AskForMore(); // A page of short posts may not fill the window.
                return _view;
            }
        }

        /// <summary>Shows in the posts which track plays now.</summary>
        public void MarkCurrent()
        {
            _tracks.RemoveAll(t => !t.TryGetTarget(out _));
            foreach (var track in _tracks)
            {
                if (track.TryGetTarget(out var button))
                    ((Action)button.Tag)();
            }
        }

        private void AskForMore()
        {
            if (_view is { Visibility: Visibility.Visible, ActualHeight: > 0 } view && _posts.Count > 0 && view.VerticalOffset >= view.ScrollableHeight - 800)
                NearBottom?.Invoke();
        }

        public void Clear()
        {
            _messages.Clear();
            _posts.Clear();
            _view?.ChangeView(null, 0, null, true);
        }

        public void Add(IReadOnlyList<FeedMessage<TelegramMediaItem>> page)
        {
            var known = _messages.Select(m => m.Key).ToHashSet();
            _messages.AddRange(page.Where(m => known.Add(m.Key)));
            Update();
        }

        public void Remove(IReadOnlySet<(long ChatId, long Id)> messages)
        {
            _messages.RemoveAll(m => messages.Contains(m.Key));
            Update();
        }

        /// <param name="placesOf">Before which posts so many advertisements stand; the number of posts means after the last one.</param>
        /// <param name="removed">What to do when the user has reported one.</param>
        public void SetAds(List<ShownAd> ads, Func<IReadOnlyList<FeedPost<TelegramMediaItem>>, int, List<int>> placesOf, Func<ShownAd, Action<bool>> removed)
        {
            (_ads, _placesOf, _removed) = (ads, placesOf, removed);
            PlaceAds();
        }

        public void PlaceAds()
        {
            var places = new Dictionary<(long, long), (ShownAd, bool)>();
            foreach (var (at, ad) in (_placesOf?.Invoke(_posts, _ads.Count) ?? []).Zip(_ads))
                places[_posts[Math.Min(at, _posts.Count - 1)].Key] = (ad, at == _posts.Count);
            var changed = places.Keys.Concat(_places.Keys).Where(key => places.GetValueOrDefault(key) != _places.GetValueOrDefault(key)).ToHashSet();
            _places = places;
            Rebuild(changed);
        }

        /// <summary>Builds these posts anew.</summary>
        public void Rebuild(IReadOnlySet<(long, long)> keys)
        {
            for (var i = 0; i < _posts.Count && keys.Count > 0; i++)
            {
                if (keys.Contains(_posts[i].Key))
                    _posts[i] = _posts[i];
            }
        }

        private FrameworkElement BuildWithAd(FeedPost<TelegramMediaItem> post)
        {
            var card = BuildPost(post);
            var above = Above?.Invoke(post);
            var hasAd = _places.TryGetValue(post.Key, out var place);
            if (above is null && !hasAd)
                return card;
            var stack = new StackPanel { Spacing = 12 };
            if (above is not null)
                stack.Children.Add(above);
            stack.Children.Add(card);
            if (hasAd)
            {
                place.Ad.IsBuilt = true;
                stack.Children.Insert(place.IsAfter ? stack.Children.Count : stack.Children.Count - 1, window.BuildAd(place.Ad, isBar: false, _removed!(place.Ad), ct));
            }
            return stack;
        }

        /// <summary>The posts at least partly in front of the user, by their numbers. Empty when the last one is before the first.</summary>
        public (int First, int Last) Visible()
        {
            var (first, last) = (0, -1);
            if (_view is not { Visibility: Visibility.Visible, ActualHeight: > 0 } view)
                return (first, last);
            for (var i = 0; i < _posts.Count; i++)
            {
                if (_list.TryGetElement(i) is not FrameworkElement { ActualHeight: > 0 } element)
                    continue;
                var y = element.TransformToVisual(view).TransformPoint(new Point()).Y;
                if (y + element.ActualHeight <= 0 || y >= view.ActualHeight)
                    continue;
                if (last < 0)
                    first = i;
                last = i;
            }
            return (first, last);
        }

        // Only the posts that have changed are replaced, so that the page does not jump.
        private void Update()
        {
            var posts = Feed.Posts(_messages);
            var ids = posts.Select(p => p.Key).ToHashSet();
            for (var i = _posts.Count - 1; i >= 0; i--)
            {
                if (!ids.Contains(_posts[i].Key))
                    _posts.RemoveAt(i);
            }
            for (var i = 0; i < posts.Count; i++)
            {
                if (i == _posts.Count || _posts[i].Key != posts[i].Key)
                    _posts.Insert(i, posts[i]);
                else if (!_posts[i].Files.SequenceEqual(posts[i].Files))
                    _posts[i] = posts[i];
            }
            PlaceAds();
        }

        /// <summary>The first visible post and how far it is scrolled past the edge.</summary>
        public ((long, long, int) Key, double Past)? Top
        {
            get
            {
                if (_view is not { VerticalOffset: > 0 } view)
                    return null;
                for (var i = 0; i < _posts.Count; i++)
                {
                    if (_list.TryGetElement(i) is not FrameworkElement { ActualHeight: > 0 } element)
                        continue;
                    var y = element.TransformToVisual(view).TransformPoint(new Point()).Y;
                    if (y + element.ActualHeight > 0 && y < view.ActualHeight)
                        return ((_posts[i].ChatId, _posts[i].Id, 0), -y);
                }
                return null;
            }
        }

        public void ScrollTo(((long, long, int) Key, double Past) top)
        {
            var index = _posts.ToList().FindIndex(p => p.Key == (top.Key.Item1, top.Key.Item2));
            if (index < 0 || _view is not { } view)
                return;
            view.UpdateLayout();
            var element = (FrameworkElement)_list.GetOrCreateElement(index);
            element.UpdateLayout();
            element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0, VerticalOffset = -top.Past });
        }

        private Border BuildPost(FeedPost<TelegramMediaItem> post)
        {
            var body = new StackPanel { Spacing = 10 };
            var date = post.Date.LocalDateTime;
            var head = new Grid { ColumnSpacing = 10 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var who = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            if (post.ChatTitle.Length > 0)
            {
                var chat = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Inlines = { new Run { Text = post.ChatTitle, FontWeight = FontWeights.SemiBold } } };
                AutomationProperties.SetName(chat, Tr($"Открыть чат «{post.ChatTitle}»"));
                chat.Click += (_, _) =>
                {
                    if (OpenChat is null)
                        window.Navigate(new NavLocation(NavKind.Chat, ChatId: post.ChatId));
                    else
                        OpenChat(post);
                };
                who.Inlines.Add(chat);
            }
            if (post.Author.Length > 0 && post.Author != post.ChatTitle)
                who.Inlines.Add(new Run { Text = (post.ChatTitle.Length > 0 ? " · " : "") + post.Author, FontWeight = FontWeights.SemiBold });
            if (post.ForwardedFrom.Length > 0)
                who.Inlines.Add(new Run { Text = (who.Inlines.Count > 0 ? " · " : "") + Tr($"Переслано: {post.ForwardedFrom}"), Foreground = window.ThemeBrush("MutedBrush") });
            head.Children.Add(who);
            var when = new TextBlock { Text = date.ToString(date.Year == DateTime.Now.Year ? "d MMMM, HH:mm" : "d MMMM yyyy, HH:mm", Texts.Culture), FontSize = 12, Foreground = window.ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            // With nothing on the left the date would hang alone on the right.
            Grid.SetColumn(when, who.Inlines.Count > 0 ? 1 : 0);
            head.Children.Add(when);
            if (PostMenu is not null)
            {
                var more = window.Quiet(new Button { Content = Icon("\uE712", 13), Width = 32, Height = 28, Padding = new Thickness(0), Margin = new Thickness(-4, -4, -8, -4), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(0) });
                AutomationProperties.SetName(more, Tr("Ещё о посте"));
                ToolTipService.SetToolTip(more, Tr("Ещё"));
                more.Click += (_, _) => PostMenu(post).ShowAt(more);
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(more, 2);
                head.Children.Add(more);
            }
            body.Children.Add(head);

            var pictures = post.Files.Where(f => f.Kind == "Изображение" || IsVideoItem(f)).ToList();
            if (pictures.Count > 0)
            {
                var rows = new PictureRows(pictures.Select(p => (p.Width, p.Height)).ToList());
                foreach (var picture in pictures)
                    rows.Children.Add(BuildPicture(picture, isLarge: pictures.Count < 3));
                body.Children.Add(rows);
            }
            foreach (var file in post.Files.Except(pictures))
                body.Children.Add(BuildFile(file));
            if (post.Text.Count > 0)
                body.Children.Add(window.BuildPostText(post.Text));
            if (post.Files.Any(window.IsSaved))
                body.Children.Add(window.BuildTagMarks(post.Files));
            if (post.Note.Length > 0)
                body.Children.Add(new TextBlock { Text = post.Note, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = window.ThemeBrush("MutedBrush"), IsTextSelectionEnabled = true });
            if (Info is not null && post.ChatId != window._telegramService?.SavedMessagesChatId)
                body.Children.Add(window.BuildReactions(post.ChatId, post.FirstId, Info));

            var card = window.Card();
            card.Padding = new Thickness(18, 14, 18, 16);
            card.Child = body;
            return card;
        }

        private Button Clickable(TelegramMediaItem item, UIElement content, string name)
        {
            var button = new Button
            {
                Content = content,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = window.ThemeBrush("SubtleBrush"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            window.SetHover(button, "SubtleHoverBrush");
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => open(item);
            button.ContextRequested += (_, e) =>
            {
                menu(item, button, e.TryGetPosition(button, out var at) ? at : new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                e.Handled = true;
            };
            drag(button, item);
            return button;
        }

        private Button BuildPicture(TelegramMediaItem item, bool isLarge)
        {
            var picture = new Grid();
            picture.Children.Add(Icon(GetMediaGlyph(item.Kind), 34, window.ThemeBrush("SubtleTextBrush")));
            var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            picture.Children.Add(image);
            var visible = CancellationTokenSource.CreateLinkedTokenSource(ct);
            image.Unloaded += (_, _) => visible.Cancel(); // Gives its place in the download queue to visible ones.
            _ = LoadAsync();
            async Task LoadAsync()
            {
                await window.LoadThumbnailIntoImageAsync(item, image, visible.Token);
                // The preview is made for tiles and is blurred at the width of a post.
                if (isLarge && item.Kind == "Изображение" && Math.Max(item.Width, item.Height) > 500)
                    await window.LoadThumbnailIntoImageAsync(item with { ThumbnailFileId = item.FileId }, image, visible.Token, decodeWidth: 1280);
            }

            if (IsVideoItem(item))
            {
                picture.Children.Add(new Border
                {
                    Width = 52,
                    Height = 52,
                    CornerRadius = new CornerRadius(26),
                    Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Icon("\uE768", 20, new SolidColorBrush(Microsoft.UI.Colors.White))
                });
            }
            return Clickable(item, picture, item.Kind == "Изображение" ? Tr("Фото") : $"{Tr(item.Kind)}, {ChatModes.Clock(TimeSpan.FromSeconds(item.DurationSeconds))}");
        }

        private FrameworkElement BuildFile(TelegramMediaItem item)
        {
            var isAudio = IsAudioItem(item);
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 8, 14, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = Icon(!item.IsPlayable ? "\uE783" : isAudio ? "\uE768" : GetMediaGlyph(item.Kind), 17, window.ThemeBrush(item.IsPlayable ? "AccentBrush" : "WarningTextBrush"));
            var hasPreview = item.IsPlayable && (item.ThumbnailFileId > 0 || !string.IsNullOrWhiteSpace(item.MiniThumbnailBase64));
            var tile = new Border
            {
                Width = hasPreview ? 56 : 40,
                Height = hasPreview ? 56 : 40,
                CornerRadius = new CornerRadius(8),
                Background = window.ThemeBrush("AccentStrongBgBrush"),
                BackgroundTransition = Motion.Hover(),
                Child = icon
            };
            var sign = tile; // What shows that the track plays.
            if (hasPreview)
            {
                var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                image.Source = window._miniThumbCache.GetValueOrDefault((item.ChatId, item.MessageId, item.FileId));
                var visible = CancellationTokenSource.CreateLinkedTokenSource(ct);
                image.Unloaded += (_, _) => visible.Cancel();
                _ = window.LoadThumbnailIntoImageAsync(item, image, visible.Token);
                var preview = new Grid();
                tile.Child = preview;
                if (isAudio)
                {
                    preview.Children.Add(image);
                    icon.FontSize = 12;
                    sign = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BackgroundTransition = Motion.Hover(), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = icon };
                    preview.Children.Add(sign);
                }
                else
                {
                    preview.Children.Add(icon); // Until the picture arrives.
                    preview.Children.Add(image);
                    image.ImageOpened += (_, _) => icon.Visibility = Visibility.Collapsed; // It would show through a transparent picture.
                }
            }
            row.Children.Add(tile);
            var (title, performer) = item.Kind == "Аудио" ? ChatModes.ShownTrack(item.Name, item.PerformerOrTitle) : item.Kind == "Голосовое" ? (Tr("Голосовое сообщение"), "") : (item.Name, "");
            var details = !item.IsPlayable ? item.Problem : string.Join(" · ", new[]
            {
                performer,
                isAudio && item.DurationSeconds > 0 ? ChatModes.Clock(TimeSpan.FromSeconds(item.DurationSeconds)) : "",
                item.Size > 0 ? FormatSize(item.Size) : ""
            }.Where(t => t.Length > 0));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Children.Add(name);
            text.Children.Add(new TextBlock { Text = details, FontSize = 12, Foreground = window.ThemeBrush(item.IsPlayable ? "MutedBrush" : "WarningTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var button = Clickable(item, row, title);
            ToolTipService.SetToolTip(button, title);
            if (isAudio && item.IsPlayable)
            {
                row.Background = window.ThemeBrush("HoverOffBrush");
                row.BackgroundTransition = Motion.Hover();
                void Mark()
                {
                    var isCurrent = window.IsCurrentTrack(item);
                    row.Background = window.ThemeBrush(isCurrent ? "AccentSubtleBrush" : "HoverOffBrush");
                    sign.Background = isCurrent ? window.ThemeBrush("AccentBrush") : hasPreview ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)) : window.ThemeBrush("AccentStrongBgBrush");
                    Motion.Swap(icon, isCurrent && window.IsPlaying ? "\uE769" : "\uE768");
                    icon.Foreground = isCurrent ? window.ThemeBrush("CardBrush") : hasPreview ? new SolidColorBrush(Microsoft.UI.Colors.White) : window.ThemeBrush("AccentBrush");
                    name.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
                    if (isCurrent)
                        name.Foreground = window.ThemeBrush("AccentBrush");
                    else
                        name.ClearValue(TextBlock.ForegroundProperty);
                    AutomationProperties.SetName(button, !isCurrent ? title : window.IsPlaying ? Tr($"{title}, играет") : Tr($"{title}, на паузе"));
                }
                button.Tag = (Action)Mark;
                _tracks.Add(new(button));
                Mark();
            }
            if (item.Kind != "Аудио")
                return button;
            var track = new Grid { ColumnSpacing = 6 };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            track.Children.Add(button);
            var mine = window.BuildMyAudioButton(item);
            Grid.SetColumn(mine, 1);
            track.Children.Add(mine);
            return track;
        }
    }

    /// <param name="onLink">Handles the links instead of the browser.</param>
    private TextBlock BuildPostText(IReadOnlyList<FeedRun> runs, Action<string>? onLink = null)
    {
        var block = new TextBlock { FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        Run Plain(FeedRun part)
        {
            var run = new Run { Text = part.Text };
            if (part.Style.HasFlag(FeedStyle.Bold))
                run.FontWeight = FontWeights.SemiBold;
            if (part.Style.HasFlag(FeedStyle.Italic) || part.Style.HasFlag(FeedStyle.Quote))
                run.FontStyle = FontStyle.Italic;
            if (part.Style.HasFlag(FeedStyle.Code))
                run.FontFamily = new FontFamily("Consolas");
            if (part.Style.HasFlag(FeedStyle.Quote))
                run.Foreground = ThemeBrush("MutedBrush");
            run.TextDecorations = (part.Style.HasFlag(FeedStyle.Underline) ? TextDecorations.Underline : TextDecorations.None) |
                                  (part.Style.HasFlag(FeedStyle.Strikethrough) ? TextDecorations.Strikethrough : TextDecorations.None);
            return run;
        }
        foreach (var part in runs)
        {
            if (part.Style.HasFlag(FeedStyle.Hidden))
            {
                var cover = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Foreground = ThemeBrush("AccentBrush") };
                cover.Inlines.Add(new Run { Text = Tr("[скрытый текст]") });
                cover.Click += (_, _) =>
                {
                    var at = block.Inlines.IndexOf(cover);
                    block.Inlines.RemoveAt(at);
                    block.Inlines.Insert(at, Plain(part));
                };
                block.Inlines.Add(cover);
            }
            else if (part.Url is not null)
            {
                var link = new Hyperlink { Foreground = ThemeBrush("AccentBrush"), UnderlineStyle = UnderlineStyle.None };
                if (onLink is null)
                    link.NavigateUri = new Uri(part.Url);
                else
                    link.Click += (_, _) => onLink(part.Url);
                link.Inlines.Add(Plain(part));
                ToolTipService.SetToolTip(link, part.Url); // The words may promise another address.
                block.Inlines.Add(link);
            }
            else
            {
                block.Inlines.Add(Plain(part));
            }
        }
        return block;
    }

    // ---- The order of the view modes

    private static (string Glyph, string Name) ModeLabel(ChatMode mode) => mode switch
    {
        ChatMode.Gallery => ("\uE91B", Tr("Галерея")),
        ChatMode.Playlist => ("\uE8D6", Tr("Плейлист")),
        ChatMode.Feed => ("\uE8A1", Tr("Лента")),
        _ => ("\uE8B7", Tr("Файлы"))
    };

    private void MoveMode(ChatMode mode, int to)
    {
        _modeOrder = ChatModes.Move(_modeOrder, mode, to);
        SavePreferences();
    }

    private Border BuildModeOrderCard()
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = Tr("Режимы чатов"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Tr("В таком порядке идут вкладки над файлами. Первый режим открывается сам, если для чата вы не выбрали другой."),
            FontSize = 13,
            Foreground = ThemeBrush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        var rows = AtMost(new StackPanel { Spacing = 4 }, 340);
        panel.Children.Add(rows);

        void Fill(string? focused = null)
        {
            rows.Children.Clear();
            for (var i = 0; i < _modeOrder.Count; i++)
            {
                var (mode, index) = (_modeOrder[i], i);
                var (glyph, name) = ModeLabel(mode);
                var row = new Grid { ColumnSpacing = 4, Padding = new Thickness(14, 4, 4, 4), Background = ThemeBrush("SubtleBrush"), CornerRadius = new CornerRadius(20) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = IconLabel(glyph, name);
                label.HorizontalAlignment = HorizontalAlignment.Left;
                if (i == 0)
                    label.Children.Add(new TextBlock { Text = Tr("по умолчанию"), FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(label);
                foreach (var (step, arrow, word) in new[] { (-1, "\uE70E", Tr("выше")), (1, "\uE70D", Tr("ниже")) })
                {
                    var button = Quiet(new Button
                    {
                        Content = Icon(arrow, 12),
                        Width = 32,
                        Height = 32,
                        Padding = new Thickness(0),
                        CornerRadius = new CornerRadius(16),
                        BorderThickness = new Thickness(0),
                        IsEnabled = index + step >= 0 && index + step < _modeOrder.Count
                    });
                    var title = $"{name}: {word}";
                    AutomationProperties.SetName(button, title);
                    ToolTipService.SetToolTip(button, char.ToUpper(word[0]) + word[1..]);
                    button.Click += (_, _) =>
                    {
                        MoveMode(mode, index + step);
                        Fill(title);
                    };
                    Grid.SetColumn(button, step < 0 ? 1 : 2);
                    row.Children.Add(button);
                    if (title == focused)
                        button.Loaded += (_, _) => button.Focus(FocusState.Programmatic); // The rows are new, the keyboard stays with the same mode.
                }
                rows.Children.Add(row);
            }
        }
        Fill();
        var card = Card();
        card.Child = panel;
        return card;
    }
}
