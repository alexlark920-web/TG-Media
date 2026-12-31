using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace TExplorer;

public sealed partial class MainWindow
{
    private MediaPlayer? _mediaPlayer;
    private MediaSource? _mediaSource;
    private TdlibStreamingRandomAccessStream? _mediaStream;
    private MediaPlayerElement? _activeMediaElement;
    private TelegramMediaItem? _activeMediaItem;
    private IReadOnlyList<TelegramMediaItem> _activePlaylist = [];
    private int _activePlaylistIndex = -1;
    private bool _playlistVisible = true;
    private TextBlock? _mediaErrorHint;

    private static bool IsPhotoItem(TelegramMediaItem item) => MediaTypeRules.Of(item.Kind, item.MimeType) == MediaType.Photo;
    private static bool IsVideoItem(TelegramMediaItem item) => MediaTypeRules.Of(item.Kind, item.MimeType) == MediaType.Video;
    private static bool IsAudioItem(TelegramMediaItem item) => MediaTypeRules.Of(item.Kind, item.MimeType) == MediaType.Audio;

    private static (IReadOnlyList<TelegramMediaItem> Playlist, int MappedIndex) BuildTypedPlaylist(
        IReadOnlyList<TelegramMediaItem> source,
        int clickedIndex)
    {
        var target = source[clickedIndex];
        Func<TelegramMediaItem, bool>? predicate = target switch
        {
            var i when IsPhotoItem(i) => IsPhotoItem,
            var i when IsVideoItem(i) => IsVideoItem,
            var i when IsAudioItem(i) => IsAudioItem,
            _ => null
        };

        if (predicate is null)
            return (source, clickedIndex);

        var filtered = new List<TelegramMediaItem>();
        var mapped = 0;
        for (var idx = 0; idx < source.Count; idx++)
        {
            var candidate = source[idx];
            if (!predicate(candidate))
                continue;
            if (idx == clickedIndex)
                mapped = filtered.Count;
            filtered.Add(candidate);
        }

        return filtered.Count > 0 ? (filtered, mapped) : (source, clickedIndex);
    }

    /// <summary>Next or previous file in the viewer. Music follows its own queue.</summary>
    private void StepViewer(int direction)
    {
        if (_quickLookItems is not { Count: > 0 } items || _quickLookIndex < 0)
            return;
        if (IsAudioItem(items[_quickLookIndex]))
            SkipTrack(direction);
        else if (items.Count > 1)
            _ = ShowQuickLookAsync(items, (_quickLookIndex + direction + items.Count) % items.Count, keepTypedPlaylist: true);
    }

    private void DisposeActiveMedia()
    {
        HidePlayerBar();
        StopMedia();
        _queue.Clear();
        _queueSource = null;
        _onTrackChanged?.Invoke();
    }

    private void StopMedia()
    {
        if (_activeMediaElement is not null)
        {
            _activeMediaElement.SetMediaPlayer(null);
            _activeMediaElement = null;
        }

        if (_mediaPlayer is not null)
        {
            _mediaPlayer.MediaEnded -= OnMediaPlayerEnded;
            _mediaPlayer.MediaFailed -= OnMediaPlayerFailed;
            _mediaPlayer.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
            try { _mediaPlayer.Pause(); } catch { }
            _mediaPlayer.Source = null;
            DisposeLater(_mediaPlayer);
            _mediaPlayer = null;
        }

        if (_mediaSource is not null)
        {
            _mediaSource.Dispose();
            _mediaSource = null;
        }

        if (_mediaStream is not null)
        {
            _mediaStream.Dispose();
            _mediaStream = null;
        }

        _activeMediaItem = null;
    }

    // The buttons of MediaPlayerElement handle the last events of a player after it has been taken away from them.
    // A player that is already disposed by then crashes the process inside the Windows App SDK.
    private static async void DisposeLater(MediaPlayer player)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        player.Dispose();
    }

    private void OnMediaPlayerEnded(MediaPlayer sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_mediaPlayer != sender)
            return;

        if (_activeMediaItem is not null && IsAudioItem(_activeMediaItem))
            SkipTrack(1, ended: true);
        else if (_quickLookItems is { } items && _quickLookIndex + 1 < items.Count && IsVideoItem(items[_quickLookIndex + 1]))
            StepViewer(1); // A video does not turn into a slide show of photos.
    });

    private void OnMediaPlayerFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_mediaPlayer != sender)
            return;

        const string message = "Не удалось воспроизвести. Попробуйте открыть файл в программе Windows.";
        if (_isBarActive && _bar is not null)
        {
            _bar.Performer.Text = message;
            ToolTipService.SetToolTip(_bar.Performer, message);
            UpdatePlayerButtons();
        }
        else if (_mediaErrorHint is not null)
            _mediaErrorHint.Text = message;
    });

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_mediaPlayer?.PlaybackSession != sender)
            return;
        UpdatePlayerButtons();
        _onTrackChanged?.Invoke();
    });

    private void MinimizeAudioToMiniPlayer()
    {
        if (_activeMediaItem is null || !IsAudioItem(_activeMediaItem) || _mediaPlayer is null)
        {
            CloseQuickLook();
            return;
        }

        // Remove overlay without disposing the running audio MediaPlayer.
        _returnToBar = false;
        var oldCts = _quickLookCts;
        _quickLookCts = null;
        if (oldCts is not null)
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        if (_quickLookOverlay is not null)
        {
            Root.Children.Remove(_quickLookOverlay);
            _quickLookOverlay = null;
            _quickLookItems = null;
            _quickLookIndex = -1;
        }

        ShowPlayerBar(_activeMediaItem);
        _fileList?.Focus(FocusState.Programmatic);
    }

    private async Task ShowQuickLookAsync(
        IReadOnlyList<TelegramMediaItem> items,
        int index,
        bool keepTypedPlaylist = false,
        bool reuseExistingPlayer = false)
    {
        if (items.Count == 0 || index < 0 || index >= items.Count)
            return;

        if (!reuseExistingPlayer)
            RemoveQuickLook();
        else if (_quickLookOverlay is not null)
            Root.Children.Remove(_quickLookOverlay);

        var (playlist, mappedIndex) = keepTypedPlaylist
            ? (items, index)
            : BuildTypedPlaylist(items, index);

        _activePlaylist = playlist;
        _activePlaylistIndex = mappedIndex;
        _quickLookItems = playlist;
        _quickLookIndex = mappedIndex;

        var localCts = CancellationTokenSource.CreateLinkedTokenSource(_workspaceCts?.Token ?? CancellationToken.None);
        _quickLookCts = localCts;
        var item = playlist[mappedIndex];
        var isPhoto = IsPhotoItem(item);
        var isVideo = IsVideoItem(item);
        var isAudio = IsAudioItem(item);
        // A list of names is of no use next to a photo.
        var hasPlaylist = playlist.Count > 1 && (isAudio || isVideo) && !playlist.Any(IsPhotoItem);
        var showPlaylistPanel = _playlistVisible && hasPlaylist;
        if (isAudio)
        {
            if (ReferenceEquals(_queue.Items, playlist))
                _queue.MoveTo(mappedIndex);
            else
            {
                _queue.Start(playlist, mappedIndex);
                _queueSource = null;
            }
        }
        if (isVideo || isAudio)
            HidePlayerBar(); // Music goes on behind a photo or a document, but not behind a video or another player.

        var overlay = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(195, 10, 12, 18))
        };
        overlay.Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, overlay))
                CloseQuickLook();
        };

        var modal = new Border
        {
            Background = ThemeBrush("CardBrush"),
            BorderBrush = ThemeBrush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(20),
            MaxWidth = 1180,
            MaxHeight = 760,
            Margin = new Thickness(28),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var grid = new Grid { RowSpacing = 12, ColumnSpacing = 16 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = showPlaylistPanel ? new GridLength(290) : new GridLength(isPhoto || isVideo || isAudio ? 0 : 290) });

        // Header
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(Icon(GetMediaGlyph(item.Kind), 18, ThemeBrush("AccentBrush")));

        var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = isAudio && !string.IsNullOrWhiteSpace(item.PerformerOrTitle) ? item.PerformerOrTitle : item.Name,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var streamBadgeText = new TextBlock
        {
            Text = item.IsDownloaded
                ? $"В локальном кэше · {FormatSize(item.Size)}"
                : $"{item.Kind} · {mappedIndex + 1} из {playlist.Count}" + (item.Size > 0 ? $" · {FormatSize(item.Size)}" : string.Empty),
            FontSize = 11,
            Foreground = ThemeBrush("MutedBrush")
        };
        titleStack.Children.Add(streamBadgeText);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        var headerBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (hasPlaylist)
        {
            var plToggle = new Button
            {
                Content = IconLabel("\uE90B", $"Плейлист ({playlist.Count})"),
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 0, 10, 0),
                Background = showPlaylistPanel ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(1),
                BorderBrush = ThemeBrush("BorderBrush")
            };
            plToggle.Click += (_, _) =>
            {
                _playlistVisible = !_playlistVisible;
                _ = ShowQuickLookAsync(playlist, mappedIndex, keepTypedPlaylist: true, reuseExistingPlayer: isAudio || isVideo);
            };
            headerBtns.Children.Add(plToggle);
        }

        if (isAudio)
        {
            var minBtn = new Button
            {
                Content = Icon("\uE921", 12),
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(minBtn, "Свернуть в мини-плеер");
            minBtn.Click += (_, _) => MinimizeAudioToMiniPlayer();
            headerBtns.Children.Add(minBtn);
        }

        var closeBtn = new Button
        {
            Content = Icon("\uE711", 13),
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(closeBtn, "Закрыть (Esc)");
        closeBtn.Click += (_, _) => CloseQuickLook();
        headerBtns.Children.Add(closeBtn);
        Grid.SetColumn(headerBtns, 2);
        header.Children.Add(headerBtns);
        Grid.SetColumnSpan(header, 2);
        grid.Children.Add(header);

        // Center Stage
        var stageFrame = new Border
        {
            Background = ThemeBrush("SubtleBrush"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(isVideo ? 0 : 12)
        };
        var stageHost = new Grid();
        stageFrame.Child = stageHost;
        Grid.SetRow(stageFrame, 1);
        grid.Children.Add(stageFrame);

        TextBlock? streamErrorHint = null;
        ProgressBar? audioBufferBar = null;

        if (isPhoto && _telegramService is not null)
        {
            var zoomScroll = new ScrollViewer
            {
                ZoomMode = ZoomMode.Enabled,
                MinZoomFactor = 0.5f,
                MaxZoomFactor = 5.0f,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            var photoHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            zoomScroll.Content = photoHost;
            stageHost.Children.Add(zoomScroll);

            if (!string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
            {
                try
                {
                    var thumbBytes = Convert.FromBase64String(item.MiniThumbnailBase64);
                    var thumbImg = new Image { Stretch = Stretch.Uniform, Opacity = 0.65 };
                    _ = LoadBytesIntoImageAsync(thumbImg, thumbBytes);
                    photoHost.Children.Add(thumbImg);
                }
                catch { }
            }

            var loadingStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 10
            };
            var ring = new ProgressRing { IsActive = true, Width = 32, Height = 32 };
            var loadingText = new TextBlock
            {
                Text = "Загружаем полноразмерное изображение…",
                Foreground = ThemeBrush("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            loadingStack.Children.Add(ring);
            loadingStack.Children.Add(loadingText);
            stageHost.Children.Add(loadingStack);

            var zoomControls = new Border
            {
                Background = ThemeBrush("CardBrush"),
                BorderBrush = ThemeBrush("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 4, 6, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 10)
            };
            var zRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var zoomOut = new Button { Content = Icon("\uE71F", 12), Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            var zoomReset = new Button { Content = "100%", Height = 28, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 0, 8, 0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), FontSize = 11 };
            var zoomIn = new Button { Content = Icon("\uE8A3", 12), Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            zoomOut.Click += (_, _) => zoomScroll.ChangeView(null, null, Math.Max(0.5f, zoomScroll.ZoomFactor - 0.25f));
            zoomReset.Click += (_, _) => zoomScroll.ChangeView(0, 0, 1.0f);
            zoomIn.Click += (_, _) => zoomScroll.ChangeView(null, null, Math.Min(5.0f, zoomScroll.ZoomFactor + 0.25f));
            zRow.Children.Add(zoomOut);
            zRow.Children.Add(zoomReset);
            zRow.Children.Add(zoomIn);
            zoomControls.Child = zRow;
            stageHost.Children.Add(zoomControls);

            _ = LoadFullResPreviewAsync(_telegramService, item.FileId, photoHost, loadingStack, ring, loadingText, overlay, localCts.Token);
        }
        else if (isVideo && _telegramService is not null)
        {
            var mpe = new MediaPlayerElement
            {
                AreTransportControlsEnabled = true,
                AutoPlay = true,
                Stretch = Stretch.Uniform
            };
            mpe.TransportControls.IsZoomButtonVisible = true;
            _activeMediaElement = mpe;
            stageHost.Children.Add(mpe);

            streamErrorHint = new TextBlock
            {
                Text = string.Empty,
                Foreground = ThemeBrush("WarningTextBrush"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(12)
            };
            stageHost.Children.Add(streamErrorHint);

            if (reuseExistingPlayer && _mediaPlayer is not null && ReferenceEquals(_activeMediaItem, item))
                mpe.SetMediaPlayer(_mediaPlayer);
            else
                _ = AttachMediaStreamAsync(item, mpe, streamBadgeText, null, streamErrorHint, localCts.Token);
        }
        else if (isAudio && _telegramService is not null)
        {
            var audioStage = new Grid { RowSpacing = 14, Margin = new Thickness(18) };
            audioStage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            audioStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            audioStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var centerInfo = new StackPanel
            {
                Spacing = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var artFrame = new Border
            {
                Width = 176,
                Height = 176,
                CornerRadius = new CornerRadius(20),
                Background = ThemeBrush("AccentSubtleBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = item.ThumbnailFileId > 0 || !string.IsNullOrWhiteSpace(item.MiniThumbnailBase64)
                    ? BuildAudioCover(item, localCts.Token)
                    : Icon(GetMediaGlyph(item.Kind), 64, ThemeBrush("AccentBrush"))
            };
            centerInfo.Children.Add(artFrame);
            centerInfo.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(item.PerformerOrTitle) ? item.Name : item.PerformerOrTitle,
                FontSize = 18,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420
            });
            centerInfo.Children.Add(new TextBlock
            {
                Text = $"{item.ChatTitle} · {item.Date.LocalDateTime:dd.MM.yyyy HH:mm}" +
                       (item.DurationSeconds > 0 ? $" · {TimeSpan.FromSeconds(item.DurationSeconds):mm\\:ss}" : string.Empty),
                FontSize = 12,
                Foreground = ThemeBrush("MutedBrush"),
                TextAlignment = TextAlignment.Center
            });

            var modeBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            var shuffleBtn = new Button
            {
                Content = IconLabel("\uE8B1", _queue.Shuffle ? "Перемеш. вкл" : "Перемешать"),
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Background = _queue.Shuffle ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent),
                BorderBrush = ThemeBrush("BorderBrush"),
                BorderThickness = new Thickness(1)
            };
            shuffleBtn.Click += (_, _) =>
            {
                _queue.SetShuffle(!_queue.Shuffle);
                shuffleBtn.Background = _queue.Shuffle ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent);
                shuffleBtn.Content = IconLabel("\uE8B1", _queue.Shuffle ? "Перемеш. вкл" : "Перемешать");
            };

            var repeatLabel = _queue.Repeat switch
            {
                RepeatMode.One => "Повтор: 1",
                RepeatMode.All => "Повтор: все",
                _ => "Повтор: выкл"
            };
            var repeatBtn = new Button
            {
                Content = IconLabel("\uE8EE", repeatLabel),
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Background = _queue.Repeat != RepeatMode.Off ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent),
                BorderBrush = ThemeBrush("BorderBrush"),
                BorderThickness = new Thickness(1)
            };
            repeatBtn.Click += (_, _) =>
            {
                _queue.Repeat = _queue.Repeat switch
                {
                    RepeatMode.Off => RepeatMode.All,
                    RepeatMode.All => RepeatMode.One,
                    _ => RepeatMode.Off
                };
                repeatBtn.Background = _queue.Repeat != RepeatMode.Off ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent);
                repeatBtn.Content = IconLabel("\uE8EE", _queue.Repeat switch
                {
                    RepeatMode.One => "Повтор: 1",
                    RepeatMode.All => "Повтор: все",
                    _ => "Повтор: выкл"
                });
            };
            modeBtns.Children.Add(shuffleBtn);
            modeBtns.Children.Add(repeatBtn);
            centerInfo.Children.Add(modeBtns);

            streamErrorHint = new TextBlock
            {
                Text = string.Empty,
                Foreground = ThemeBrush("WarningTextBrush"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            };
            centerInfo.Children.Add(streamErrorHint);
            audioStage.Children.Add(centerInfo);

            audioBufferBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = item.IsDownloaded ? 100 : 0,
                Height = 4,
                CornerRadius = new CornerRadius(2)
            };
            Grid.SetRow(audioBufferBar, 1);
            audioStage.Children.Add(audioBufferBar);

            var controls = new Grid();
            Grid.SetRow(controls, 2);
            audioStage.Children.Add(controls);
            ShowPlayerBar(item, controls);

            stageHost.Children.Add(audioStage);

            if (!reuseExistingPlayer || _mediaPlayer is null || !ReferenceEquals(_activeMediaItem, item))
                _ = AttachMediaStreamAsync(item, element: null, streamBadgeText, audioBufferBar, streamErrorHint, localCts.Token);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
            {
                try
                {
                    var thumbBytes = Convert.FromBase64String(item.MiniThumbnailBase64);
                    var thumbImg = new Image { Stretch = Stretch.Uniform, Opacity = 0.35 };
                    _ = LoadBytesIntoImageAsync(thumbImg, thumbBytes);
                    stageHost.Children.Add(thumbImg);
                }
                catch { }
            }

            var badgeStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8
            };
            badgeStack.Children.Add(Icon(GetMediaGlyph(item.Kind), 48, ThemeBrush("AccentBrush")));
            badgeStack.Children.Add(new TextBlock
            {
                Text = item.Extension,
                FontSize = 28,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = ThemeBrush("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            badgeStack.Children.Add(new TextBlock
            {
                Text = item.Kind,
                FontSize = 14,
                Foreground = ThemeBrush("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            stageHost.Children.Add(badgeStack);
        }

        // Right Column: Playlist Sidebar OR Metadata Inspector
        if (showPlaylistPanel)
        {
            var plBorder = new Border
            {
                Background = ThemeBrush("SubtleBrush"),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10)
            };
            var plGrid = new Grid { RowSpacing = 8 };
            plGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            plGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            plGrid.Children.Add(new TextBlock
            {
                Text = $"Плейлист · {mappedIndex + 1} / {playlist.Count}",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ThemeBrush("MutedBrush"),
                Margin = new Thickness(6, 2, 0, 0)
            });

            var plScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var plRepeater = new ItemsRepeater
            {
                ItemsSource = playlist,
                Layout = new StackLayout { Spacing = 4 },
                ItemTemplate = new DelegateElementFactory(
                    create: () =>
                    {
                        var row = new Border
                        {
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(8, 6, 8, 6),
                            BorderThickness = new Thickness(0)
                        };
                        var holder = new ExplorerRowHolder();
                        row.Tag = holder;
                        row.Tapped += (_, _) =>
                        {
                            if (holder.List is not null && holder.Index >= 0 && holder.Index != _activePlaylistIndex)
                                _ = ShowQuickLookAsync(holder.List, holder.Index, keepTypedPlaylist: true);
                        };
                        row.PointerEntered += (_, _) =>
                        {
                            if (holder.Index != _activePlaylistIndex)
                                row.Background = ThemeBrush("CardHoverBrush");
                        };
                        row.PointerExited += (_, _) =>
                        {
                            row.Background = holder.Index == _activePlaylistIndex
                                ? ThemeBrush("AccentSubtleBrush")
                                : new SolidColorBrush(Colors.Transparent);
                        };
                        return row;
                    },
                    bind: (el, data) =>
                    {
                        var row = (Border)el;
                        var holder = (ExplorerRowHolder)row.Tag;
                        var plItem = (TelegramMediaItem)data;
                        var plIdx = ((IList<TelegramMediaItem>)playlist).IndexOf(plItem);
                        holder.Item = plItem;
                        holder.List = playlist;
                        holder.Index = plIdx;
                        var active = plIdx == mappedIndex;

                        row.Background = active ? ThemeBrush("AccentSubtleBrush") : new SolidColorBrush(Colors.Transparent);

                        var rg = new Grid { ColumnSpacing = 8 };
                        rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
                        rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        rg.Children.Add(new Border
                        {
                            Width = 3,
                            Height = 16,
                            CornerRadius = new CornerRadius(2),
                            Background = ThemeBrush("AccentBrush"),
                            Opacity = active ? 1 : 0,
                            VerticalAlignment = VerticalAlignment.Center
                        });

                        var icon = Icon(active ? "\uE768" : GetMediaGlyph(plItem.Kind), 13, active ? ThemeBrush("AccentBrush") : ThemeBrush("MutedBrush"));
                        Grid.SetColumn(icon, 1);
                        rg.Children.Add(icon);

                        var txt = new TextBlock
                        {
                            Text = IsAudioItem(plItem) && !string.IsNullOrWhiteSpace(plItem.PerformerOrTitle)
                                ? plItem.PerformerOrTitle
                                : plItem.Name,
                            FontSize = 12,
                            FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(txt, 2);
                        rg.Children.Add(txt);

                        var rightLabel = plItem.DurationSeconds > 0
                            ? TimeSpan.FromSeconds(plItem.DurationSeconds).ToString(@"mm\:ss")
                            : (plItem.Size > 0 ? FormatSize(plItem.Size) : string.Empty);
                        if (!string.IsNullOrEmpty(rightLabel))
                        {
                            var rt = new TextBlock
                            {
                                Text = rightLabel,
                                FontSize = 10,
                                Foreground = ThemeBrush("MutedBrush"),
                                VerticalAlignment = VerticalAlignment.Center
                            };
                            Grid.SetColumn(rt, 3);
                            rg.Children.Add(rt);
                        }

                        row.Child = rg;
                    })
            };
            plScroll.Content = plRepeater;
            Grid.SetRow(plScroll, 1);
            plGrid.Children.Add(plScroll);
            plBorder.Child = plGrid;
            Grid.SetRow(plBorder, 1);
            Grid.SetColumn(plBorder, 1);
            grid.Children.Add(plBorder);
        }
        else if (!isPhoto && !isVideo && !isAudio)
        {
            var metaStack = new StackPanel { Spacing = 8 };
            metaStack.Children.Add(new TextBlock { Text = "Свойства файла", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            metaStack.Children.Add(MetaRow("Тип", $"{item.Kind} ({item.MimeType})"));
            metaStack.Children.Add(MetaRow("Размер", item.Size > 0 ? FormatSize(item.Size) : "Неизвестен"));
            metaStack.Children.Add(MetaRow("Дата", item.Date.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss")));
            metaStack.Children.Add(MetaRow("Источник", item.ChatTitle));
            if (item.Width > 0 && item.Height > 0)
                metaStack.Children.Add(MetaRow("Разрешение", $"{item.Width} × {item.Height} px"));
            if (item.DurationSeconds > 0)
                metaStack.Children.Add(MetaRow("Длительность", TimeSpan.FromSeconds(item.DurationSeconds).ToString(@"mm\:ss")));
            if (!string.IsNullOrWhiteSpace(item.PerformerOrTitle))
                metaStack.Children.Add(MetaRow("Трек", item.PerformerOrTitle));
            if (!string.IsNullOrWhiteSpace(item.Caption))
                metaStack.Children.Add(MetaRow("Подпись", item.Caption));

            var metaScroll = new ScrollViewer { Content = metaStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetRow(metaScroll, 1);
            Grid.SetColumn(metaScroll, 1);
            grid.Children.Add(metaScroll);
        }

        // Footer Navigation & Actions
        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var navBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var prevBtn = new Button { Content = IconLabel("\uE76B", "Предыдущий"), Height = 34, CornerRadius = new CornerRadius(9), IsEnabled = playlist.Count > 1 };
        prevBtn.Click += (_, _) => StepViewer(-1);
        var nextBtn = new Button { Content = IconLabel("\uE76C", "Следующий"), Height = 34, CornerRadius = new CornerRadius(9), IsEnabled = playlist.Count > 1 };
        nextBtn.Click += (_, _) => StepViewer(1);
        navBtns.Children.Add(prevBtn);
        navBtns.Children.Add(nextBtn);
        footer.Children.Add(navBtns);

        var actionBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var quickStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = ThemeBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var saveBtn = new Button { Content = IconLabel("\uE74E", "Сохранить как…"), Height = 34, CornerRadius = new CornerRadius(9) };
        saveBtn.Click += (_, _) => _ = SaveFileAsAsync(item, quickStatus);
        var openBtn = new Button
        {
            Content = IconLabel("\uE8E5", "Открыть в Windows"),
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Style = AccentButtonStyle
        };
        openBtn.Click += (_, _) => _ = DownloadAndOpenAsync(item, quickStatus);
        actionBtns.Children.Add(quickStatus);
        actionBtns.Children.Add(saveBtn);
        actionBtns.Children.Add(openBtn);
        Grid.SetColumn(actionBtns, 1);
        footer.Children.Add(actionBtns);

        Grid.SetRow(footer, 2);
        Grid.SetColumnSpan(footer, 2);
        grid.Children.Add(footer);

        modal.Child = grid;
        overlay.Children.Add(modal);
        Grid.SetRowSpan(overlay, 2);
        _quickLookOverlay = overlay;
        Root.Children.Add(overlay);
        closeBtn.Focus(FocusState.Programmatic);
        await Task.CompletedTask;
    }

    private UIElement BuildAudioCover(TelegramMediaItem item, CancellationToken ct)
    {
        var img = new Image { Stretch = Stretch.UniformToFill };
        _ = LoadThumbnailIntoImageAsync(item, img, ct);
        return img;
    }

    private async Task AttachMediaStreamAsync(
        TelegramMediaItem item,
        MediaPlayerElement? element,
        TextBlock? bufferText,
        ProgressBar? bufferBar,
        TextBlock? errorHint,
        CancellationToken ct)
    {
        if (_telegramService is null)
            return;

        StopMedia();
        _activeMediaItem = item;
        _mediaErrorHint = errorHint;
        var isAudio = IsAudioItem(item);

        try
        {
            var player = new MediaPlayer { AutoPlay = true };
            if (isAudio)
            {
                player.Volume = _volume;
                player.MediaOpened += (sender, _) => sender.PlaybackSession.PlaybackRate = _playbackRate;
                AttachMediaKeys(player);
            }
            player.MediaEnded += OnMediaPlayerEnded;
            player.MediaFailed += OnMediaPlayerFailed;
            player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
            _mediaPlayer = player;
            if (element is not null)
                element.SetMediaPlayer(player);

            if (item.IsDownloaded && !string.IsNullOrEmpty(item.LocalPath) && File.Exists(item.LocalPath))
            {
                _mediaSource = MediaSource.CreateFromUri(new Uri(item.LocalPath));
                player.Source = isAudio ? DescribedForWindows(_mediaSource, item) : _mediaSource;
                if (bufferText is not null)
                    bufferText.Text = $"Локальный кэш · {FormatSize(item.Size)}";
                if (bufferBar is not null)
                    bufferBar.Value = 100;
                return;
            }

            if (bufferText is not null)
                bufferText.Text = "Запускаем потоковую буферизацию через TDLib…";

            var stream = new TdlibStreamingRandomAccessStream(
                _telegramService,
                item.FileId,
                item.Size,
                state => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_activeMediaItem?.FileId != state.FileId || bufferText is null)
                        return;

                    if (state.IsDownloadingCompleted)
                    {
                        bufferText.Text = $"В кэше · {FormatSize(state.TotalSize)}";
                        if (bufferBar is not null) bufferBar.Value = 100;
                    }
                    else if (state.TotalSize > 0)
                    {
                        var pct = Math.Clamp((double)state.DownloadedSize * 100.0 / state.TotalSize, 0, 100);
                        bufferText.Text = $"Поток TDLib · загружено {FormatSize(state.DownloadedSize)} из {FormatSize(state.TotalSize)} ({pct:0}%)";
                        if (bufferBar is not null) bufferBar.Value = pct;
                    }
                }));

            _mediaStream = stream;
            await stream.InitializeAsync(ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(_mediaStream, stream))
            {
                stream.Dispose();
                return;
            }

            var mime = string.IsNullOrWhiteSpace(item.MimeType)
                ? (IsAudioItem(item) ? "audio/mpeg" : "video/mp4")
                : item.MimeType;
            _mediaSource = MediaSource.CreateFromStream(stream, mime);
            player.Source = isAudio ? DescribedForWindows(_mediaSource, item) : _mediaSource;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (errorHint is not null)
                errorHint.Text = "Не удалось запустить потоковое воспроизведение. Нажмите «Открыть в Windows».";
        }
    }

    /// <summary>Lets the media keys and the Windows volume panel switch tracks.</summary>
    private void AttachMediaKeys(MediaPlayer player)
    {
        var commands = player.CommandManager;
        commands.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        commands.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        void Skip(int direction) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_mediaPlayer == player)
                SkipTrack(direction);
        });
        commands.NextReceived += (_, e) =>
        {
            e.Handled = true;
            Skip(1);
        };
        commands.PreviousReceived += (_, e) =>
        {
            e.Handled = true;
            Skip(-1);
        };
    }

    private static MediaPlaybackItem DescribedForWindows(MediaSource source, TelegramMediaItem item)
    {
        var (title, performer) = ChatModes.TrackText(item.Name, item.PerformerOrTitle);
        var described = new MediaPlaybackItem(source);
        var properties = described.GetDisplayProperties();
        properties.Type = Windows.Media.MediaPlaybackType.Music;
        properties.MusicProperties.Title = title;
        properties.MusicProperties.Artist = performer;
        described.ApplyDisplayProperties(properties);
        return described;
    }

    private void CloseQuickLook()
    {
        if (_returnToBar && _activeMediaItem is not null && IsAudioItem(_activeMediaItem))
        {
            MinimizeAudioToMiniPlayer();
            return;
        }
        RemoveQuickLook();
        if (!_isBarActive)
            DisposeActiveMedia();
    }

    // The music of the player at the bottom is left alone.
    private void RemoveQuickLook()
    {
        var oldCts = _quickLookCts;
        _quickLookCts = null;
        if (oldCts is not null)
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        if (!_isBarActive)
            StopMedia();

        if (_quickLookOverlay is not null)
        {
            Root.Children.Remove(_quickLookOverlay);
            _quickLookOverlay = null;
            _quickLookItems = null;
            _quickLookIndex = -1;
            _fileList?.Focus(FocusState.Programmatic);
        }
    }
}
