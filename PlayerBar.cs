using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Playback;

namespace TExplorer;

// The music player at the bottom of the window. It keeps playing while the user walks through chats.
public sealed partial class MainWindow
{
    private static readonly double[] PlaybackRates = [0.75, 1, 1.25, 1.5, 2];

    private readonly PlayQueue<TelegramMediaItem, (long, long, int)> _queue = new(i => i.Key);
    private readonly Border _playerHost = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _playerClock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private PlayerBarParts? _bar;
    private Panel? _barStage;
    private string? _queueSource;
    private QueueTail? _queueTail;
    private bool _isQueueGrowing;
    private TaskbarButtons? _taskbarButtons;
    private Action? _onTrackChanged;
    private bool _isBarActive;
    private bool _returnToBar;
    private bool _movingSeek;
    private bool _seekPressed;
    private (long, long, int) _resumeKey;
    private TimeSpan? _resumeAt; // The track is shown but not opened yet: it waits here since the last session.
    private double _volume = 1;
    private double _playbackRate = 1;


    private sealed record PlayerBarParts(
        Border Root, ColumnDefinition TextColumn, ColumnDefinition TimeColumn, FrameworkElement[] DockedOnly, Border Cover, TextBlock Title, TextBlock Performer, FontIcon PlayIcon, Button Play, Button Previous, Button Next,
        Button Shuffle, Button Repeat, Slider Seek, TextBlock Elapsed, TextBlock Total, Button Volume, Button Rate, Button Mine, Button Queue, Flyout QueueList, Grid Timeline, UIElement MineHost, Button Sleep, TextBlock SleepText, Button StageMine, UIElement StageMineHost);

    private sealed partial class ClockConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            ChatModes.Clock(TimeSpan.FromSeconds((double)value));

        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }

    /// <summary>A track is in the player, playing, paused or waiting since the last session.</summary>
    private bool HasTrack => _mediaPlayer is not null || _resumeAt is not null;

    private bool IsPlaying => _mediaPlayer?.PlaybackSession.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Opening or MediaPlaybackState.Buffering;

    private static string ModeKey(TelegramChat chat, TelegramForumTopic? topic) => $"{chat.Id}:{topic?.ForumTopicId ?? 0}";

    // ---- What plays

    /// <param name="source">The chat the playlist comes from. While that chat loads on, its new tracks join the queue.</param>
    /// <param name="tail">Null when the playlist is loaded to its end.</param>
    private void PlayFrom(IReadOnlyList<TelegramMediaItem> tracks, int index, string? source, QueueTail? tail)
    {
        if (index < 0 || index >= tracks.Count || !tracks[index].IsPlayable)
            return;
        var playable = tracks.Where(t => t.IsPlayable).ToList();
        _queue.Start(playable, playable.IndexOf(tracks[index]));
        _queueSource = source;
        _queueTail = tail;
        PlayCurrentInBar();
    }

    /// <summary>A channel may hold years of music, so the queue is loaded little by little, also when its page is closed.
    /// Shuffling chooses from everything, so it loads the list (not the files) to its end while the music plays.</summary>
    private async Task GrowQueueAsync()
    {
        if (_queueSource == RadioSource)
        {
            await GrowRadioAsync();
            return;
        }
        if (_isQueueGrowing)
            return;
        _isQueueGrowing = true;
        try
        {
            while (_queueTail is { } tail && (_queue.Shuffle || _queue.Remaining < 5) && _telegramService is { IsReady: true, IsOffline: false } service)
            {
                var page = await service.SearchChatMediaAsync(tail.ChatId, tail.TopicId, tail.NextFromMessageId, MediaFilterKind.Audio, tail.Query, _workspaceLifetime.Token);
                if (_queueTail != tail)
                    continue; // Something else plays by now, or the page has loaded these tracks itself.
                _queueTail = page.HasMore ? tail with { NextFromMessageId = page.NextFromMessageId } : null;
                var known = _queue.Items.Select(i => i.Key).ToHashSet();
                _queue.Update([.. _queue.Items, .. page.Items.Where(i => i.IsPlayable && !known.Contains(i.Key)).Select(WithLocalCopy)]);
                UpdatePlayerButtons();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            // The next track tries again.
        }
        finally
        {
            _isQueueGrowing = false;
        }
    }

    private bool IsCurrentTrack(TelegramMediaItem item) => HasTrack && _queue.Current?.Key == item.Key;

    private void TogglePlay()
    {
        if (_resumeAt is not null)
        {
            PlayCurrentInBar();
            return;
        }
        if (_mediaPlayer is not { } player)
            return;
        if (IsPlaying)
        {
            player.Pause();
            return;
        }
        var session = player.PlaybackSession;
        if (session.NaturalDuration > TimeSpan.Zero && session.Position >= session.NaturalDuration - TimeSpan.FromMilliseconds(300))
            session.Position = TimeSpan.Zero;
        player.Play();
    }

    /// <summary>The buttons, the media keys and the end of a track all come here.</summary>
    private void SkipTrack(int direction, bool ended = false)
    {
        if (direction < 0 && _mediaPlayer?.PlaybackSession is { } session && session.Position > TimeSpan.FromSeconds(3))
        {
            session.Position = TimeSpan.Zero; // As in any player: first back to the start of the track.
            return;
        }

        if (direction > 0)
            LearnFromListening(ended);
        var previous = _queue.Current?.Key;
        var index = direction < 0 ? _queue.Previous() : _queue.Next(ended);
        if (index < 0)
        {
            UpdatePlayerButtons();
            return;
        }
        if (_queue.Current?.Key == previous && _mediaPlayer is { } player)
        {
            player.PlaybackSession.Position = TimeSpan.Zero;
            player.Play();
        }
        else
            PlayCurrent();
        _ = GrowQueueAsync();
    }

    private void PlayCurrentInBar()
    {
        if (_queue.Current is not { } item)
            return;
        ShowPlayerBar(item);
        _ = AttachMediaStreamAsync(item, element: null, bufferText: null, bufferBar: null, errorHint: _bar?.Performer, CancellationToken.None);
        _onTrackChanged?.Invoke();
        _ = GrowQueueAsync();
    }

    // ---- The bar

    /// <param name="stage">The big player that borrows the controls, or null for the bottom of the window.</param>
    /// <remarks>
    /// Music never goes through MediaPlayerElement: an element that has been removed from the window still
    /// follows its player, and the end of the track crashes the process inside the Windows App SDK.
    /// </remarks>
    private void ShowPlayerBar(TelegramMediaItem item, Panel? stage = null)
    {
        if (_bar is null)
        {
            _bar = BuildPlayerBar();
            _bar.Root.SizeChanged += (_, _) => FitPlayerBar();
            _playerClock.Tick += (_, _) => UpdatePlayerClock();
        }

        // Parent is null for an element of a closed viewer, although the viewer still holds it.
        // From one track to the next the bar stays where it is, or its open menu would close.
        var docked = stage is null;
        if (!docked || _playerHost.Child is null)
        {
            _barStage?.Children.Remove(_bar.Root);
            _barStage = stage;
            _playerHost.Child = null;
            _bar.Root.BorderThickness = new Thickness(docked ? 1 : 0);
            _bar.Root.Margin = docked ? new Thickness(28, 0, 32, 14) : new Thickness(0);
            if (docked)
                _playerHost.Child = _bar.Root;
            else
                stage!.Children.Add(_bar.Root);
        }

        var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
        _bar.Title.Text = title;
        _bar.Performer.Text = performer.Length > 0 ? performer : item.ChatTitle;
        ToolTipService.SetToolTip(_bar.Title, $"{title}\n{item.ChatTitle}");
        _bar.Cover.Child = BuildTrackCover(item, 20);
        if (docked && !_isBarActive)
            Motion.Enter(_playerHost, fromY: 28);
        _isBarActive = docked;
        FitPlayerBar();
        _playerHost.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        _playerClock.Start();
        UpdatePlayerButtons();
        UpdatePlayerClock();
    }

    // In a narrow window the position in the track matters more than the rarely used buttons.
    private void FitPlayerBar()
    {
        if (_bar is null)
            return;
        var docked = _barStage is null;
        var narrow = _bar.Root.ActualWidth is > 0 and < 720;
        foreach (var element in _bar.DockedOnly)
            element.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        if (docked && narrow)
            _bar.Cover.Visibility = Visibility.Collapsed;
        _bar.Shuffle.Visibility = _bar.Repeat.Visibility = docked && narrow ? Visibility.Collapsed : Visibility.Visible;
        _bar.Queue.Visibility = docked && narrow ? Visibility.Collapsed : Visibility.Visible;
        _bar.Rate.Visibility = _playbackRate == 1 || docked && narrow ? Visibility.Collapsed : Visibility.Visible;
        _bar.Sleep.Visibility = !IsSleepSet || docked && narrow ? Visibility.Collapsed : Visibility.Visible;
        if (IsSleepSet)
        {
            var sleep = Tr($"{SleepText}. Нажмите, чтобы отменить");
            _bar.SleepText.Text = SleepShortText;
            _bar.SleepText.Visibility = Visibility.Visible;
            AutomationProperties.SetName(_bar.Sleep, sleep);
            ToolTipService.SetToolTip(_bar.Sleep, sleep);
        }
        // With hardly any room the buttons that every player has come first.
        var isTight = docked && _bar.Root.ActualWidth is > 0 and < 480;
        _bar.MineHost.Visibility = _bar.Volume.Visibility = isTight ? Visibility.Collapsed : Visibility.Visible;
        _bar.StageMineHost.Visibility = docked ? Visibility.Collapsed : Visibility.Visible;
        var textWidth = !docked ? 0.0 : narrow ? 142 : 232;

        // Everything but the timeline in one line: gaps, padding, and what the two groups of buttons ask for.
        double Needed() => 70 + textWidth + (_bar.Cover.Visibility == Visibility.Visible ? 44 : 0) +
            new[] { _bar.Shuffle, _bar.Volume }.Sum(b =>
            {
                var group = (FrameworkElement)b.Parent;
                group.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                return group.DesiredSize.Width;
            });

        // When little is left for the position in the track, it gets a line of its own.
        var width = _bar.Root.ActualWidth > 0 ? _bar.Root.ActualWidth : double.PositiveInfinity;
        var isStacked = width < (docked ? Needed() + 200 : 620);
        Grid.SetRow(_bar.Timeline, isStacked ? 0 : 1);
        Grid.SetColumn(_bar.Timeline, isStacked ? 0 : 3);
        Grid.SetColumnSpan(_bar.Timeline, isStacked ? 5 : 1);
        if (docked && !isTight)
        {
            if (Needed() > width)
                _bar.SleepText.Visibility = Visibility.Collapsed;
            if (Needed() > width)
                _bar.Cover.Visibility = Visibility.Collapsed;
            textWidth = Math.Max(110, textWidth - Math.Max(0, Needed() - width));
        }
        _bar.TextColumn.Width = isTight ? new GridLength(1, GridUnitType.Star) : new GridLength(textWidth);
        _bar.TimeColumn.Width = isTight ? new GridLength(0) : new GridLength(1, GridUnitType.Star); // The name takes what is left.
    }

    private void HidePlayerBar()
    {
        _isBarActive = false;
        _playerClock.Stop();
        Motion.FadeOut(_playerHost); // It came gently, so it does not vanish with a jerk.
        _playerHost.Visibility = Visibility.Collapsed;
    }

    private UIElement BuildTrackCover(TelegramMediaItem item, double iconSize)
    {
        var icon = Icon(GetMediaGlyph(item.Kind), iconSize, ThemeBrush("AccentBrush"));
        if (item.ThumbnailFileId <= 0 && string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
            return KnownOnlineCover(item) is { } path
                ? new Image { Stretch = Stretch.UniformToFill, Source = new BitmapImage { DecodePixelWidth = 120, UriSource = new Uri(path) } }
                : icon;
        var cover = new Grid();
        cover.Children.Add(icon); // Until the picture arrives.
        cover.Children.Add(BuildAudioCover(item, CancellationToken.None));
        return cover;
    }

    private PlayerBarParts BuildPlayerBar()
    {
        // The buttons do not take the focus, so the arrow keys keep moving through the list.
        Button RoundButton(string glyph, string name, Action action, double size = 34, double iconSize = 14)
        {
            var button = Quiet(new Button
            {
                Content = Icon(glyph, iconSize),
                Width = size,
                Height = size,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(size / 2),
                BorderThickness = new Thickness(0),
                AllowFocusOnInteraction = false
            });
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => action();
            return button;
        }

        TextBlock Time() => new()
        {
            FontSize = 11,
            MinWidth = 34,
            Foreground = ThemeBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };

        var row = new Grid { ColumnSpacing = 12 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(200), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Add(FrameworkElement element, int column)
        {
            Grid.SetRow(element, 1);
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }

        var cover = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(8), Background = ThemeBrush("AccentSubtleBrush") };
        Add(cover, 0);

        var title = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(title, "PlayerTitle");
        var performer = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(performer);
        // What is done to the track stands by its name; the buttons on the right are about the player.
        var mine = BuildMyAudioButton(null, 28);
        var mineHost = new Border { Child = mine, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(mineHost, 1);
        var track = new Grid { ColumnSpacing = 4, Children = { text, mineHost } };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Add(track, 1);

        var shuffle = RoundButton("\uE8B1", Tr("Перемешать"), ToggleShuffle);
        var previous = RoundButton("\uE892", Tr("Предыдущий трек"), () => SkipTrack(-1));
        var play = RoundButton("\uE769", Tr("Пауза"), TogglePlay, 40, 16);
        play.Style = AccentButtonStyle;
        play.ClearValue(Control.BackgroundProperty);
        var playIcon = (FontIcon)play.Content;
        playIcon.ClearValue(IconElement.ForegroundProperty); // The accent button knows which colour is readable on it.
        var next = RoundButton("\uE893", Tr("Следующий трек"), () => SkipTrack(1));
        var repeat = RoundButton("\uE8EE", Tr("Повтор"), SwitchRepeat);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var button in new[] { shuffle, previous, play, next, repeat })
            controls.Children.Add(button);
        Add(controls, 2);

        var seek = new Slider
        {
            StepFrequency = 1,
            SmallChange = 5,
            LargeChange = 30,
            VerticalAlignment = VerticalAlignment.Center,
            ThumbToolTipValueConverter = new ClockConverter(),
            AllowFocusOnInteraction = false
        };
        AutomationProperties.SetName(seek, Tr("Место в треке"));
        seek.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _seekPressed = true), handledEventsToo: true);
        seek.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            _seekPressed = false;
            SeekTo(seek.Value);
        }), handledEventsToo: true);
        seek.ValueChanged += (_, e) =>
        {
            if (!_movingSeek && !_seekPressed)
                SeekTo(e.NewValue);
        };
        var elapsed = Time();
        var total = Time();
        var timeline = new Grid { ColumnSpacing = 8 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            timeline.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        timeline.Children.Add(elapsed);
        Grid.SetColumn(seek, 1);
        timeline.Children.Add(seek);
        Grid.SetColumn(total, 2);
        timeline.Children.Add(total);
        Add(timeline, 3);

        // The speed itself is in the menu. Here it is only a reminder, and a click brings the usual one back.
        Button rate = null!;
        rate = RoundButton("\uE916", Tr("Вернуть обычную скорость"), () => SetRate(1));
        AsPill(rate);
        void SetRate(double value)
        {
            _playbackRate = value;
            rate.Content = $"{value:0.##}×";
            if (_mediaPlayer is not null)
                _mediaPlayer.PlaybackSession.PlaybackRate = value;
            FitPlayerBar();
        }

        void AsPill(Button button)
        {
            button.Width = double.NaN;
            button.Height = 28;
            button.Padding = new Thickness(10, 0, 10, 0);
            button.FontSize = 12;
            button.Foreground = ThemeBrush("MutedBrush");
        }

        var sleep = RoundButton("\uE708", Tr("Таймер сна"), () => SetSleep(null));
        AsPill(sleep);
        var sleepText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeBrush("MutedBrush") };
        sleep.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icon("\uE708", 12, ThemeBrush("MutedBrush")), sleepText } };
        var queueList = BuildQueueFlyout();
        var queue = RoundButton("\uE90B", Tr("Очередь"), () => { });
        queue.Flyout = queueList;
        var menu = RoundButton("\uE712", Tr("Ещё"), () => { });
        menu.Flyout = BuildPlayerMenu(menu, SetRate);

        var volume = RoundButton("\uE767", Tr("Громкость"), () => { });
        var volumeSlider = new Slider { Width = 160, Maximum = 100, Value = _volume * 100 };
        AutomationProperties.SetName(volumeSlider, Tr("Громкость"));
        volumeSlider.ValueChanged += (_, e) =>
        {
            _volume = e.NewValue / 100;
            ApplyVolume();
            UpdatePlayerButtons();
        };
        var volumeFlyout = new Flyout { Content = volumeSlider };
        volumeFlyout.Opened += (_, _) => volumeSlider.Focus(FocusState.Programmatic);
        volumeFlyout.Closed += (_, _) => SavePreferences();
        volume.Flyout = volumeFlyout;

        var more = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var stageMine = BuildMyAudioButton(null, 34, isPlain: true);
        var stageMineHost = new Border { Child = stageMine }; // The button itself hides when it has no track.
        more.Children.Add(stageMineHost);
        more.Children.Add(rate);
        more.Children.Add(sleep);
        more.Children.Add(volume);
        more.Children.Add(queue);
        more.Children.Add(menu);
        var divider = new Border { Width = 1, Height = 20, Background = ThemeBrush("BorderBrush"), Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        more.Children.Add(divider);
        var expand = RoundButton("\uE740", Tr("Развернуть плеер"), () =>
        {
            _returnToBar = true;
            ShowCurrentInViewer(reuseExistingPlayer: true);
        });
        var close = RoundButton("\uE711", Tr("Остановить и закрыть"), DisposeActiveMedia, iconSize: 12);
        more.Children.Add(expand);
        more.Children.Add(close);
        Add(more, 4);

        var root = new Border
        {
            Child = row,
            Background = ThemeBrush("CardBrush"),
            BorderBrush = ThemeBrush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 8, 10, 8)
        };
        return new PlayerBarParts(root, row.ColumnDefinitions[1], row.ColumnDefinitions[3], [cover, track, divider, expand, close],
            cover, title, performer, playIcon, play, previous, next, shuffle, repeat, seek, elapsed, total, volume, rate, mine, queue, queueList, timeline, mineHost, sleep, sleepText, stageMine, stageMineHost);
    }

    private void ToggleShuffle()
    {
        _queue.SetShuffle(!_queue.Shuffle);
        UpdatePlayerButtons();
        _ = GrowQueueAsync();
    }

    private void SwitchRepeat()
    {
        _queue.Repeat = _queue.Repeat switch
        {
            RepeatMode.All => RepeatMode.One,
            RepeatMode.One => RepeatMode.Off,
            _ => RepeatMode.All
        };
        UpdatePlayerButtons();
    }

    private void SeekTo(double seconds)
    {
        if (_mediaPlayer is { } player)
            player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
        else if (_resumeAt is not null)
            _resumeAt = TimeSpan.FromSeconds(seconds);
    }

    private void UpdatePlayerClock()
    {
        if (_bar is null || _queue.Current is not { } item)
            return;
        var session = _mediaPlayer?.PlaybackSession;
        var length = session?.NaturalDuration is { } known && known > TimeSpan.Zero ? known : TimeSpan.FromSeconds(item.DurationSeconds);
        var position = _seekPressed ? TimeSpan.FromSeconds(_bar.Seek.Value) : session?.Position ?? _resumeAt ?? TimeSpan.Zero;

        _bar.Elapsed.Text = ChatModes.Clock(position);
        _bar.Total.Text = ChatModes.Clock(length);
        if (_seekPressed)
            return;
        _movingSeek = true;
        _bar.Seek.Maximum = Math.Max(1, length.TotalSeconds);
        _bar.Seek.Value = position.TotalSeconds;
        _movingSeek = false;
        _updateMini?.Invoke();
        if (IsPlaying && DateTimeOffset.Now - _playbackSavedAt > TimeSpan.FromSeconds(10))
            SavePlayback();
    }

    private void UpdateTaskbarButtons()
    {
        if (_tray is not null)
            _tray.Tip = TrayTip();
        var isMusic = IsMusicOn;
        if (isMusic)
            _taskbarButtons ??= new TaskbarButtons(WinRT.Interop.WindowNative.GetWindowHandle(this), direction => SkipTrack(direction), TogglePlay);
        _taskbarButtons?.Update(new(isMusic, isMusic && IsPlaying, _queue.CurrentIndex >= 0, _queue.NextTrack.Exists));
    }

    private void UpdatePlayerButtons()
    {
        UpdateTaskbarButtons();
        if (_bar is null)
            return;

        void Label(Button button, string name)
        {
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
        }

        void Highlight(Button button, bool active) =>
            button.Background = active ? ThemeBrush("AccentSubtleBrush") : ThemeBrush("HoverOffBrush");

        Motion.Swap(_bar.PlayIcon, IsPlaying ? "\uE769" : "\uE768");
        Label(_bar.Play, IsPlaying ? Tr("Пауза") : Tr("Играть"));
        ShowMyAudioState(_bar.Mine, _queue.Current);
        ShowMyAudioState(_bar.StageMine, _queue.Current);
        _bar.Previous.IsEnabled = _queue.CurrentIndex >= 0;
        _bar.Next.IsEnabled = _queue.NextTrack.Exists;
        Highlight(_bar.Shuffle, _queue.Shuffle);
        Label(_bar.Shuffle, _queue.Shuffle ? Tr("Перемешивание включено") : Tr("Перемешать"));
        Highlight(_bar.Repeat, _queue.Repeat != RepeatMode.Off);
        Motion.Swap((FontIcon)_bar.Repeat.Content, _queue.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE");
        Label(_bar.Repeat, _queue.Repeat switch
        {
            RepeatMode.One => Tr("Повтор одного трека"),
            RepeatMode.All => Tr("Повтор всего списка"),
            _ => Tr("Повтор выключен")
        });
        ((FontIcon)_bar.Volume.Content).Glyph = _volume == 0 ? "\uE74F" : "\uE767";
        _onQueueChanged?.Invoke();
        _updateMini?.Invoke();
    }

    private void SavePreferences() => _vm.SaveViewPreferences(
        new ViewPreferences(_sortIndex, (int)_viewMode, _chatModes, _gallerySize, _volume, _colorTheme.Id,
            _cacheDays, _cacheLimit, _cacheCleanedAt, _checksUpdates, _botRecords, _modeOrder.Select(m => (int)m).ToList(), _showsArchive, _language, _playsInBackground, _levelsVolume, _chatList, _findsCovers));
}
