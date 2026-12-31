using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace TExplorer;

// Filling a playlist: tracks are found by a bot and go to the chat one by one.
public sealed partial class MainWindow
{
    private Button BuildAddTracksButton(FilePage page)
    {
        const string label = "Добавить";
        var button = new Button { Content = IconLabel("\uE710", label), Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(14, 0, 14, 0) };
        AutomationProperties.SetName(button, "Добавить треки");
        ToolTipService.SetToolTip(button, $"Найти треки через @{MusicBots.Murglar} и добавить сюда");
        button.Click += (_, _) => _ = FindTracksAsync(page);
        return button;
    }

    private async Task FindTracksAsync(FilePage page)
    {
        if (_telegramService is not { } service || page.Chat is not { } chat)
            return;

        using var closing = CancellationTokenSource.CreateLinkedTokenSource(_workspaceLifetime.Token);
        var requests = new LatestRequest(closing.Token);
        var tracks = new List<BotTrack>();
        var (query, offset) = ("", "");

        TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ThemeBrush("MutedBrush") };
        var panel = new StackPanel { Spacing = 12, Width = 460 };
        var (searchHost, search, go) = BuildSearchField("Исполнитель или название, затем Enter", 38);
        panel.Children.Add(searchHost);
        var status = Note($"Запрос получит бот @{MusicBots.Murglar}. Добавленный трек " +
            (chat.IsSavedMessages ? "увидите только вы." : $"появится в чате {page.Target}, его увидят все участники."));
        panel.Children.Add(status);
        var start = new HyperlinkButton { Content = $"Открыть @{MusicBots.Murglar} в Telegram", Padding = new Thickness(0), Visibility = Visibility.Collapsed };
        panel.Children.Add(start);
        var rows = new StackPanel();
        var more = new Button { Content = "Показать ещё", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
        panel.Children.Add(new ScrollViewer
        {
            Height = Math.Clamp(Root.ActualHeight - 400, 180, 420),
            Content = new StackPanel { Children = { rows, more }, Margin = new Thickness(0, 0, 14, 0) }
        });

        void Render()
        {
            // Rows stay when more tracks come: rebuilding would lose the focus and scroll the list.
            foreach (var track in tracks.Skip(rows.Children.Count))
                rows.Children.Add(BuildFoundTrack(track, Add));
            more.Visibility = offset.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task SearchAsync(bool reset)
        {
            if (reset)
            {
                if (search.Text.Trim().Length == 0)
                    return;
                (query, offset) = (search.Text.Trim(), "");
            }
            var ct = requests.Begin();
            status.Text = "Ищем…";
            start.Visibility = Visibility.Collapsed;
            more.IsEnabled = false;
            try
            {
                var answer = await service.SearchMusicAsync(MusicBots.Murglar, chat.Id, query, offset, ct);
                if (ct.IsCancellationRequested)
                    return;
                if (reset)
                {
                    tracks.Clear();
                    rows.Children.Clear();
                }
                var known = tracks.Select(t => t.ResultId).ToHashSet();
                tracks.AddRange(answer.Tracks.Where(t => known.Add(t.ResultId)));
                offset = answer.Offset;
                status.Text = tracks.Count > 0 ? $"Нашлось: {tracks.Count}{(offset.Length > 0 ? ", есть ещё" : "")}."
                    : answer.Wish is { } wish ? $"Бот просит сначала открыть его: «{wish.Text}»."
                    : "Ничего не нашлось. Попробуйте только название или только исполнителя.";
                if (tracks.Count == 0 && answer.Wish is { } needed)
                {
                    start.NavigateUri = new Uri($"https://t.me/{MusicBots.Murglar}?start={Uri.EscapeDataString(needed.Start)}");
                    start.Visibility = Visibility.Visible;
                }
                Render();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Another search has begun or the window is closed.
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException or IOException)
            {
                status.Text = ex is InvalidOperationException ? ex.Message : "Бот не ответил. Проверьте интернет и попробуйте ещё раз.";
            }
            finally
            {
                more.IsEnabled = true;
            }
        }

        async Task<bool> Add(BotTrack track)
        {
            var transfer = _transfers.Add(TransferKind.Send, $"«{track.Title}» в {page.Target}", async (t, ct) =>
            {
                t.Report("Отправляем трек…");
                var isThere = await service.AddTrackAsync(chat.Id, page.Topic?.ForumTopicId ?? 0, track, () => t.Report("Ждём трек от бота…"), ct);
                if (_filePage is { } open && open.Chat?.Id == chat.Id && (open.Topic is null || open.Topic.ForumTopicId == page.Topic?.ForumTopicId))
                    open.Refresh();
                return isThere
                    ? new TransferResult("Трек добавлен.")
                    : new TransferResult("Бот прислал сообщение без трека. Оно осталось в чате.", HasProblem: true);
            });
            await transfer.Completion;
            if (transfer.State == TransferState.Problem)
                status.Text = transfer.Text;
            return transfer.State == TransferState.Done;
        }

        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter)
                return;
            e.Handled = true;
            _ = SearchAsync(reset: true);
        };
        go.Click += (_, _) => _ = SearchAsync(reset: true);
        more.Click += (_, _) => _ = SearchAsync(reset: false);

        await AskAsync("Добавить треки", panel, "", configure: d =>
        {
            d.CloseButtonText = "Готово";
            d.DefaultButton = ContentDialogButton.None;
            d.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        });
        closing.Cancel();
    }

    /// <param name="add">Tells whether the track has got to the chat.</param>
    private Grid BuildFoundTrack(BotTrack track, Func<BotTrack, Task<bool>> add)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        row.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Background = ThemeBrush("AccentSubtleBrush"), Child = Icon("\uE8D6", 16, ThemeBrush("AccentBrush")) });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = track.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        var details = new[] { track.Details.ReplaceLineEndings(" "), track.DurationSeconds > 0 ? ChatModes.Clock(TimeSpan.FromSeconds(track.DurationSeconds)) : "",
            MusicBots.SourceOf(track.Details) == track.Source ? "" : track.Source };
        text.Children.Add(new TextBlock { Text = string.Join(" · ", details.Where(p => p.Length > 0)), FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        // One button for all states: a focused element that disappears would scroll the list.
        var button = new Button { Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17) };
        void Show(string glyph, string name, string brush, bool canAdd)
        {
            button.Content = Icon(glyph, 14, ThemeBrush(brush));
            button.IsHitTestVisible = canAdd;
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
        }
        var canAdd = true;
        Show("\uE710", $"Добавить «{track.Title}»", "SecondaryBrush", canAdd);
        button.Click += async (_, _) =>
        {
            if (!canAdd)
                return;
            canAdd = false;
            Show("\uE712", $"Добавляем «{track.Title}»", "MutedBrush", canAdd);
            canAdd = !await add(track);
            if (canAdd)
                Show("\uE72C", $"Не добавлен, повторить «{track.Title}»", "WarningTextBrush", canAdd);
            else
                Show("\uE73E", $"Добавлен «{track.Title}»", "SuccessBrush", canAdd);
        };
        Grid.SetColumn(button, 2);
        row.Children.Add(button);
        return row;
    }
}
