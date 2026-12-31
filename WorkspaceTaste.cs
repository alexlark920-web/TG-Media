using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace TExplorer;

// The choice of favourite performers: the radio starts from them and then learns by itself.
public sealed partial class MainWindow
{
    private const int FirstPerformers = 36;
    private const int MorePerformers = 24;
    private const int RelatedPerformers = 3;

    private List<Performer<TelegramMediaItem>>? _performers; // Null until the channels have been looked through.
    private bool _isOfferingTaste;

    private static string GenreName(Genre genre) => genre switch
    {
        Genre.Rock => Tr("Рок"),
        Genre.Pop => Tr("Поп"),
        Genre.HipHop => Tr("Хип-хоп"),
        Genre.Electronic => Tr("Электроника"),
        Genre.Metal => Tr("Метал"),
        Genre.Indie => Tr("Инди"),
        Genre.Jazz => Tr("Джаз"),
        Genre.Classical => Tr("Неоклассика"),
        _ => string.Empty
    };

    /// <summary>Looks through the channels once; afterwards the list is ready at once.</summary>
    /// <returns>False when it did not work: then only well-known performers can be shown.</returns>
    private async Task<bool> FindPerformersAsync()
    {
        if (_performers is not null)
            return true;
        if (_telegramService is not { IsReady: true, IsOffline: false } service)
            return false;
        try
        {
            var songs = await service.FindSongsAsync(_radio.Known, _radio.Muted, _workspaceLifetime.Token);
            if (service != _telegramService)
                return false;
            await LoadMyAudioAsync();
            _performers = Performers.Collect(songs.Concat(_myTracks ?? []).Select(s =>
                (ChatModes.TrackText(s.Name, s.PerformerOrTitle).Performer, s.ChatId, s, s.ThumbnailFileId > 0 || !string.IsNullOrWhiteSpace(s.MiniThumbnailBase64))));
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Once after the installation or an update, when there is music to choose from and nothing else is going on.</summary>
    private async void OfferTaste()
    {
        if (_radio.TasteAsked || _isOfferingTaste)
            return;
        _isOfferingTaste = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), _workspaceLifetime.Token); // The window comes up first.
            if (!await FindPerformersAsync() || _performers is not { Count: >= 5 })
                return; // The radio could not play the choice yet. The button on its page stays.
            while (_isAsking || _quickLookOverlay is not null || _isSigningOut || _showingSettings || _transfers.ActiveCount > 0)
                await Task.Delay(TimeSpan.FromSeconds(5), _workspaceLifetime.Token);
            if (!_radio.TasteAsked && _telegramService is { IsReady: true })
                await ChooseTasteAsync();
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
        finally
        {
            _isOfferingTaste = false;
        }
    }

    /// <summary>A round cover of one of the performer's songs, or letters.</summary>
    private Grid BuildFace(string name, TelegramMediaItem? cover, double size, CancellationToken ct)
    {
        var face = new Grid { Width = size, Height = size };
        var seed = Radio.PerformerKey(name).Aggregate(7L, (sum, letter) => sum * 31 % 1_000_003 + letter);
        face.Children.Add(new Ellipse { Fill = new SolidColorBrush(ToColor(AvatarText.ColorOf(seed))) });
        face.Children.Add(new TextBlock
        {
            Text = AvatarText.InitialsOf(name),
            FontSize = size * 0.34,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (cover is not null)
            face.Children.Add(new Border { CornerRadius = new CornerRadius(size / 2), Child = BuildAudioCover(cover, ct) });
        AutomationProperties.SetAccessibilityView(face, AccessibilityView.Raw);
        return face;
    }

    private TelegramMediaItem? CoverOf(string name) => _performers?.Find(p => p.Key == Radio.PerformerKey(name))?.Cover;

    /// <summary>The chosen ones in a row, the latest first, each a little over the next.</summary>
    private StackPanel BuildFaces(IReadOnlyList<string> names, double size, CancellationToken ct)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = -size / 4 };
        foreach (var name in names.Reverse().Take(9))
            row.Children.Add(FramedFace(name, size, ct));
        return row;
    }

    private Grid FramedFace(string name, double size, CancellationToken ct)
    {
        var face = BuildFace(name, CoverOf(name), size - 4, ct);
        face.Margin = new Thickness(2);
        var framed = new Grid { Width = size, Height = size, Tag = name };
        framed.Children.Add(new Ellipse { Fill = ThemeBrush("CardBrush") }); // Keeps the faces apart where they overlap.
        framed.Children.Add(face);
        ToolTipService.SetToolTip(framed, name);
        return framed;
    }

    private async Task ChooseTasteAsync()
    {
        if (_isAsking)
            return;
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(_workspaceLifetime.Token);
        var before = _radio.Favorites.Select(Radio.PerformerKey).ToHashSet();
        var wasRadioOn = IsRadioOn;
        var width = Math.Clamp(Root.ActualWidth - 140, 340, 664);

        TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };
        var intro = Note(Tr("Радио начнёт с тех, кого вы отметите, а дальше учится само: что дослушиваете, звучит чаще, что пропускаете, реже."));
        var (searchHost, search, _) = BuildSearchField(Tr("Найти или вписать исполнителя"), 38);
        AutomationProperties.SetName(search, Tr("Найти или вписать исполнителя"));
        var loading = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };

        var all = Performers.WithKnown<TelegramMediaItem>(_performers ?? []);
        var shown = new List<Performer<TelegramMediaItem>>();
        var tiles = new Dictionary<string, (ToggleButton Button, Action Mark)>();
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 108, ItemHeight = 144, HorizontalAlignment = HorizontalAlignment.Center };
        var more = new Button { Content = Tr("Показать ещё"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
        var scroller = new ScrollViewer
        {
            Height = Math.Clamp(Root.ActualHeight - 400, 160, 456),
            Content = new StackPanel { Children = { grid, more } },
            HorizontalScrollMode = ScrollMode.Disabled
        };
        var faces = new StackPanel { Orientation = Orientation.Horizontal, Spacing = -9 };
        var count = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        var summary = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Height = 36, Children = { faces, count } };
        ContentDialog? window = null;

        bool IsChosen(string key) => _radio.Favorites.Any(f => Radio.PerformerKey(f) == key);

        void RenderSummary()
        {
            var chosen = _radio.Favorites.AsEnumerable().Reverse().Take(9).ToList();
            // Only what has changed: the newcomer pops in and the others move over.
            foreach (var old in faces.Children.Cast<Grid>().Where(f => !chosen.Contains((string)f.Tag)).ToList())
                faces.Children.Remove(old);
            for (var i = 0; i < chosen.Count; i++)
            {
                if (i < faces.Children.Count && (string)((Grid)faces.Children[i]).Tag == chosen[i])
                    continue;
                var face = FramedFace(chosen[i], 36, closing.Token);
                face.Loaded += (_, _) =>
                {
                    Motion.GlideOnMove(face);
                    Motion.Pop(face);
                };
                faces.Children.Insert(i, face);
            }
            faces.Visibility = chosen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            count.Text = _radio.Favorites.Count switch
            {
                0 => Tr("Отметьте тех, кого любите. Рядом появятся похожие."),
                < 5 => Tr($"Выбрано: {_radio.Favorites.Count}. Чем больше, тем разнообразнее радио."),
                _ => Tr($"Выбрано: {_radio.Favorites.Count}")
            };
            count.Foreground = ThemeBrush(_radio.Favorites.Count == 0 ? "MutedBrush" : "SecondaryBrush");
            if (window is not null)
                window.IsPrimaryButtonEnabled = _radio.Favorites.Count > 0 || wasRadioOn;
        }

        void Choose(Performer<TelegramMediaItem> performer, bool isOn)
        {
            Radio.SetFavorite(_radio, performer.Name, isOn);
            SaveRadio(); // At once: closing the window loses nothing.
            if (isOn)
            {
                var at = shown.FindIndex(p => p.Key == performer.Key);
                if (at < 0)
                    shown.Insert(at = 0, performer);
                // The similar ones come from below or from outside, so the chosen one stays under the pointer.
                var settled = shown.Take(at + 1).Select(p => p.Key).Concat(_radio.Favorites.Select(Radio.PerformerKey)).ToHashSet();
                var related = Performers.Related(performer, all, settled, RelatedPerformers);
                shown.RemoveAll(related.Contains);
                shown.InsertRange(at + 1, related);
                if (search.Text.Trim().Length == 0)
                    RenderTiles();
            }
            if (tiles.TryGetValue(performer.Key, out var tile))
                tile.Mark();
            RenderSummary();
        }

        ToggleButton BuildTile(Performer<TelegramMediaItem> performer)
        {
            const double size = 84;
            var ring = new Ellipse { Stroke = ThemeBrush("AccentBrush"), StrokeThickness = 3, Width = size + 10, Height = size + 10 };
            var badge = new Grid
            {
                Width = 26,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Children = { new Ellipse { Fill = ThemeBrush("AccentBrush"), Stroke = ThemeBrush("CardBrush"), StrokeThickness = 2 }, Icon("\uE73E", 12, ThemeBrush("CardBrush")) }
            };
            var picture = new Grid { Width = size + 10, Height = size + 10, Children = { BuildFace(performer.Name, performer.Cover, size, closing.Token), ring, badge } };
            var name = new TextBlock { Text = performer.Name, FontSize = 13, Foreground = ThemeBrush("SecondaryBrush"), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
            var isWritten = performer is { Songs: 0, Genre: Genre.None };
            var line = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            line.Text = performer.Songs > 0 ? Tr($"Треков: {performer.Songs}") : GenreName(performer.Genre);
            var tile = new ToggleButton
            {
                Width = 104,
                Height = 140,
                Padding = new Thickness(4, 2, 4, 2),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Children = { picture, name, line }
                }
            };
            // The ring and the tick say that it is chosen; the tile itself only answers the pointer.
            foreach (var chosen in new[] { "", "Checked" })
            {
                foreach (var (state, brush) in new[] { ("", "HoverOffBrush"), ("PointerOver", "HoverBrush"), ("Pressed", "PressBrush") })
                    tile.Resources[$"ToggleButtonBackground{chosen}{state}"] = ThemeBrush(brush);
            }
            AutomationProperties.SetName(tile, performer.Name);
            ToolTipService.SetToolTip(tile, performer.Name);
            void Mark()
            {
                var isOn = IsChosen(performer.Key);
                var isNew = isOn && ring.Visibility == Visibility.Collapsed && tile.IsLoaded;
                tile.IsChecked = isOn;
                ring.Visibility = badge.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
                if (isWritten)
                    line.Text = isOn ? Tr("Добавлен вами") : Tr("Добавить");
                AutomationProperties.SetHelpText(tile, line.Text);
                name.FontWeight = isOn ? FontWeights.SemiBold : FontWeights.Normal;
                if (isNew)
                {
                    tile.UpdateLayout(); // The tick has no size until then.
                    Motion.Pop(badge);
                }
            }
            tiles[performer.Key] = (tile, Mark);
            ring.Visibility = Visibility.Collapsed;
            Mark();
            tile.Click += (_, _) => Choose(performer, tile.IsChecked == true);
            var isFirst = true;
            tile.Loaded += (_, _) =>
            {
                Motion.GlideOnMove(tile);
                if (isFirst)
                    Motion.Enter(tile, fromY: 10);
                isFirst = false;
            };
            return tile;
        }

        // What can be written in: a name that nobody of the found has.
        List<Performer<TelegramMediaItem>> Visible()
        {
            var text = search.Text.Trim();
            if (text.Length == 0)
                return shown;
            var found = Performers.Find([.. shown.Where(s => !all.Any(p => p.Key == s.Key)), .. all], text);
            if (Performers.IsName(text) && !found.Any(p => p.Key == Radio.PerformerKey(text)))
                found.Add(new(text, 0, new HashSet<long>(), Genre.None, null));
            return found.Take(FirstPerformers).ToList();
        }

        void RenderTiles()
        {
            var wanted = Visible();
            var keys = wanted.Select(p => p.Key).ToHashSet();
            foreach (var old in tiles.Where(t => !keys.Contains(t.Key)).Select(t => t.Value.Button).ToList())
                grid.Children.Remove(old);
            for (var i = 0; i < wanted.Count; i++)
            {
                var tile = tiles.TryGetValue(wanted[i].Key, out var known) ? known.Button : BuildTile(wanted[i]);
                if (i < grid.Children.Count && grid.Children[i] == tile)
                    continue;
                grid.Children.Remove(tile);
                grid.Children.Insert(i, tile);
            }
            more.Visibility = search.Text.Trim().Length == 0 && all.Any(p => shown.All(s => s.Key != p.Key)) ? Visibility.Visible : Visibility.Collapsed;
        }

        void Fill()
        {
            all = Performers.WithKnown<TelegramMediaItem>(_performers ?? []);
            shown = Performers.First(all, _radio.Favorites, FirstPerformers);
            tiles.Clear();
            grid.Children.Clear();
            RenderTiles();
            RenderSummary();
        }

        async Task LoadAsync()
        {
            loading.Visibility = Visibility.Visible;
            grid.IsHitTestVisible = false;
            var isFound = await FindPerformersAsync();
            if (closing.IsCancellationRequested)
                return;
            loading.Visibility = Visibility.Collapsed;
            grid.IsHitTestVisible = true;
            if (!isFound)
                intro.Text = Tr("Не удалось просмотреть ваши каналы, поэтому здесь только известные исполнители. Любого другого можно вписать.");
            Fill();
        }

        search.TextChanged += (_, _) =>
        {
            RenderTiles();
            scroller.ChangeView(null, 0, null, disableAnimation: true);
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || search.Text.Trim().Length == 0 || Visible().FirstOrDefault() is not { } first)
                return;
            e.Handled = true;
            Choose(first, true);
            search.Text = string.Empty; // Ready for the next name.
        };
        more.Click += (_, _) =>
        {
            var known = shown.Select(p => p.Key).ToHashSet();
            shown.AddRange(all.Where(p => !known.Contains(p.Key)).Take(MorePerformers));
            RenderTiles();
        };

        _radio.TasteAsked = true;
        SaveRadio();
        var panel = new StackPanel { Spacing = 14, Width = width, Children = { intro, searchHost, loading, scroller, summary } };
        var isDone = await AskAsync(Tr("Какая музыка вам близка?"), panel, wasRadioOn ? Tr("Готово") : Tr("Включить радио"), configure: dialog =>
        {
            window = dialog;
            dialog.Resources["ContentDialogMaxWidth"] = 760.0;
            dialog.Resources["ContentDialogMaxHeight"] = 860.0;
            dialog.CloseButtonText = before.Count == 0 ? Tr("Позже") : Tr("Закрыть");
            dialog.DefaultButton = ContentDialogButton.None; // Enter chooses the found performer.
            dialog.PrimaryButtonStyle = AccentButtonStyle;
            dialog.CloseButtonStyle = (Style)Application.Current.Resources[typeof(Button)]; // A pill like its neighbour.
            dialog.Opened += (_, _) => (grid.Children.FirstOrDefault() as Control)?.Focus(FocusState.Programmatic); // The covers come first, not the search.
            if (_performers is null)
            {
                RenderSummary();
                _ = LoadAsync();
            }
            else
                Fill();
        });
        closing.Cancel();

        _onRadioChanged?.Invoke();
        if (isDone && !IsRadioOn)
        {
            Navigate(new NavLocation(NavKind.Radio));
            await StartRadioAsync();
        }
        else if (IsRadioOn && !before.SetEquals(_radio.Favorites.Select(Radio.PerformerKey)))
        {
            // The track that plays stays, what comes next is chosen again.
            _queue.Update(_queue.Items.Take(_queue.CurrentIndex + 1).ToList());
            await GrowRadioAsync();
        }
    }
}
