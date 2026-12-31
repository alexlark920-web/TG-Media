using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;

namespace TExplorer;

// Transfers in the window: one line at the top for the most important one, and the full list behind a button.
public sealed partial class MainWindow
{
    private readonly TransferList _transfers = new();
    private readonly SemaphoreSlim _downloadSlots = new(3); // Shared by all groups, so ten groups do not mean thirty downloads.
    private readonly TextBlock _workText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380 };
    private readonly Button _workButton = new() { FontSize = 12, Padding = new Thickness(10, 4, 10, 5) };
    private readonly TextBlock _workCount = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _workBar = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel _transferRows = new() { Spacing = 14 };
    private readonly Dictionary<Transfer, TransferRow> _rowOf = [];
    private Flyout? _transferFlyout;

    private sealed record TransferRow(FrameworkElement Root, TextBlock Text, ProgressBar Bar, Button Action, Button Folder);

    private FrameworkElement BuildWorkBar()
    {
        AutomationProperties.SetAutomationId(_workText, "WorkText");
        AutomationProperties.SetLiveSetting(_workText, AutomationLiveSetting.Polite);
        _workBar.Children.Add(_workText);
        _workBar.Children.Add(_workButton);

        var listContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        listContent.Children.Add(Icon("\uE8CB", 12));
        listContent.Children.Add(_workCount);
        var listButton = new Button { Content = listContent, Padding = new Thickness(10, 4, 10, 5), Flyout = _transferFlyout = BuildTransferFlyout() };
        AutomationProperties.SetName(listButton, Tr("Все передачи"));
        ToolTipService.SetToolTip(listButton, Tr("Все передачи"));
        _workBar.Children.Add(listButton);

        _workButton.Click += (_, _) =>
        {
            if (_transfers.Featured is { } transfer)
                CancelOrRemove(transfer);
        };
        _transfers.ListChanged += () =>
        {
            UpdateWorkBar();
            if (_transferFlyout.IsOpen)
                FillTransferRows();
        };
        _transfers.TransferChanged += transfer =>
        {
            UpdateWorkBar();
            if (_rowOf.TryGetValue(transfer, out var row))
                UpdateTransferRow(transfer, row);
        };
        Motion.FadeIn(_workBar);
        return _workBar;
    }

    private void CancelOrRemove(Transfer transfer)
    {
        if (transfer.IsActive)
            transfer.Cancel();
        else
            _transfers.Remove(transfer);
    }

    private void UpdateWorkBar()
    {
        var featured = _transfers.Featured;
        if (featured is null && _workBar.Visibility == Visibility.Visible)
            _fileList?.Focus(FocusState.Programmatic); // The bar is about to disappear with the focus.
        _workBar.Visibility = featured is null ? Visibility.Collapsed : Visibility.Visible;
        _status.Visibility = featured is null ? Visibility.Visible : Visibility.Collapsed;
        if (featured is null)
            return;

        _workText.Text = featured.Text;
        ToolTipService.SetToolTip(_workText, $"{featured.Title}\n{featured.Text}");
        _workButton.Content = featured.IsActive ? Tr("Отменить") : Tr("Закрыть");
        _workButton.IsEnabled = !featured.IsCancelling;
        _workCount.Text = _transfers.Items.Count.ToString();
    }

    // ---- The list

    private Flyout BuildTransferFlyout()
    {
        var clear = new HyperlinkButton { Content = Tr("Убрать завершённые"), FontSize = 12, Padding = new Thickness(6, 2, 6, 3) };
        clear.Click += (_, _) => _transfers.RemoveFinished();
        var header = new Grid();
        header.Children.Add(new TextBlock { Text = Tr("Передачи"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(clear);

        var panel = new StackPanel { Width = 400, Spacing = 12 };
        panel.Children.Add(header);
        panel.Children.Add(new ScrollViewer
        {
            Content = _transferRows,
            MaxHeight = 420,
            Padding = new Thickness(0, 0, 14, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        var flyout = new Flyout { Content = panel, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) => FillTransferRows();
        flyout.Closed += (_, _) =>
        {
            _transferRows.Children.Clear();
            _rowOf.Clear();
        };
        return flyout;
    }

    private void FillTransferRows()
    {
        _transferRows.Children.Clear();
        _rowOf.Clear();
        if (_transfers.Items.Count == 0)
        {
            _transferFlyout?.Hide();
            return;
        }
        foreach (var transfer in _transfers.Items)
        {
            var row = BuildTransferRow(transfer);
            _rowOf[transfer] = row;
            _transferRows.Children.Add(row.Root);
            UpdateTransferRow(transfer, row);
        }
    }

    private TransferRow BuildTransferRow(Transfer transfer)
    {
        var root = new Grid { ColumnSpacing = 12 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = Icon(transfer.Kind switch
        {
            TransferKind.Send => "\uE898",
            TransferKind.Delete => "\uE74D",
            _ => "\uE896"
        }, 16, ThemeBrush("AccentBrush"));
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        root.Children.Add(icon);

        var middle = new StackPanel { Spacing = 4 };
        middle.Children.Add(new TextBlock { Text = transfer.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis };
        middle.Children.Add(text);
        var bar = new ProgressBar { Maximum = 1 };
        AutomationProperties.SetName(bar, transfer.Title);
        middle.Children.Add(bar);
        var folder = new Button { Content = Tr("Открыть папку"), FontSize = 12, Padding = new Thickness(10, 3, 10, 4), Visibility = Visibility.Collapsed };
        folder.Click += (_, _) => OpenFolder(transfer);
        middle.Children.Add(folder);
        Grid.SetColumn(middle, 1);
        root.Children.Add(middle);

        var action = new Button { Width = 30, Height = 30, Padding = new Thickness(0), Content = Icon("\uE711", 11), VerticalAlignment = VerticalAlignment.Top };
        action.Click += (_, _) => CancelOrRemove(transfer);
        Grid.SetColumn(action, 2);
        root.Children.Add(action);
        return new TransferRow(root, text, bar, action, folder);
    }

    private void UpdateTransferRow(Transfer transfer, TransferRow row)
    {
        row.Text.Text = transfer.Text;
        row.Text.Foreground = transfer.State == TransferState.Problem ? ThemeBrush("WarningTextBrush") : ThemeBrush("MutedBrush");
        row.Bar.Visibility = transfer.IsActive ? Visibility.Visible : Visibility.Collapsed;
        row.Bar.IsIndeterminate = transfer is { State: TransferState.Running, Fraction: null };
        row.Bar.Value = transfer.Fraction ?? 0;
        row.Action.IsEnabled = !transfer.IsCancelling;
        var name = transfer.IsActive ? Tr("Отменить") : Tr("Убрать из списка");
        AutomationProperties.SetName(row.Action, $"{name}: {transfer.Title}");
        ToolTipService.SetToolTip(row.Action, name);
        row.Folder.Visibility = transfer.Folder is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenFolder(Transfer transfer)
    {
        if (Directory.Exists(transfer.Folder))
            Process.Start(new ProcessStartInfo(transfer.Folder) { UseShellExecute = true });
        else
            _status.Text = Tr("Папки больше нет.");
    }

    // ---- One file

    /// <param name="status">A label near the file that repeats the progress and shows the result.</param>
    /// <param name="keep">False when the result is visible by itself, such as an opened file.</param>
    private async Task DownloadOneAsync(
        TelegramMediaItem item, string title, TextBlock status, bool keep, Func<string, Task<TransferResult>> finish)
    {
        if (_telegramService is not { } service)
            return;

        var transfer = _transfers.Add(TransferKind.Download, title, async (transfer, ct) =>
        {
            var progress = new Progress<TelegramDownloadProgress>(p =>
            {
                transfer.Report(
                    p.TotalBytes > 0 ? Tr($"Скачиваем: {FormatSize(p.DownloadedBytes)} из {FormatSize(p.TotalBytes)}") : Tr($"Скачиваем: {FormatSize(p.DownloadedBytes)}"),
                    p.TotalBytes > 0 ? (double)p.DownloadedBytes / p.TotalBytes : null);
                if (transfer.IsActive)
                    status.Text = transfer.Text;
            });
            return await finish(await service.DownloadFileAsync(item.FileId, progress, ct));
        }, keep);
        if (transfer.IsActive)
            status.Text = Tr($"Скачиваем «{item.Name}»…");
        await transfer.Completion;
        status.Text = transfer.Text;
    }

    // ---- Closing

    /// <summary>Asks when something is still going on, then stops it: a file must not be sent after the user has closed the app.</summary>
    /// <returns>False: stay open.</returns>
    private async Task<bool> ConfirmClosingAsync()
    {
        if (_photo?.History is { IsUnsaved: true } && !await AskAsync(Tr("Закрыть TG-Media?"),
                new TextBlock { Text = Tr("Правки картинки не сохранены и пропадут."), TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                Tr("Закрыть"), dangerous: true))
            return false;
        if (_transfers.ActiveCount == 0)
            return true;
        var text = new TextBlock
        {
            Text = Tr($"Передачи ещё идут: {_transfers.ActiveCount}. Они будут отменены. Уже отправленное и сохранённое останется."),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460
        };
        if (!await AskAsync(Tr("Закрыть TG-Media?"), text, Tr("Закрыть"), dangerous: true))
            return false;
        await _transfers.CancelAllAsync(TimeSpan.FromSeconds(5));
        return true;
    }
}
