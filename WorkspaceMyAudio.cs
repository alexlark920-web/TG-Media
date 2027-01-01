using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace TExplorer;

// "Мои аудиозаписи": the music that is shown in the user's Telegram profile, and the "+" that adds a track to it.
public sealed partial class MainWindow
{
    private const string MyAudioSource = "my-audio";

    private readonly MyAudio _myAudio = new();
    private List<TelegramMediaItem>? _myTracks; // Null until they are loaded.
    private Task? _myAudioLoading;
    private readonly List<WeakReference<ButtonBase>> _myAudioButtons = []; // The rows of a list come and go while it scrolls.
    private readonly HashSet<int> _myAudioBusy = [];

    private static string SongOf(TelegramMediaItem item)
    {
        var (title, performer) = ChatModes.TrackText(item.Name, item.PerformerOrTitle);
        return MyAudio.SongOf(performer, title, item.DurationSeconds);
    }

    private void ForgetMyAudio()
    {
        _myAudio.Clear();
        _myTracks = null;
        _myAudioLoading = null;
    }

    /// <summary>Loads the list once; a failed attempt is repeated the next time it is needed.</summary>
    private Task LoadMyAudioAsync(bool again = false)
    {
        if (_myAudioLoading is { IsCompleted: false } || _myTracks is not null && !again)
            return _myAudioLoading ?? Task.CompletedTask;
        return _myAudioLoading = LoadAsync();

        async Task LoadAsync()
        {
            if (_telegramService is not { IsReady: true, IsOffline: false, SavedMessagesChatId: not null } service)
                return;
            try
            {
                var tracks = await service.GetMyAudioAsync(_workspaceLifetime.Token);
                if (service != _telegramService)
                    return;
                _myTracks = tracks.Select(WithLocalCopy).ToList();
                _myAudio.Clear();
                foreach (var track in tracks)
                    _myAudio.Add(track.FileId, SongOf(track));
                UpdateMyAudioButtons();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
            {
                // The buttons stay as they are; the page says it itself.
            }
        }
    }

    // ---- The "+"

    /// <param name="isPlain">Among other buttons without a background. Elsewhere it would look like a mark, not a button.</param>
    private Button BuildMyAudioButton(TelegramMediaItem? item, double size = 32, bool isPlain = false)
    {
        var button = new Button
        {
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2),
            Content = Icon("\uE710", 13),
            OpacityTransition = Motion.HoverOpacity(),
            AllowFocusOnInteraction = false
        };
        if (isPlain)
        {
            Quiet(button);
            button.BorderThickness = new Thickness(0);
        }
        FollowMyAudio(button, item);
        return button;
    }

    /// <summary>The same with words, for a row of chips.</summary>
    private ToggleButton BuildMyAudioChip(TelegramMediaItem item)
    {
        var chip = BuildToggleChip("\uE710", Tr("В профиль"));
        chip.OpacityTransition = Motion.HoverOpacity();
        FollowMyAudio(chip, item);
        return chip;
    }

    private ToggleButton BuildToggleChip(string glyph, string label)
    {
        var chip = new ToggleButton { Content = IconLabel(glyph, label), Height = 36, Padding = new Thickness(16, 0, 18, 0), CornerRadius = new CornerRadius(18) };
        AutomationProperties.SetName(chip, label);
        foreach (var suffix in new[] { "", "PointerOver", "Pressed" })
        {
            chip.Resources[$"ToggleButtonBackgroundChecked{suffix}"] = ThemeBrush(suffix == "" ? "AccentSubtleBrush" : "AccentStrongBgBrush");
            chip.Resources[$"ToggleButtonForegroundChecked{suffix}"] = ThemeBrush("AccentBrush");
            chip.Resources[$"ToggleButtonBorderBrushChecked{suffix}"] = ThemeBrush("AccentBrush");
        }
        return chip;
    }

    private void FollowMyAudio(ButtonBase button, TelegramMediaItem? item)
    {
        button.Click += (_, _) =>
        {
            if (button.Tag is not TelegramMediaItem track)
                return;
            ShowMyAudioState(button, track); // A chip has switched itself already; only the answer of Telegram may do it.
            _ = ToggleMyAudioAsync(track);
        };
        _myAudioButtons.RemoveAll(b => !b.TryGetTarget(out _));
        _myAudioButtons.Add(new(button));
        ShowMyAudioState(button, item);
        _ = LoadMyAudioAsync();
    }

    private void ShowMyAudioState(ButtonBase button, TelegramMediaItem? item)
    {
        var shownBefore = button.Tag;
        button.Tag = item;
        button.Visibility = item is { Kind: "Аудио", IsPlayable: true } ? Visibility.Visible : Visibility.Collapsed;
        if (item is null)
            return;
        var isMine = _myAudio.Find(item.FileId, SongOf(item)) != 0;
        var words = button.Content as StackPanel;
        var icon = (FontIcon)(words?.Children[0] ?? button.Content);
        if (ReferenceEquals(button.Tag, shownBefore))
            Motion.Swap(icon, isMine ? "\uE73E" : "\uE710");
        else
            icon.Glyph = isMine ? "\uE73E" : "\uE710"; // Another track, not an answer to a click.
        if (words is null)
            icon.Foreground = ThemeBrush(isMine ? "AccentBrush" : "MutedBrush");
        else
            ((TextBlock)words.Children[1]).Text = isMine ? Tr("В профиле") : Tr("В профиль");
        if (button is ToggleButton chip)
            chip.IsChecked = isMine;
        button.Opacity = _myAudioBusy.Contains(item.FileId) ? 0.4 : 1; // Not disabled: the keyboard focus would run away.
        var name = isMine ? Tr("Убрать из моих аудиозаписей") : Tr("Добавить в мои аудиозаписи");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, isMine ? Tr("В вашем профиле Telegram. Нажмите, чтобы убрать") : Tr($"{name}: трек появится в вашем профиле Telegram"));
    }

    private void UpdateMyAudioButtons()
    {
        foreach (var reference in _myAudioButtons)
        {
            if (reference.TryGetTarget(out var button))
                ShowMyAudioState(button, button.Tag as TelegramMediaItem);
        }
    }

    private async Task ToggleMyAudioAsync(TelegramMediaItem item)
    {
        if (_telegramService is not { IsReady: true } service || !_myAudioBusy.Add(item.FileId))
            return;
        UpdateMyAudioButtons();
        try
        {
            await LoadMyAudioAsync(); // Without the list a track that is already there would be added again.
            if (_myTracks is null)
            {
                _status.Text = Tr("Не удалось загрузить мои аудиозаписи.");
                return;
            }
            var mine = _myAudio.Find(item.FileId, SongOf(item));
            var problem = mine != 0 ? await service.RemoveMyAudioAsync(mine) : await service.AddMyAudioAsync(item);
            if (problem.Length > 0)
            {
                _status.Text = problem;
                return;
            }
            if (mine != 0)
            {
                _myAudio.Remove(mine);
                _myTracks.RemoveAll(t => t.FileId == mine);
            }
            else
            {
                _myAudio.Add(item.FileId, SongOf(item));
                _myTracks.Insert(0, item with { ChatId = 0, ChatTitle = TelegramService.MyAudioTitle, MessageId = item.FileId });
            }
            _status.Text = mine != 0 ? Tr("Убрано из моих аудиозаписей") : Tr("Добавлено в мои аудиозаписи");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            _status.Text = Tr("Telegram не ответил. Попробуйте ещё раз.");
        }
        finally
        {
            _myAudioBusy.Remove(item.FileId);
            UpdateMyAudioButtons();
        }
    }

    // ---- The page

    private async Task ShowMyAudioAsync(CancellationToken ct)
    {
        ShowWorkspaceHost(false);
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = TelegramService.MyAudioTitle, FontSize = 20, FontWeight = FontWeights.SemiBold });
        var note = new TextBlock
        {
            Text = Tr("Музыка из вашего профиля Telegram. Кто её видит, решают настройки приватности в самом Telegram. Чтобы добавить трек, нажмите «+» рядом с ним в плейлисте или в плеере."),
            FontSize = 13,
            Foreground = ThemeBrush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(note);
        var state = new TextBlock { Text = Tr("Загружаем…"), FontSize = 13, Foreground = ThemeBrush("MutedBrush") };
        panel.Children.Add(state);
        var card = Card();
        card.Child = panel;
        _content.Children.Add(card);

        await LoadMyAudioAsync(again: true);
        if (ct.IsCancellationRequested)
            return;
        if (_myTracks is null)
        {
            state.Text = Tr("Не удалось загрузить аудиозаписи. Проверьте связь и откройте раздел ещё раз.");
            return;
        }
        if (_myTracks.Count == 0)
        {
            state.Text = Tr("Здесь пока пусто.");
            return;
        }

        var tracks = _myTracks.ToList(); // A track taken away stays in sight, so that it can be put back.
        state.Text = Tr($"Треков: {tracks.Count} · {ChatModes.TotalTime(tracks.Sum(t => (long)t.DurationSeconds))}");
        var titles = new List<(TelegramMediaItem Item, TextBlock Title)>();

        Button Pill(string glyph, string label, Action action)
        {
            var button = new Button { Content = IconLabel(glyph, label), Height = 36, Padding = new Thickness(16, 0, 18, 0), CornerRadius = new CornerRadius(18) };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => action();
            return button;
        }

        void Play(int index)
        {
            if (_queue.Current?.Key == tracks[index].Key && _isBarActive)
                TogglePlay();
            else
                PlayFrom(tracks, index, MyAudioSource, null);
        }

        var listen = Pill("\uE768", Tr("Слушать"), () =>
        {
            _queue.SetShuffle(false);
            PlayFrom(tracks, 0, MyAudioSource, null);
        });
        listen.Style = AccentButtonStyle;
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                listen,
                Pill("\uE8B1", Tr("Перемешать"), () =>
                {
                    _queue.SetShuffle(true);
                    PlayFrom(tracks, Random.Shared.Next(tracks.Count), MyAudioSource, null);
                })
            }
        });

        var rows = new StackPanel { Spacing = 2 };
        panel.Children.Add(rows);
        var more = Pill("\uE70D", Tr("Показать ещё"), () => { });
        more.Click += (_, _) => ShowNext();
        panel.Children.Add(more);

        UIElement Row(int index)
        {
            var item = tracks[index];
            var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
            var content = new Grid { ColumnSpacing = 12 };
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            content.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Background = ThemeBrush("AccentSubtleBrush"), Child = BuildTrackCover(item, 18) });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            titles.Add((item, name));
            text.Children.Add(name);
            if (performer.Length > 0)
                text.Children.Add(new TextBlock { Text = performer, FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            content.Children.Add(text);
            var length = new TextBlock { Text = ChatModes.Clock(TimeSpan.FromSeconds(item.DurationSeconds)), FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(length, 2);
            content.Children.Add(length);
            var play = Quiet(new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 12, 6),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0)
            });
            AutomationProperties.SetName(play, performer.Length > 0 ? $"{performer} — {title}" : title);
            play.Click += (_, _) => Play(index);
            var menu = new MenuFlyout();
            AddQueueItems(menu.Items, [item]);
            play.ContextFlyout = menu;

            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(play);
            var mine = BuildMyAudioButton(item);
            Grid.SetColumn(mine, 1);
            row.Children.Add(mine);
            return row;
        }

        void Mark()
        {
            foreach (var (item, title) in titles)
            {
                var isCurrent = IsCurrentTrack(item);
                if (isCurrent)
                    title.Foreground = ThemeBrush("AccentBrush");
                else
                    title.ClearValue(TextBlock.ForegroundProperty);
                title.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        void ShowNext()
        {
            foreach (var index in Enumerable.Range(rows.Children.Count, Math.Min(100, tracks.Count - rows.Children.Count)))
                rows.Children.Add(Row(index));
            more.Visibility = rows.Children.Count < tracks.Count ? Visibility.Visible : Visibility.Collapsed;
            Mark();
        }

        ShowNext();
        _onTrackChanged = Mark;
    }
}
