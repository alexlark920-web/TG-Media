using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace TExplorer;

// What plays next: the list behind the button in the player, and the tracks the user puts before the rest.
public sealed partial class MainWindow
{
    private const int ShownUpcoming = 30;

    private Action? _onQueueChanged; // Only while the list is open.

    /// <summary>Music is in the player, playing, paused or waiting since the last session.</summary>
    private bool IsMusicOn => _resumeAt is not null || _mediaPlayer is not null && _activeMediaItem is { } item && IsAudioItem(item);

    /// <summary>Opens the current track of the queue where the last one played: in the bar or in the big player.</summary>
    private void PlayCurrent()
    {
        if (_queue.Current is not { } item)
            return;
        if (_isBarActive)
            PlayCurrentInBar();
        else
            ShowCurrentInViewer(reuseExistingPlayer: false);
        UpdatePlayerButtons();
    }

    private void ShowCurrentInViewer(bool reuseExistingPlayer)
    {
        if (_queue.Current is { } item)
            _ = ShowQuickLookAsync(_queue.IsGuest ? [item] : _queue.Items, _queue.IsGuest ? 0 : _queue.CurrentIndex, keepTypedPlaylist: true, reuseExistingPlayer);
    }

    /// <param name="isNext">Right after the current track, not after the others that were asked for.</param>
    private void AddToQueue(IReadOnlyList<TelegramMediaItem> items, bool isNext)
    {
        var tracks = items.Where(i => i.IsPlayable && IsAudioItem(i)).ToList();
        if (tracks.Count == 0)
            return;
        if (!IsMusicOn || _queue.Current is null)
        {
            PlayFrom(tracks, 0, null, null);
            return;
        }
        _queue.Want(tracks, isNext);
        SavePlayback();
        UpdatePlayerButtons();
        _onTrackChanged?.Invoke();
        var name = ChatModes.ShownTrack(tracks[0].Name, tracks[0].PerformerOrTitle).Title;
        _status.Text = tracks.Count > 1 ? Tr($"Добавлено в очередь: {tracks.Count}.") : isNext ? Tr($"Дальше сыграет «{name}».") : Tr($"«{name}» теперь в очереди.");
    }

    private void AddQueueItems(IList<MenuFlyoutItemBase> menu, IReadOnlyList<TelegramMediaItem> items)
    {
        if (!items.Any(i => i.IsPlayable && IsAudioItem(i)))
            return;
        var next = new MenuFlyoutItem { Text = Tr("Играть следующим") };
        next.Click += (_, _) => AddToQueue(items, isNext: true);
        menu.Add(next);
        var last = new MenuFlyoutItem { Text = Tr("Добавить в очередь") };
        last.Click += (_, _) => AddToQueue(items, isNext: false);
        menu.Add(last);
    }

    private Flyout BuildQueueFlyout()
    {
        var list = new StackPanel { Spacing = 2, Width = 340 };
        var scroll = new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) };
        AutomationProperties.SetAutomationId(scroll, "QueueList");
        var flyout = new Flyout { Content = scroll, Placement = FlyoutPlacementMode.Top };
        var drawn = new List<object?>();

        void Heading(string text, UIElement? action = null)
        {
            var row = new Grid { Margin = new Thickness(8, list.Children.Count == 0 ? 0 : 12, 0, 2), MinHeight = 28 };
            row.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
            if (action is not null)
                row.Children.Add(action);
            list.Children.Add(row);
        }

        UIElement Row(TelegramMediaItem item, Action? play, Action? remove)
        {
            var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
            var content = new Grid { ColumnSpacing = 10 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(6), Background = ThemeBrush("AccentSubtleBrush"), Child = BuildTrackCover(item, 16) });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            if (play is null)
                (name.Foreground, name.FontWeight) = (ThemeBrush("AccentBrush"), FontWeights.SemiBold);
            text.Children.Add(name);
            text.Children.Add(new TextBlock { Text = performer.Length > 0 ? performer : item.ChatTitle, FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            content.Children.Add(text);
            if (play is null)
                return new Border { Child = content, Padding = new Thickness(8, 5, 8, 5) };

            var label = performer.Length > 0 ? $"{performer} — {title}" : title;
            var button = Quiet(new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0)
            });
            AutomationProperties.SetName(button, Tr($"Перейти к треку {label}"));
            button.Click += (_, _) => play();
            if (remove is null)
                return button;
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(button);
            var cross = Quiet(new Button { Content = Icon("\uE711", 11), Width = 30, Height = 30, Padding = new Thickness(0), CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(cross, Tr($"Убрать из очереди {label}"));
            ToolTipService.SetToolTip(cross, Tr("Убрать из очереди"));
            cross.Click += (_, _) => remove();
            Grid.SetColumn(cross, 1);
            row.Children.Add(cross);
            return row;
        }

        void Render()
        {
            var upcoming = _queue.Upcoming(ShownUpcoming);
            List<object?> state = [_queue.Current?.Key, _queue.Remaining, .. _queue.Wanted.Select(w => (object)w.Key), "", .. upcoming.Select(u => (object)u.Track.Key)];
            if (state.SequenceEqual(drawn))
                return;
            drawn = state;
            list.Children.Clear();
            if (_queue.Current is not { } current)
            {
                flyout.Hide();
                return;
            }
            Heading(Tr("Сейчас играет"));
            list.Children.Add(Row(current, null, null));
            if (_queue.Wanted.Count > 0)
            {
                var clear = new HyperlinkButton { Content = Tr("Очистить"), FontSize = 12, Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right };
                clear.Click += (_, _) => Change(_queue.ClearWanted);
                Heading(Tr("Вы добавили"), clear);
                foreach (var item in _queue.Wanted.ToList())
                {
                    list.Children.Add(Row(item, () => { _queue.MoveToWanted(item.Key); PlayCurrent(); }, () => Change(() => _queue.Unwant(item.Key))));
                }
            }
            if (upcoming.Count > 0)
                Heading(Tr("Дальше"));
            foreach (var (item, index) in upcoming)
                list.Children.Add(Row(item, () => { _queue.MoveTo(index); PlayCurrent(); }, null));
            if (upcoming.Count == 0 && _queue.Wanted.Count == 0)
                list.Children.Add(new TextBlock
                {
                    Text = _queue.Repeat == RepeatMode.Off ? Tr("Это последний трек.") : Tr("Это последний трек, потом список начнётся заново."),
                    FontSize = 12,
                    Foreground = ThemeBrush("MutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, 10, 8, 4)
                });
            else if (_queue.Remaining > upcoming.Count)
                list.Children.Add(new TextBlock { Text = Tr($"И ещё {_queue.Remaining - upcoming.Count}"), FontSize = 12, Foreground = ThemeBrush("MutedBrush"), Margin = new Thickness(8, 8, 8, 4) });
        }

        void Change(Action change)
        {
            change();
            SavePlayback();
            UpdatePlayerButtons();
            _onTrackChanged?.Invoke();
        }

        flyout.Opening += (_, _) =>
        {
            drawn = [];
            Render();
            scroll.ChangeView(null, 0, null, disableAnimation: true);
            _onQueueChanged = Render;
        };
        flyout.Closed += (_, _) => _onQueueChanged = null;
        return flyout;
    }

    /// <summary>The rarely used buttons of the player.</summary>
    private MenuFlyout BuildPlayerMenu(Button owner, Action<double> setRate)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (_queue.Current is not { } item)
                return;
            void Add(string glyph, string text, Action action)
            {
                var entry = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                entry.Click += (_, _) => action();
                menu.Items.Add(entry);
            }

            // The buttons there is no room for.
            if (_bar is { } bar)
            {
                if (bar.MineHost.Visibility == Visibility.Collapsed && _barStage is null && bar.Mine.Visibility == Visibility.Visible)
                {
                    var isMine = _myAudio.Find(item.FileId, SongOf(item)) != 0;
                    Add(isMine ? "\uE73E" : "\uE710", isMine ? Tr("Убрать из моих аудиозаписей") : Tr("Добавить в мои аудиозаписи"), () => _ = ToggleMyAudioAsync(item));
                }
                if (bar.Shuffle.Visibility == Visibility.Collapsed)
                {
                    Add("\uE8B1", AutomationProperties.GetName(bar.Shuffle), ToggleShuffle);
                    Add(_queue.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE", AutomationProperties.GetName(bar.Repeat), SwitchRepeat);
                }
                if (bar.Queue.Visibility == Visibility.Collapsed)
                    Add("\uE90B", Tr("Очередь"), () => bar.QueueList.ShowAt(owner));
                if (bar.Volume.Visibility == Visibility.Collapsed)
                    Add("\uE767", Tr("Громкость…"), () => bar.Volume.Flyout.ShowAt(owner));
            }
            var speed = new MenuFlyoutSubItem { Text = Tr("Скорость"), Icon = new FontIcon { Glyph = "\uE916" } };
            foreach (var value in PlaybackRates)
            {
                var entry = new RadioMenuFlyoutItem { Text = $"{value:0.##}×", GroupName = "rate", IsChecked = value == _playbackRate };
                entry.Click += (_, _) => setRate(value);
                speed.Items.Add(entry);
            }
            menu.Items.Add(speed);
            menu.Items.Add(BuildSleepMenu());
            Add("\uE8A0", Tr("Мини-плеер поверх окон"), OpenMiniPlayer);
            menu.Items.Add(new MenuFlyoutSeparator());
            if (item.ChatId != 0)
                Add("\uE8DE", Tr("Отправить в чат…"), () => ForwardPlaying(item));
            if (HasLink(item))
                Add("\uE8A7", Tr("Показать в Telegram"), () => _ = ShowInTelegramAsync(item, _status));
            if (menu.Items[^1] is not MenuFlyoutSeparator)
                menu.Items.Add(new MenuFlyoutSeparator());
            var status = _barStage is null ? _status : _stageStatus ?? _status; // The big player covers the line of the window.
            Add("\uE74E", Tr("Сохранить как…"), () => _ = SaveFileAsAsync(item, status));
            Add("\uE8E5", Tr("Открыть в Windows"), () => _ = DownloadAndOpenAsync(item, status));
        };
        return menu;
    }

    private void ForwardPlaying(TelegramMediaItem item) =>
        _ = ForwardFilesAsync(new FilePage(null, null, _status, () => [item], _ => { }, () => { }, _ => { }, () => true, _ => { }), [item]);
}
