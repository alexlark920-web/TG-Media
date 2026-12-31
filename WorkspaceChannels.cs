using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// Creates private channels that open at once as a playlist, an album, a folder or a feed.
public sealed partial class MainWindow
{
    private async Task CreateChannelsAsync()
    {
        if (_telegramService is not { IsReady: true } service || _isAsking)
            return;

        var modes = new[] { ChatMode.Playlist, ChatMode.Gallery, ChatMode.Files, ChatMode.Feed };
        var chosen = new PillTabs(modes.Select(m => ((object)ModeLabel(m).Name, Tr($"Режим канала: {ModeLabel(m).Name}"))), 0, ThemeBrush);
        var mode = modes[0];
        chosen.SelectionChanged += index => mode = modes[index];
        var names = new TextBox
        {
            AcceptsReturn = true,
            PlaceholderText = Tr("Название канала"),
            MinHeight = 96,
            MaxHeight = 220,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetName(names, Tr("Названия каналов"));
        ScrollViewer.SetVerticalScrollBarVisibility(names, ScrollBarVisibility.Auto);
        TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };
        var state = Note(string.Empty);
        AutomationProperties.SetLiveSetting(state, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var progress = new ProgressBar { Visibility = Visibility.Collapsed };
        var panel = new StackPanel
        {
            Spacing = 12,
            Width = 440,
            Children =
            {
                Note(Tr("Чтобы создать несколько каналов сразу, напишите каждое название с новой строки.")),
                names,
                Note(Tr("Открывать как:")),
                chosen,
                Note(Tr("Каналы будут закрытыми: кроме вас, их никто не увидит, пока вы сами кого-нибудь не пригласите.")),
                state,
                progress
            }
        };

        var created = new List<long>();
        var isStopped = false;
        string? refused = null; // The names for which the reason is shown.
        var work = Task.CompletedTask;

        async Task CreateAsync(ContentDialog dialog)
        {
            var left = NewChannels.Names(names.Text);
            var total = left.Count;
            var problem = string.Empty;
            names.IsEnabled = chosen.IsHitTestVisible = dialog.IsPrimaryButtonEnabled = false;
            dialog.CloseButtonText = total > 1 ? Tr("Остановить") : Tr("Закрыть");
            progress.Maximum = total;
            progress.IsIndeterminate = total == 1;
            progress.Visibility = Visibility.Visible;
            while (left.Count > 0 && !isStopped)
            {
                state.Text = Tr($"Создаём «{left[0]}»") + (total > 1 ? Tr($", {total - left.Count + 1} из {total}…") : "…");
                try
                {
                    (var id, problem) = await service.CreateChannelAsync(left[0]);
                    if (id == 0)
                        break;
                    created.Add(id);
                    _chatModes[$"{id}:0"] = (int)mode;
                    SavePreferences();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or ObjectDisposedException)
                {
                    problem = Tr("Telegram не ответил. Проверьте список каналов, прежде чем создавать этот снова.");
                    break;
                }
                left.RemoveAt(0);
                progress.Value = total - left.Count;
                if (left.Count > 0)
                    await Task.Delay(TimeSpan.FromSeconds(2)); // Telegram does not like many channels in a row.
            }
            if (isStopped)
                return;
            if (left.Count == 0)
            {
                dialog.Hide();
                return;
            }
            // What is not created yet stays in the box for another try.
            names.Text = refused = string.Join("\r", left);
            names.IsEnabled = chosen.IsHitTestVisible = true;
            progress.Visibility = Visibility.Collapsed;
            dialog.CloseButtonText = Tr("Закрыть");
            state.Text = (created.Count > 0 ? Tr($"Создано каналов: {created.Count}. ") : "") + problem;
            dialog.IsPrimaryButtonEnabled = true;
        }

        await AskAsync(Tr("Новый канал"), panel, Tr("Создать"), configure: dialog =>
        {
            dialog.IsPrimaryButtonEnabled = false;
            names.TextChanged += (_, _) =>
            {
                if (!work.IsCompleted || names.Text == refused)
                    return; // The event comes later than the text is set: the reason has to stay.
                refused = null;
                var list = NewChannels.Names(names.Text);
                var problem = NewChannels.Problem(list);
                var known = list.Where(n => _sourceTree?.AllChatsById.Values.Any(c => c.Category == ChatCategory.Channel && c.Title.Equals(n, StringComparison.CurrentCultureIgnoreCase)) == true).ToList();
                state.Text = problem.Length > 0 ? problem
                    : known.Count > 0 ? Tr($"Канал с таким названием уже есть: «{string.Join(Tr("», «"), known.Take(3))}».")
                    : list.Count > 1 ? Tr($"Будет создано каналов: {list.Count}.") : string.Empty;
                dialog.IsPrimaryButtonEnabled = list.Count > 0 && problem.Length == 0;
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true; // The window stays open to show how it goes.
                if (work.IsCompleted)
                    work = CreateAsync(dialog);
            };
            dialog.Closing += (_, _) => isStopped = true;
            dialog.Opened += (_, _) => names.Focus(FocusState.Programmatic);
        });

        await work; // Stopping waits for the channel that is being created.
        if (created.Count == 0)
            return;
        await RefreshSourcesFromTelegramAsync();
        if (created.Count == 1 && FindChat(created[0]) is not null)
            Navigate(new NavLocation(NavKind.Chat, ChatId: created[0]));
        _status.Text = created.Count == 1 ? Tr("Канал создан") : Tr($"Создано каналов: {created.Count}");
    }
}
