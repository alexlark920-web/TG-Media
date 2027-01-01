using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace TExplorer;

// The radio: endless music from the user's channels and from similar public ones.
public sealed partial class MainWindow
{
    private const string RadioSource = "radio"; // Chats have "id:topic" here, so it cannot be mistaken for one.
    private static readonly TimeSpan RadioSearchEvery = TimeSpan.FromDays(1);

    private RadioMemory _radio = new();
    private readonly List<RadioTrack<TelegramMediaItem>> _radioPool = [];
    private readonly SemaphoreSlim _radioWork = new(1, 1); // The search, the start and the next tracks change the same lists.
    private readonly HashSet<(long, long, int)> _radioLikes = []; // Tracks liked with the button since the start.
    private string _radioStatus = string.Empty;
    private int _radioRequest;
    private Action? _onRadioChanged;

    private string RadioPath => Path.Combine(_vm.DataDirectory, "radio.json");

    private bool IsRadioOn => _queueSource == RadioSource && HasTrack;

    private void SaveRadio() => _radio.Save(RadioPath);

    private void ForgetRadio()
    {
        _radio = new();
        _radioPool.Clear();
        _performers = null;
        try { File.Delete(RadioPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SaveRadio(); }
    }

    private void TellRadio(string status)
    {
        _radioStatus = status;
        _onRadioChanged?.Invoke();
    }

    private async Task FindRadioChannelsAsync(TelegramService service, bool again)
    {
        if (!again && _radio.Known.Count > 0 && DateTimeOffset.Now - _radio.FoundAt < RadioSearchEvery)
            return;
        TellRadio(Tr("Ищем каналы с музыкой…"));
        _radio.Failed.Clear();
        var found = await service.FindMusicChannelsAsync(_radio.Muted, _workspaceLifetime.Token);
        // A new channel that turned out to have no music is not tried again.
        var empty = _radio.Known.Where(c => c.HasNoMusic).Select(c => c.Id).ToHashSet();
        _radio.Known = Radio.WithPerformers(_radio, found.Select(c => c with { HasNoMusic = !c.IsOwn && empty.Contains(c.Id) }).ToList());
        _radio.FoundAt = DateTimeOffset.Now;
        SaveRadio();
    }

    /// <summary>Takes music from a few channels until there is enough to choose from.</summary>
    /// <param name="isStart">The first track is by a chosen performer, if one is found.</param>
    private async Task<List<TelegramMediaItem>> NextRadioTracksAsync(TelegramService service, int count, bool isStart = false)
    {
        var picked = new List<TelegramMediaItem>();
        void Take(int rest, bool strict = false, bool fitting = false)
        {
            if (isStart && picked.Count == 0)
                Add(Radio.PickTracks(_radioPool.Where(t => Radio.IsByFavorite(_radio, t.Performer)).ToList(), _radio, 1, DateTimeOffset.Now, Random.Shared, rest, strict, fitting));
            Add(Radio.PickTracks(_radioPool, _radio, count - picked.Count, DateTimeOffset.Now, Random.Shared, rest, strict, fitting));
        }
        void Add(List<RadioTrack<TelegramMediaItem>> tracks)
        {
            foreach (var track in tracks)
            {
                Radio.Remember(_radio, track.Song);
                _radio.Last = (track.Performer, track.ChannelId);
                _radioPool.Remove(track);
                picked.Add(track.File);
            }
        }
        for (var round = 0; round < 4 && picked.Count < count; round++)
        {
            foreach (var next in Radio.PickChannels(_radio, 3, DateTimeOffset.Now, Random.Shared))
            {
                var performer = Radio.PickFavorite(_radio, DateTimeOffset.Now, Random.Shared, always: isStart, chance: ChanceOf);
                var channel = performer is null ? next : Radio.ChannelFor(_radio, performer, HomesOf(performer), next, Random.Shared);
                RadioChannel learned;
                try
                {
                    (learned, var songs) = await service.TakeMusicAsync(channel, performer, Random.Shared, _workspaceLifetime.Token);
                    if (performer is null || songs.Any(s => !Radio.IsByFavorite(_radio, ChatModes.TrackText(s.Name, s.PerformerOrTitle).Performer)))
                        Radio.Meet(_radio, channel.Id, songs.Select(s => ChatModes.TrackText(s.Name, s.PerformerOrTitle).Performer));
                    var known = _radioPool.Select(t => t.File.Key).ToHashSet();
                    _radioPool.AddRange(songs.Where(s => !known.Contains(s.Key)).Select(WithLocalCopy).Select(s =>
                    {
                        var (title, performer) = ChatModes.TrackText(s.Name, s.PerformerOrTitle);
                        return new RadioTrack<TelegramMediaItem>(s, s.ChatId, performer, title, s.DurationSeconds);
                    }));
                }
                catch (InvalidOperationException) when (!service.IsOffline)
                {
                    _radio.Failed.Add(channel.Id); // Closed, deleted, or a passing error.
                    continue;
                }
                var at = _radio.Known.FindIndex(c => c.Id == channel.Id);
                if (at >= 0)
                    _radio.Known[at] = learned;
            }
            Take(Radio.RecentLimit, strict: true, fitting: round < 2); // First more channels, only then other music.
        }
        // Little music: see the order there.
        foreach (var (rest, strict) in Radio.WhenLittle.TakeWhile(_ => picked.Count == 0))
        {
            if (!strict)
                count = Math.Min(count, 2); // Only what is needed to go on: the next channels may have more.
            Take(rest, strict);
        }
        if (_radioPool.Count > 400)
            _radioPool.RemoveRange(0, _radioPool.Count - 400);
        SaveRadio();
        return picked;
    }

    private async Task StartRadioAsync()
    {
        if (_telegramService is not { IsReady: true } service)
            return;
        var request = ++_radioRequest;
        TellRadio(Tr("Подбираем треки…"));
        await _radioWork.WaitAsync(); // The next tracks may be on their way.
        try
        {
            if (request != _radioRequest)
                return; // Asked again since then, with another mode.
            if (_radio.Favorites.Count > 0)
                _ = FindPerformersAsync(); // Tells in which channels the chosen ones are; the start does not wait for it.
            await FindRadioChannelsAsync(service, again: false);
            // Right after the choice the first channels of the chosen performers are worth a short wait; without any others, a longer one.
            if (FindFavoriteChannelsAsync() is { IsCompleted: false } search && _radio.Mode != RadioMode.Own && _radio.Known.All(c => c.Performer.Length == 0))
            {
                TellRadio(Tr("Ищем каналы с музыкой…"));
                await Task.WhenAny(search, WaitForPerformerAsync(TimeSpan.FromSeconds(_radio.Known.Count == 0 ? 40 : 6)));
            }
            TellRadio(Tr("Подбираем треки…"));
            var tracks = await NextRadioTracksAsync(service, 5, isStart: true);
            if (tracks.Count == 0)
            {
                TellRadio(_radio.Known.Count == 0 ? Tr("Каналов с музыкой не нашлось. Отметьте любимых исполнителей, и радио поищет их в Telegram.") : Tr("Подходящих треков не нашлось. Попробуйте другой режим или включите больше каналов."));
                return;
            }
            if (request != _radioRequest)
                return;
            _queue.SetShuffle(false); // The order is chosen already.
            PlayFrom(tracks, 0, RadioSource, null);
            TellRadio(string.Empty);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            TellRadio(service.IsOffline ? Tr("Нет связи с Telegram.") : ex is InvalidOperationException ? ex.Message : Tr("Не удалось подобрать музыку. Попробуйте ещё раз."));
        }
        finally
        {
            _radioWork.Release();
        }
    }

    private async Task GrowRadioAsync()
    {
        if (_queue.Remaining >= 4 || _telegramService is not { IsReady: true, IsOffline: false } service || !await _radioWork.WaitAsync(0))
            return;
        try
        {
            var request = _radioRequest;
            var tracks = await NextRadioTracksAsync(service, 6);
            if (_queueSource != RadioSource || request != _radioRequest)
                return; // The user plays something else by now.
            // A song that comes round again leaves its old place in the queue.
            tracks.RemoveAll(t => t.Key == _queue.Current?.Key);
            var added = tracks.Select(t => t.Key).ToHashSet();
            _queue.Update([.. _queue.Items.Where(i => !added.Contains(i.Key)), .. tracks]);
            UpdatePlayerButtons();
            _onRadioChanged?.Invoke();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            // The next track tries again.
        }
        finally
        {
            _radioWork.Release();
        }
    }

    private void DropFromRadioQueue(long channelId)
    {
        if (!IsRadioOn)
            return;
        var current = _queue.CurrentIndex;
        _queue.Update(_queue.Items.Where((t, i) => i <= current || t.ChatId != channelId).ToList());
        UpdatePlayerButtons();
        _onRadioChanged?.Invoke();
        _ = GrowRadioAsync();
    }

    /// <summary>Called when a track gives way to the next one.</summary>
    private void LearnFromListening(bool ended)
    {
        if (_queue.Current is not { Kind: "Аудио" } item || _mediaPlayer?.PlaybackSession is not { } session)
            return;
        var isRadio = _queueSource == RadioSource && !_queue.IsGuest;
        var reaction = Radio.React(session.Position, session.NaturalDuration, ended);
        if (!isRadio && reaction == RadioReaction.Skipped)
            return; // In a playlist one looks for a track, that is not a dislike.
        LearnAbout(item, reaction, isRadio, 1);
    }

    private void LearnAbout(TelegramMediaItem item, RadioReaction reaction, bool isRadio, double weight)
    {
        if (reaction == RadioReaction.None)
            return;
        Radio.Learn(_radio, isRadio ? item.ChatId : 0, ChatModes.TrackText(item.Name, item.PerformerOrTitle).Performer, reaction, DateTimeOffset.Now, weight);
        SaveRadio();
    }

    // ---- The page

    private void ShowRadio()
    {
        ShowWorkspaceHost(false);

        StackPanel AddCard(UIElement? first = null)
        {
            var section = new StackPanel { Spacing = 14 };
            if (first is not null)
                section.Children.Add(first);
            var card = Card();
            card.Child = section;
            _content.Children.Add(card);
            return section;
        }
        TextBlock Title(string text) => new() { Text = text, FontSize = 20, FontWeight = FontWeights.SemiBold };
        TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };
        Button Pill(string glyph, string label, Action action, bool isMain = false)
        {
            var button = new Button { Content = IconLabel(glyph, label), Height = 36, Padding = new Thickness(16, 0, 18, 0), CornerRadius = new CornerRadius(18) };
            if (isMain)
                button.Style = AccentButtonStyle;
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => action();
            return button;
        }

        // 1. What to play
        var top = AddCard(Title(Tr("Радио")));
        top.Children.Add(Note(Tr("Музыка без конца из ваших каналов и из похожих на них публичных. Что вы дослушиваете, звучит чаще, что пропускаете, реже. Подписываться на новые каналы не нужно.")));
        var modes = new PillTabs([(Tr("Вперемешку"), Tr("Радио: вперемешку")), (Tr("Мои каналы"), Tr("Радио: мои каналы")), (Tr("Новые каналы"), Tr("Радио: новые каналы"))], (int)_radio.Mode, ThemeBrush);
        modes.SelectionChanged += index =>
        {
            _radio.Mode = (RadioMode)index;
            _radioPool.Clear();
            SaveRadio();
            if (IsRadioOn)
                _ = StartRadioAsync();
        };
        top.Children.Add(modes);
        var startHost = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var status = Note(string.Empty);
        status.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(status, "RadioStatus");
        top.Children.Add(startHost);

        // 2. What plays
        var now = AddCard();
        var nowCard = (Border)_content.Children[^1];

        // 3. Whom the user likes
        var taste = AddCard(Title(Tr("Любимые исполнители")));
        var chosen = new StackPanel { Spacing = 14 };
        taste.Children.Add(chosen);

        // 4. Where it comes from
        var sources = AddCard(Title(Tr("Откуда музыка")));
        var list = new StackPanel { Spacing = 12 };
        sources.Children.Add(list);
        var isSearching = false;
        sources.Children.Add(Pill("\uE72C", Tr("Найти каналы заново"), async () =>
        {
            if (isSearching || _telegramService is not { IsReady: true } service || !await _radioWork.WaitAsync(0))
                return;
            isSearching = true;
            try
            {
                await FindRadioChannelsAsync(service, again: true);
                TellRadio(string.Empty);
                _radio.Searched.Clear();
                _ = FindFavoriteChannelsAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
            {
                TellRadio(Tr("Не удалось найти каналы. Проверьте связь и попробуйте ещё раз."));
            }
            finally
            {
                isSearching = false;
                _radioWork.Release();
            }
        }));

        Grid ChannelRow(RadioChannel channel)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = channel.Title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = channel.HasNoMusic ? Tr("Музыки нет или очень мало") : channel.IsOwn ? Tr("Ваш канал") : channel.Performer.Length > 0 ? Tr($"Здесь есть {channel.Performer}") : Tr($"Похож на «{channel.LikeTitle}»"),
                FontSize = 12,
                Foreground = ThemeBrush("MutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            row.Children.Add(text);
            var isOn = new ToggleSwitch { IsOn = !_radio.Muted.Contains(channel.Id), IsEnabled = !channel.HasNoMusic, OnContent = "", OffContent = "", MinWidth = 0 };
            AutomationProperties.SetName(isOn, Tr($"Включать в радио: {channel.Title}"));
            isOn.Toggled += (_, _) =>
            {
                if (isOn.IsOn)
                    _radio.Muted.Remove(channel.Id);
                else
                {
                    _radio.Muted.Add(channel.Id);
                    DropFromRadioQueue(channel.Id);
                }
                SaveRadio();
            };
            Grid.SetColumn(isOn, 1);
            row.Children.Add(isOn);
            return row;
        }

        List<RadioChannel>? listed = null;
        void RenderSources()
        {
            if (listed is not null && listed.SequenceEqual(_radio.Known))
                return;
            var wasOpen = list.Children.OfType<Expander>().FirstOrDefault()?.IsExpanded ?? false;
            listed = [.. _radio.Known];
            list.Children.Clear();
            if (listed.Count == 0)
            {
                list.Children.Add(Note(Tr("Каналы появятся после первого запуска радио.")));
                return;
            }
            foreach (var channel in listed.Where(c => c.IsOwn))
                list.Children.Add(ChannelRow(channel));
            var others = new StackPanel { Spacing = 12 };
            foreach (var channel in listed.Where(c => !c.IsOwn))
                others.Children.Add(ChannelRow(channel));
            if (others.Children.Count > 0)
                list.Children.Add(new Expander { Header = Tr($"Новые каналы: {others.Children.Count}"), Content = others, IsExpanded = wasOpen, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }

        (object? Track, int Count, bool IsOn) drawn = (new object(), -1, false);
        void RenderNow()
        {
            status.Text = _radioStatus;
            var state = ((object?)(IsRadioOn ? _queue.Current?.Key : null), HashCode.Combine(_queue.Items.Count, _queue.Wanted.Count, _queue.Wanted.FirstOrDefault()?.Key), IsRadioOn);
            if (state.Equals(drawn))
                return;
            drawn = state;
            startHost.Children.Clear();
            startHost.Children.Add(Pill(IsRadioOn ? "\uE72C" : "\uE768", IsRadioOn ? Tr("Подобрать заново") : Tr("Включить радио"), () => _ = StartRadioAsync(), isMain: !IsRadioOn));
            startHost.Children.Add(status);
            nowCard.Visibility = IsRadioOn ? Visibility.Visible : Visibility.Collapsed;
            now.Children.Clear();
            if (!IsRadioOn || _queue.Current is not { } item)
                return;

            var (title, performer) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
            var head = new Grid { ColumnSpacing = 16 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(12), Background = ThemeBrush("AccentStrongBgBrush"), Child = BuildTrackCover(item, 30) });
            var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (performer.Length > 0)
                text.Children.Add(new TextBlock { Text = performer, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(Note(Tr($"Из канала «{item.ChatTitle}»")));
            Grid.SetColumn(text, 1);
            head.Children.Add(text);
            var mine = BuildMyAudioButton(item, 36);
            Grid.SetColumn(mine, 2);
            head.Children.Add(mine);
            now.Children.Add(head);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            void SetLiked(bool isLiked)
            {
                if (isLiked ? _radioLikes.Add(item.Key) : _radioLikes.Remove(item.Key))
                    LearnAbout(item, RadioReaction.Liked, true, isLiked ? 3 : -3);
            }
            var like = new ToggleButton { Content = IconLabel("\uE8E1", Tr("Нравится")), IsChecked = _radioLikes.Contains(item.Key), Height = 36, Padding = new Thickness(16, 0, 18, 0), CornerRadius = new CornerRadius(18) };
            AutomationProperties.SetName(like, Tr("Нравится"));
            foreach (var suffix in new[] { "", "PointerOver", "Pressed" })
            {
                like.Resources[$"ToggleButtonBackgroundChecked{suffix}"] = ThemeBrush(suffix == "" ? "AccentSubtleBrush" : "AccentStrongBgBrush");
                like.Resources[$"ToggleButtonForegroundChecked{suffix}"] = ThemeBrush("AccentBrush");
                like.Resources[$"ToggleButtonBorderBrushChecked{suffix}"] = ThemeBrush("AccentBrush");
            }
            void ExplainLike() => ToolTipService.SetToolTip(like, like.IsChecked == true ? Tr("Нажмите ещё раз, чтобы снять отметку") : null);
            ExplainLike();
            like.Click += (_, _) =>
            {
                var isLiked = like.IsChecked == true;
                SetLiked(isLiked);
                _status.Text = isLiked ? Tr("Такая музыка будет звучать чаще.") : string.Empty; // Not here: the list below would jump.
                if (isLiked)
                    Motion.Pop((FrameworkElement)((StackPanel)like.Content).Children[0]);
                ExplainLike();
            };
            actions.Children.Add(like);
            actions.Children.Add(Pill("\uE8E0", Tr("Не нравится"), () =>
            {
                SetLiked(false);
                LearnAbout(item, RadioReaction.Skipped, true, 3);
                SkipTrack(1);
            }));
            actions.Children.Add(Pill("\uE8DE", Tr("Отправить в чат…"), () => ForwardPlaying(item)));
            if (FindChat(item.ChatId) is { } chat)
                actions.Children.Add(Pill("\uE8A7", Tr("Открыть канал"), () => Navigate(new NavLocation(NavKind.Chat, ChatId: chat.Id))));
            now.Children.Add(actions);

            var next = _queue.Wanted.Concat(_queue.Upcoming(4).Select(u => u.Track)).Take(4).ToList();
            if (next.Count == 0)
                return;
            now.Children.Add(new TextBlock { Text = Tr("Дальше"), FontSize = 13, FontWeight = FontWeights.SemiBold });
            foreach (var coming in next)
            {
                var (name, who) = ChatModes.ShownTrack(coming.Name, coming.PerformerOrTitle);
                now.Children.Add(new TextBlock { Text = who.Length > 0 ? $"{who} — {name}" : name, FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            }
        }

        string? drawnTaste = null;
        void RenderTaste()
        {
            var names = string.Join(", ", _radio.Favorites.Take(6));
            var missing = string.Join(", ", _radio.Favorites.Where(f => PlaceOf(f) == PerformerPlace.Nowhere));
            var state = $"{_performers?.Count} {_radio.Favorites.Count} {names} {missing} {_searchedPerformer}";
            if (state == drawnTaste)
                return;
            drawnTaste = state;
            chosen.Children.Clear();
            if (_radio.Favorites.Count > 0)
                chosen.Children.Add(BuildFaces(_radio.Favorites, 44, _workspaceLifetime.Token));
            chosen.Children.Add(Note(_radio.Favorites.Count == 0 ? Tr("Отметьте несколько исполнителей, и радио сразу начнёт с того, что вам близко.")
                : _radio.Favorites.Count > 6 ? Tr($"{names} и ещё {_radio.Favorites.Count - 6}") : names));
            if (_searchedPerformer is { } looked)
                chosen.Children.Add(Note(Tr($"Ищем в Telegram каналы, где есть {looked}…")));
            else if (missing.Length > 0)
                chosen.Children.Add(Note(Tr($"Пока не нашлись: {missing}. Радио поищет их снова позже.")));
            chosen.Children.Add(Pill("\uE77B", _radio.Favorites.Count == 0 ? Tr("Выбрать исполнителей") : Tr("Изменить выбор"), () => _ = ChooseTasteAsync()));
        }

        void Render()
        {
            RenderNow();
            RenderTaste();
            RenderSources();
        }
        _onRadioChanged = Render;
        _onTrackChanged = RenderNow;
        Render();
    }
}
