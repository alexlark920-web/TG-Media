using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace TExplorer;

// Filling a playlist: tracks are found by a bot and go to the chat one by one.
public sealed partial class MainWindow
{
    private Dictionary<string, BotRecord> _botRecords = [];

    private Button BuildAddTracksButton(FilePage page)
    {
        var label = Tr("Добавить");
        var button = new Button { Content = IconLabel("\uE710", label), Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(14, 0, 14, 0) };
        AutomationProperties.SetName(button, Tr("Добавить треки"));
        ToolTipService.SetToolTip(button, Tr($"Найти треки через @{MusicBots.Murglar} и добавить сюда"));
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
        var (searchHost, search, go) = BuildSearchField(Tr("Исполнитель или название, затем Enter"), 38);
        panel.Children.Add(searchHost);
        var status = Note(Tr($"Запрос получит бот @{MusicBots.Murglar}. Добавленный трек ") +
            (chat.IsSavedMessages ? Tr("увидите только вы.") : Tr($"появится в чате {page.Target}, его увидят все участники.")));
        panel.Children.Add(status);
        var start = new HyperlinkButton { Content = Tr($"Открыть @{MusicBots.Murglar} в Telegram"), Padding = new Thickness(0), Visibility = Visibility.Collapsed };
        panel.Children.Add(start);
        var rows = new StackPanel();
        var more = new Button { Content = Tr("Показать ещё"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
        panel.Children.Add(new ScrollViewer
        {
            Height = Math.Clamp(Root.ActualHeight - 400, 180, 420),
            Content = new StackPanel { Children = { rows, more }, Margin = new Thickness(0, 0, 14, 0) }
        });

        void Render()
        {
            // Rows stay when more tracks come: rebuilding would lose the focus and scroll the list.
            foreach (var track in tracks.Skip(rows.Children.Count))
                rows.Children.Add(BuildFoundTrack(track, MusicBots.IsDoubtful(MusicBots.Chance(track, _botRecords, DateTimeOffset.Now)), Add));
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
            status.Text = Tr("Ищем…");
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
                tracks.AddRange(MusicBots.Order(answer.Tracks, query, _botRecords, DateTimeOffset.Now).Where(t => known.Add(t.ResultId)));
                offset = answer.Offset;
                status.Text = tracks.Count > 0 ? Tr($"Нашлось: {tracks.Count}{(offset.Length > 0 ? Tr(", есть ещё") : "")}.")
                    : answer.Wish is { } wish ? Tr($"Бот просит сначала открыть его: «{wish.Text}».")
                    : Tr("Ничего не нашлось. Попробуйте только название или только исполнителя.");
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
                status.Text = ex is InvalidOperationException ? ex.Message : Tr("Бот не ответил. Проверьте интернет и попробуйте ещё раз.");
            }
            finally
            {
                more.IsEnabled = true;
            }
        }

        async Task<BotDelivery> Add(BotTrack track, long failed)
        {
            var delivery = new BotDelivery("", failed);
            var transfer = _transfers.Add(TransferKind.Send, Tr($"«{track.Title}» в {page.Target}"), async (t, ct) =>
            {
                t.Report(Tr("Отправляем трек…"));
                delivery = await service.AddTrackAsync(chat.Id, page.Topic?.ForumTopicId ?? 0, track, failed, () => t.Report(Tr("Ждём трек от бота…")), ct);
                if (track.Kind.Length > 0)
                {
                    _botRecords[track.Kind] = MusicBots.Note(_botRecords.GetValueOrDefault(track.Kind), delivery.Problem.Length == 0, DateTimeOffset.Now);
                    SavePreferences();
                }
                if (_filePage is { } open && open.Chat?.Id == chat.Id && (open.Topic is null || open.Topic.ForumTopicId == page.Topic?.ForumTopicId))
                    open.Refresh();
                return delivery.Problem.Length == 0
                    ? new TransferResult(Tr("Трек добавлен."))
                    : new TransferResult(Tr($"Трек не загрузился: {delivery.Problem}."), HasProblem: true);
            });
            await transfer.Completion;
            return transfer.State == TransferState.Done || delivery.Problem.Length > 0 ? delivery : delivery with { Problem = transfer.Text.TrimEnd('.') };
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

        await AskAsync(Tr("Добавить треки"), panel, "", configure: d =>
        {
            d.CloseButtonText = Tr("Готово");
            d.DefaultButton = ContentDialogButton.None;
            d.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        });
        closing.Cancel();
    }

    /// <param name="isDoubtful">The service has not been delivering lately.</param>
    /// <param name="add">Gets the message of the failed attempt, or 0.</param>
    private Grid BuildFoundTrack(BotTrack track, bool isDoubtful, Func<BotTrack, long, Task<BotDelivery>> add)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        row.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Background = ThemeBrush("AccentSubtleBrush"), Child = Icon("\uE8D6", 16, ThemeBrush("AccentBrush")) });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = track.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        var details = new[]
        {
            track.Details.ReplaceLineEndings(" "),
            track.DurationSeconds > 0 ? ChatModes.Clock(TimeSpan.FromSeconds(track.DurationSeconds)) : "",
            track.Source.Length > 0 && MusicBots.SourceOf(track.Details) == track.Source ? "" : Tr(track.Source),
            track.Format,
            isDoubtful ? Tr("может не загрузиться") : ""
        };
        var usual = string.Join(" · ", details.Where(p => p.Length > 0));
        var second = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        void Tell(string line, string brush)
        {
            second.Text = line;
            second.Foreground = ThemeBrush(brush);
            ToolTipService.SetToolTip(second, line);
        }
        Tell(usual, "MutedBrush");
        text.Children.Add(second);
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
        var failed = 0L;
        Show("\uE710", Tr($"Добавить «{track.Title}»"), "SecondaryBrush", canAdd);
        button.Click += async (_, _) =>
        {
            if (!canAdd)
                return;
            canAdd = false;
            Show("\uE712", Tr($"Добавляем «{track.Title}»"), "MutedBrush", canAdd);
            Tell(usual, "MutedBrush");
            var delivery = await add(track, failed);
            canAdd = delivery.Problem.Length > 0;
            failed = delivery.MessageId;
            if (canAdd)
                Tell(Tr($"Не загрузился: {delivery.Problem}"), "WarningTextBrush");
            if (canAdd)
                Show("\uE72C", Tr($"Не добавлен, повторить «{track.Title}»"), "WarningTextBrush", canAdd);
            else
                Show("\uE73E", Tr($"Добавлен «{track.Title}»"), "SuccessBrush", canAdd);
        };
        Grid.SetColumn(button, 2);
        row.Children.Add(button);
        return row;
    }
}
