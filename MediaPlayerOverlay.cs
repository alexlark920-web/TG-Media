using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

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
    private bool _isSteppingViewer;
    private TextBlock? _mediaErrorHint;
    private TextBlock? _stageStatus; // Of the big player: what became of saving and opening.
    private ((long, long, int) Key, string Path) _trackFile; // The last track that is complete on this PC.
    private Action<string>? _onTrackFile;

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
        var wasMusic = IsMusicOn; // A video that has stopped the music does not make it forgotten.
        StopMedia();
        _resumeAt = null;
        if (wasMusic && !_isClosing)
        {
            SavedPlayback.Forget(PlaybackPath);
            SetSleep(null);
            if (_mini is not null)
                ShowFromAnywhere();
        }
        _queue.Clear();
        _queueSource = null;
        _queueTail = null;
        UpdateTaskbarButtons();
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

        if (_sleepsAfterTrack)
        {
            SetSleep(null);
            UpdatePlayerButtons();
        }
        else if (_activeMediaItem is not null && IsAudioItem(_activeMediaItem))
            SkipTrack(1, ended: true);
        else if (_quickLookItems is { } items && _quickLookIndex + 1 < items.Count && IsVideoItem(items[_quickLookIndex + 1]))
            StepViewer(1); // A video does not turn into a slide show of photos.
    });

    private void OnMediaPlayerFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_mediaPlayer != sender)
            return;

        var message = Tr("Не удалось воспроизвести. Попробуйте открыть файл в программе Windows.");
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
        if (!IsPlaying)
            SavePlayback();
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

        // From one file to the next only the content changes: fading would flash the page behind.
        _isSteppingViewer = _quickLookOverlay is not null;
        if (_quickLookOverlay is not null)
            Motion.NoFadeOut(_quickLookOverlay);
        if (!reuseExistingPlayer)
            RemoveQuickLook();
        else if (_quickLookOverlay is not null)
            Root.Children.Remove(_quickLookOverlay);

        var (playlist, mappedIndex) = keepTypedPlaylist
            ? (items, index)
            : BuildTypedPlaylist(items, index);

        _photo = null;
        _activePlaylist = playlist;
        _activePlaylistIndex = mappedIndex;
        _quickLookItems = playlist;
        _quickLookIndex = mappedIndex;

        var localCts = CancellationTokenSource.CreateLinkedTokenSource(_workspaceCts?.Token ?? CancellationToken.None);
        _quickLookCts = localCts;
        var item = playlist[mappedIndex];
        var isVideo = IsVideoItem(item);
        var isAudio = IsAudioItem(item);
        // A list of names is of no use next to a photo.
        var hasPlaylist = playlist.Count > 1 && (isAudio || isVideo) && !playlist.Any(IsPhotoItem);
        var showPlaylistPanel = _playlistVisible && hasPlaylist;
        if (isAudio)
        {
            // The queue may have grown since this list was shown: it is still the same playlist.
            var queued = _queue.Items.Select((track, i) => (track.Key, i)).ToDictionary(x => x.Key, x => x.i);
            if (_queue.IsGuest && playlist.Count == 1 && item.Key == _queue.Current?.Key)
            {
                // It plays before the rest of the queue, not instead of it.
            }
            else if (ReferenceEquals(_queue.Items, playlist))
                _queue.MoveTo(mappedIndex);
            else if (_queueSource is not null && playlist.All(i => queued.ContainsKey(i.Key)))
                _queue.MoveTo(queued[playlist[mappedIndex].Key]);
            else
            {
                _queue.Start(playlist, mappedIndex);
                _queueSource = null;
                _queueTail = null;
            }
        }
        if (isVideo || isAudio)
            HidePlayerBar(); // Music goes on behind a photo or a document, but not behind a video or another player.
        if (IsPhotoItem(item))
        {
            ShowPhoto(item, playlist, mappedIndex, localCts.Token);
            return;
        }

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
        if (!isAudio)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Music has all of its buttons in the player.
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = showPlaylistPanel ? new GridLength(290) : new GridLength(isVideo || isAudio ? 0 : 290) });

        // Header
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(Icon(GetMediaGlyph(item.Kind), 18, ThemeBrush("AccentBrush")));

        var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = isAudio && !string.IsNullOrWhiteSpace(item.ChatTitle) ? item.ChatTitle : item.Name, // The track itself is named under its cover.
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var streamBadgeText = new TextBlock
        {
            Text = item.IsDownloaded
                ? Tr($"Скачан · {FormatSize(item.Size)}")
                : Tr($"{Tr(item.Kind)} · {mappedIndex + 1} из {playlist.Count}") + (item.Size > 0 ? $" · {FormatSize(item.Size)}" : string.Empty),
            FontSize = 11,
            Foreground = ThemeBrush("MutedBrush")
        };
        titleStack.Children.Add(streamBadgeText);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        var headerBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var quickStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = ThemeBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (isAudio)
        {
            _stageStatus = quickStatus;
            headerBtns.Children.Add(quickStatus);
        }
        if (hasPlaylist)
        {
            var plToggle = new Button
            {
                Content = IconLabel("\uE90B", Tr($"Плейлист ({playlist.Count})")),
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(10, 0, 10, 0),
                Background = showPlaylistPanel ? ThemeBrush("AccentSubtleBrush") : ThemeBrush("HoverOffBrush"),
                BorderThickness = new Thickness(1),
                BorderBrush = ThemeBrush("BorderBrush")
            };
            SetHover(plToggle, "HoverBrush");
            plToggle.Click += (_, _) =>
            {
                _playlistVisible = !_playlistVisible;
                _ = ShowQuickLookAsync(playlist, mappedIndex, keepTypedPlaylist: true, reuseExistingPlayer: isAudio || isVideo);
            };
            headerBtns.Children.Add(plToggle);
        }

        if (isAudio)
        {
            var minBtn = Quiet(new Button
            {
                Content = Icon("\uE921", 12),
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0)
            });
            AutomationProperties.SetName(minBtn, Tr("Свернуть в мини-плеер"));
            ToolTipService.SetToolTip(minBtn, Tr("Свернуть в мини-плеер"));
            minBtn.Click += (_, _) => MinimizeAudioToMiniPlayer();
            headerBtns.Children.Add(minBtn);
        }

        var closeBtn = Quiet(new Button
        {
            Content = Icon("\uE711", 13),
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0)
        });
        AutomationProperties.SetName(closeBtn, Tr("Закрыть"));
        ToolTipService.SetToolTip(closeBtn, Tr("Закрыть (Esc)"));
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

        if (isVideo && _telegramService is not null)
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
            if (_adInViewer?.Media?.Key != item.Key)
                _ = ShowVideoAdsAsync(item, mpe, localCts.Token);
        }
        else if (isAudio && _telegramService is not null)
        {
            var audioStage = new Grid { RowSpacing = 14, Margin = new Thickness(18) };
            audioStage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            audioStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            audioStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
            var coverHost = new Grid();
            var centerInfo = new StackPanel
            {
                Spacing = Covers.Gap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var note = Icon(GetMediaGlyph(item.Kind), 64, ThemeBrush("AccentBrush")); // Until a picture arrives, or for good.
            AutomationProperties.SetName(note, Tr("Нет обложки"));
            var cover = new Grid
            {
                CornerRadius = new CornerRadius(20),
                Background = ThemeBrush("AccentSubtleBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { note }
            };
            AutomationProperties.SetAutomationId(cover, "StageCover");
            var titleText = new TextBlock
            {
                Text = title,
                FontSize = 18,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
                MaxWidth = 420
            };
            ToolTipService.SetToolTip(titleText, title);
            var author = new TextBlock
            {
                Text = performer,
                FontSize = 14,
                Foreground = ThemeBrush("MutedBrush"),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 420,
                Visibility = performer.Length > 0 ? Visibility.Visible : Visibility.Collapsed
            };
            AutomationProperties.SetAutomationId(author, "StageAuthor");
            async Task ShowAlbumAsync(string path)
            {
                var line = Covers.AuthorLine(performer, await Covers.AlbumInFileAsync(path), title);
                if (localCts.IsCancellationRequested || line.Length == 0)
                    return;
                author.Text = line;
                author.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(author, line);
            }
            // Where it comes from. The length stands under the slider, the exact time in the properties.
            var details = new TextBlock
            {
                Text = item.ChatTitle + (item.ChatId == 0 ? "" : $" · {item.Date.LocalDateTime:dd.MM.yyyy}"), // Music of the profile has no date.
                FontSize = 12,
                Foreground = ThemeBrush("SubtleTextBrush"),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 420
            };
            streamErrorHint = new TextBlock
            {
                Text = string.Empty,
                Foreground = ThemeBrush("WarningTextBrush"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 420
            };
            var text = new StackPanel { Spacing = 4, Children = { titleText, author, details, streamErrorHint } };
            centerInfo.Children.Add(cover);
            centerInfo.Children.Add(text);
            coverHost.Children.Add(centerInfo);
            audioStage.Children.Add(coverHost);

            var detailsHeight = 20.0;
            void FitCover()
            {
                if (coverHost.ActualHeight <= 0 || text.ActualHeight <= 0)
                    return;
                var hasDetails = details.Visibility == Visibility.Visible;
                if (hasDetails)
                    detailsHeight = details.ActualHeight + text.Spacing;
                var (side, showsDetails) = Covers.Fit(coverHost.ActualWidth, coverHost.ActualHeight, text.ActualHeight - (hasDetails ? detailsHeight : 0), detailsHeight);
                cover.Visibility = side > 0 ? Visibility.Visible : Visibility.Collapsed;
                cover.Width = cover.Height = side;
                note.FontSize = Math.Max(1, side * 0.35);
                details.Visibility = showsDetails ? Visibility.Visible : Visibility.Collapsed;
            }
            coverHost.SizeChanged += (_, _) => FitCover();
            text.SizeChanged += (_, _) => FitCover();
            _ = ShowCoverAsync(item, cover, path => _ = ShowAlbumAsync(path), localCts.Token);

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
                Text = Tr(item.Kind),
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
                Text = Tr($"Плейлист · {mappedIndex + 1} / {playlist.Count}"),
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
                            {
                                row.BackgroundTransition ??= Motion.Hover();
                                row.Background = ThemeBrush("HoverBrush");
                            }
                        };
                        row.PointerExited += (_, _) =>
                        {
                            row.Background = holder.Index == _activePlaylistIndex
                                ? ThemeBrush("AccentSubtleBrush")
                                : ThemeBrush("HoverOffBrush");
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

                        row.Background = active ? ThemeBrush("AccentSubtleBrush") : ThemeBrush("HoverOffBrush");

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
                            Text = !IsAudioItem(plItem) ? plItem.Name
                                : ChatModes.ShownTrack(plItem.Name, plItem.PerformerOrTitle) is var (song, by) && by.Length > 0 ? $"{by} — {song}" : song,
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
                                FontSize = 11,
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
        else if (!isVideo && !isAudio)
        {
            var metaStack = new StackPanel { Spacing = 8 };
            metaStack.Children.Add(new TextBlock { Text = Tr("Свойства файла"), FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            metaStack.Children.Add(MetaRow(Tr("Тип"), $"{Tr(item.Kind)} ({item.MimeType})"));
            metaStack.Children.Add(MetaRow(Tr("Размер"), item.Size > 0 ? FormatSize(item.Size) : Tr("Неизвестен")));
            metaStack.Children.Add(MetaRow(Tr("Дата"), item.Date.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss")));
            metaStack.Children.Add(MetaRow(Tr("Чат"), item.ChatTitle));
            if (item.Width > 0 && item.Height > 0)
                metaStack.Children.Add(MetaRow(Tr("Разрешение"), $"{item.Width} × {item.Height} px"));
            if (item.DurationSeconds > 0)
                metaStack.Children.Add(MetaRow(Tr("Длительность"), TimeSpan.FromSeconds(item.DurationSeconds).ToString(@"mm\:ss")));
            if (!string.IsNullOrWhiteSpace(item.PerformerOrTitle))
                metaStack.Children.Add(MetaRow(Tr("Трек"), item.PerformerOrTitle));
            if (!string.IsNullOrWhiteSpace(item.Caption))
                metaStack.Children.Add(MetaRow(Tr("Подпись"), item.Caption));

            var metaScroll = new ScrollViewer { Content = metaStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetRow(metaScroll, 1);
            Grid.SetColumn(metaScroll, 1);
            grid.Children.Add(metaScroll);
        }

        // Footer Navigation & Actions
        if (!isAudio)
        {
            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var navBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var prevBtn = new Button { Content = IconLabel("\uE76B", Tr("Предыдущий")), Height = 34, IsEnabled = playlist.Count > 1 };
            prevBtn.Click += (_, _) => StepViewer(-1);
            var nextBtn = new Button { Content = IconLabel("\uE76C", Tr("Следующий")), Height = 34, IsEnabled = playlist.Count > 1 };
            nextBtn.Click += (_, _) => StepViewer(1);
            navBtns.Children.Add(prevBtn);
            navBtns.Children.Add(nextBtn);
            footer.Children.Add(navBtns);

            var actionBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var saveBtn = new Button { Content = IconLabel("\uE74E", Tr("Сохранить как…")), Height = 34 };
            saveBtn.Click += (_, _) => _ = SaveFileAsAsync(item, quickStatus);
            var openBtn = new Button
            {
                Content = IconLabel("\uE8E5", Tr("Открыть в Windows")),
                Height = 34,
                Style = AccentButtonStyle
            };
            if (_adInViewer is { } ad && ad.Media?.Key == item.Key)
            {
                openBtn.Content = ad.Ad.ButtonText.Length > 0 ? ad.Ad.ButtonText : Tr("Открыть");
                openBtn.Click += (_, _) => _ = OpenAdAsync(ad, isMedia: true, isFullscreen: true);
            }
            else
                openBtn.Click += (_, _) => _ = DownloadAndOpenAsync(item, quickStatus);
            actionBtns.Children.Add(quickStatus);
            actionBtns.Children.Add(saveBtn);
            actionBtns.Children.Add(openBtn);
            Grid.SetColumn(actionBtns, 1);
            footer.Children.Add(actionBtns);

            Grid.SetRow(footer, 2);
            Grid.SetColumnSpan(footer, 2);
            grid.Children.Add(footer);
        }

        modal.Child = grid;
        overlay.Children.Add(modal);
        Grid.SetRowSpan(overlay, 2);
        _quickLookOverlay = overlay;
        if (!_isSteppingViewer)
        {
            Motion.FadeIn(overlay);
            Motion.Enter(modal, fromY: 18);
        }
        if (!isVideo)
            Motion.FadeOut(overlay);
        Root.Children.Add(overlay);
        (isAudio && _bar is not null ? _bar.Play : closeBtn).Focus(FocusState.Programmatic); // The space bar pauses the music.
        await Task.CompletedTask;
    }

    private UIElement BuildAudioCover(TelegramMediaItem item, CancellationToken ct)
    {
        var img = new Image { Stretch = Stretch.UniformToFill };
        _ = LoadThumbnailIntoImageAsync(item, img, ct);
        return img;
    }

    /// <summary>Shows the small picture at once and then every sharper one. A smaller picture never replaces a larger one.</summary>
    /// <param name="onFile">Gets the complete file of the track, now or when it has been downloaded.</param>
    private async Task ShowCoverAsync(TelegramMediaItem item, Grid frame, Action<string> onFile, CancellationToken ct)
    {
        var shown = 0u;
        var wanted = (uint)Math.Ceiling(Covers.Largest * (Root.XamlRoot?.RasterizationScale ?? 1));

        async Task<bool> TryAsync(Func<Task<IRandomAccessStream?>> open)
        {
            try
            {
                using var stream = ct.IsCancellationRequested ? null : await open();
                if (stream is null)
                    return false;
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var (width, height) = (decoder.PixelWidth, decoder.PixelHeight);
                var size = Math.Min(width, height);
                var image = new BitmapImage();
                if (size > wanted && width > height)
                    image.DecodePixelHeight = (int)wanted;
                else if (size > wanted)
                    image.DecodePixelWidth = (int)wanted;
                stream.Seek(0);
                await image.SetSourceAsync(stream);
                if (ct.IsCancellationRequested || size <= shown)
                    return false;
                var picture = new Image { Stretch = Stretch.UniformToFill, Source = image, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(picture, Tr("Обложка альбома"));
                if (shown > 0)
                    Motion.FadeIn(picture);
                shown = size;
                frame.Children.Add(picture);
                return true;
            }
            catch
            {
                return false; // The picture before it stays.
            }
        }

        Task<bool> TryTelegramAsync(int fileId) => TryAsync(async () =>
        {
            if (fileId <= 0 || _telegramService is null)
                return null;
            if (!_thumbFilePathCache.TryGetValue(fileId, out var path) || !File.Exists(path))
                _thumbFilePathCache[fileId] = path = await _telegramService.DownloadFileAsync(fileId, null, ct, priority: 8);
            return await FileRandomAccessStream.OpenAsync(path, FileAccessMode.Read);
        });

        Task<bool> TryTrackAsync(string path) => TryAsync(async () => await Covers.InFileAsync(path, wanted));

        _onTrackFile = path =>
        {
            onFile(path);
            _ = TryTrackAsync(path);
        };
        await TryAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(item.MiniThumbnailBase64))
                return null;
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(Convert.FromBase64String(item.MiniThumbnailBase64).AsBuffer());
            stream.Seek(0);
            return stream;
        });
        var file = _trackFile.Key == item.Key ? _trackFile.Path : item.IsDownloaded ? item.LocalPath : null;
        if (!string.IsNullOrEmpty(file))
            onFile(file);
        var isInFile = !string.IsNullOrEmpty(file) && await TryTrackAsync(file);
        await TryTelegramAsync(item.ThumbnailFileId);
        if (!isInFile && shown < wanted)
            await TryTelegramAsync(item.LargeCoverFileId);
        if (shown < OnlineCovers.TooSmall)
            await TryAsync(async () => await FindOnlineCoverAsync(item, ct) is { } path ? await FileRandomAccessStream.OpenAsync(path, FileAccessMode.Read) : null);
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

        var startAt = _resumeKey == item.Key ? _resumeAt : null;
        _resumeAt = null;
        StopMedia();
        _activeMediaItem = item;
        _mediaErrorHint = errorHint;
        var isAudio = IsAudioItem(item);

        try
        {
            var player = new MediaPlayer { AutoPlay = true };
            if (isAudio)
            {
                StartTrackVolume(item);
                player.Volume = PlayerVolume;
                player.MediaOpened += (sender, _) =>
                {
                    sender.PlaybackSession.PlaybackRate = _playbackRate;
                    if (startAt is { } at)
                        sender.PlaybackSession.Position = at;
                };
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
                    bufferText.Text = Tr($"Скачан · {FormatSize(item.Size)}");
                if (bufferBar is not null)
                    bufferBar.Value = 100;
                if (isAudio)
                    _ = OnTrackLoadedAsync(item, item.LocalPath);
                return;
            }

            if (bufferText is not null)
                bufferText.Text = Tr("Загружаем…");

            var isLoaded = false;
            var stream = new TdlibStreamingRandomAccessStream(
                _telegramService,
                item.FileId,
                item.Size,
                state => DispatcherQueue.TryEnqueue(() =>
                {
                    if (isAudio && state.IsDownloadingCompleted && _activeMediaItem?.Key == item.Key && !isLoaded && !string.IsNullOrEmpty(state.LocalPath))
                    {
                        isLoaded = true;
                        _ = OnTrackLoadedAsync(item, state.LocalPath);
                    }
                    if (_activeMediaItem?.FileId != state.FileId || bufferText is null)
                        return;

                    if (state.IsDownloadingCompleted)
                    {
                        bufferText.Text = Tr($"Скачан · {FormatSize(state.TotalSize)}");
                        if (bufferBar is not null) bufferBar.Value = 100;
                    }
                    else if (state.TotalSize > 0)
                    {
                        var pct = Math.Clamp((double)state.DownloadedSize * 100.0 / state.TotalSize, 0, 100);
                        bufferText.Text = Tr($"Загружено {FormatSize(state.DownloadedSize)} из {FormatSize(state.TotalSize)} ({pct:0}%)");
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
                errorHint.Text = Tr("Не удалось запустить потоковое воспроизведение. Нажмите «Открыть в Windows».");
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
        var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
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
        (_videoAds, _videoAd) = (null, null);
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
            _photo = null;
            _quickLookItems = null;
            _quickLookIndex = -1;
            _fileList?.Focus(FocusState.Programmatic);
        }
    }
}
