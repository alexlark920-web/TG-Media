using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// New versions of the app. It looks for them by itself, but downloads and installs only when asked to.
public sealed partial class MainWindow
{
    private static readonly TimeSpan UpdateCheckEvery = TimeSpan.FromHours(12);

    private readonly DispatcherTimer _updateClock = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Button _updateButton = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36, CornerRadius = new CornerRadius(18), Visibility = Visibility.Collapsed };
    private AppUpdates _updates = null!;
    private AppRelease? _release;
    private string? _readySetup;
    private string? _setupToRun;
    private bool _checksUpdates = true;
    private bool _isCheckingUpdate;
    private bool _isLoadingUpdate;
    private string _updateStatus = "";
    private Action? _onUpdateChanged;

    private void StartUpdates(ViewPreferences saved)
    {
        _checksUpdates = saved.ChecksUpdates;
        var folder = Path.Combine(_vm.DataDirectory, "updates");
#if DEBUG
        var feed = Environment.GetEnvironmentVariable("TEXPLORER_UPDATE_FEED"); // A local address for checks.
        _updates = feed is null ? new AppUpdates(folder) : new AppUpdates(folder, feed, "http://127.0.0.1");
#else
        _updates = new AppUpdates(folder);
#endif
        _updates.CleanUp();
        _updateButton.Click += (_, _) => _ = UpdateAppAsync();
        _updateClock.Tick += (_, _) =>
        {
            _updateClock.Interval = UpdateCheckEvery;
            if (_checksUpdates)
                _ = CheckUpdatesAsync(byHand: false);
        };
#if DEBUG
        if (feed is null)
            return; // Checks of other things must not ask GitHub. The user's choice stays as it is.
#endif
        _updateClock.Start();
    }

    private async Task CheckUpdatesAsync(bool byHand)
    {
        if (_isCheckingUpdate || _isLoadingUpdate || _readySetup is not null)
            return;
        _isCheckingUpdate = true;
        if (byHand)
            _updateStatus = Tr("Проверяем…");
        ShowUpdateState();
        try
        {
            _release = await _updates.FindAsync(AppUpdates.Current, _workspaceLifetime.Token);
            _updateStatus = _release is null ? Tr("У вас последняя версия.") : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            if (byHand)
                _updateStatus = Tr("Не удалось проверить. Посмотрите, есть ли интернет, и попробуйте позже.");
        }
        finally
        {
            _isCheckingUpdate = false;
            if (!_isClosing)
                ShowUpdateState();
        }
    }

    /// <summary>First click downloads, the second one closes the app and lets the installer replace it.</summary>
    private async Task UpdateAppAsync()
    {
        if (_release is not { } release || _isLoadingUpdate)
            return;
        if (_readySetup is { } ready)
        {
            if (!await AppUpdates.IsGenuineAsync(ready, release, _workspaceLifetime.Token))
            {
                _readySetup = null;
                _updateStatus = Tr("Файл обновления пропал. Скачайте его ещё раз.");
                ShowUpdateState();
                return;
            }
            _setupToRun = ready;
            RequestClose();
            return;
        }

        _isLoadingUpdate = true;
        ShowUpdateState();
        _transfers.Add(TransferKind.Download, Tr($"Обновление до {release.Version}"), async (transfer, ct) =>
        {
            try
            {
                _readySetup = await _updates.DownloadAsync(release, done => DispatcherQueue.TryEnqueue(() =>
                    transfer.Report(Tr($"Скачиваем обновление: {FormatSize(done)} из {FormatSize(release.Size)}"), (double)done / release.Size)), ct);
                _updateStatus = Tr("Обновление скачано. Программа закроется и сразу откроется новой.");
                return new TransferResult(Tr("Обновление скачано, осталось перезапустить."));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException)
            {
                _updateStatus = ex is InvalidDataException or TimeoutException ? ex.Message : Tr("Не удалось скачать обновление. Попробуйте позже.");
                return new TransferResult(_updateStatus, HasProblem: true);
            }
            finally
            {
                _isLoadingUpdate = false;
                ShowUpdateState();
            }
        }, keep: false);
    }

    /// <summary>After the window has closed everything. A copy that was not installed gets the installer's own first page.</summary>
    private void RunSetup()
    {
        if (_setupToRun is not { } setup)
            return;
        var folder = AppContext.BaseDirectory.TrimEnd('\\');
        var isInstalled = File.Exists(Path.Combine(folder, "installed-files.txt"));
        try
        {
            Process.Start(new ProcessStartInfo(setup, isInstalled ? $"/update /wait:{Environment.ProcessId} \"/dir:{folder}\"" : "") { UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Blocked by Windows or an antivirus: the installed version stays as it is.
        }
    }

    private void ShowUpdateState()
    {
        _updateButton.Visibility = _release is null ? Visibility.Collapsed : Visibility.Visible;
        _updateButton.IsEnabled = !_isLoadingUpdate;
        var text = UpdateActionText();
        _updateButton.Content = text;
        AutomationProperties.SetName(_updateButton, text);
        _onUpdateChanged?.Invoke();
    }

    private string UpdateActionText() => _readySetup is not null ? Tr("Перезапустить и обновить")
        : _isLoadingUpdate ? Tr("Скачиваем обновление…")
        : Tr($"Обновить до {_release?.Version}");

    private void FillUpdateCard(StackPanel panel, Func<string, TextBlock> note)
    {
        var status = note("");
        var notes = note("");
        var action = new Button { Style = AccentButtonStyle, Padding = new Thickness(14, 8, 14, 8) };
        action.Click += (_, _) => _ = UpdateAppAsync();
        var check = new Button { Content = Tr("Проверить сейчас"), Padding = new Thickness(14, 8, 14, 8) };
        check.Click += (_, _) => _ = CheckUpdatesAsync(byHand: true);
        var auto = new ToggleSwitch { Header = Tr("Сообщать о новых версиях"), IsOn = _checksUpdates, OnContent = Tr("Да"), OffContent = Tr("Нет") };
        auto.Toggled += (_, _) =>
        {
            _checksUpdates = auto.IsOn;
            SavePreferences();
        };

        _onUpdateChanged = () =>
        {
            status.Text = Tr($"Версия {AppUpdates.Current}. ") + (_release is null ? _updateStatus : _updateStatus.Length > 0 ? _updateStatus : Tr($"Вышла версия {_release.Version}, {FormatSize(_release.Size)}."));
            notes.Text = _release?.Notes ?? "";
            notes.Visibility = notes.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            action.Visibility = _release is null ? Visibility.Collapsed : Visibility.Visible;
            action.IsEnabled = !_isLoadingUpdate;
            action.Content = UpdateActionText();
            check.IsEnabled = !_isCheckingUpdate;
            check.Visibility = _release is null ? Visibility.Visible : Visibility.Collapsed;
        };
        _onUpdateChanged();
        foreach (var part in new UIElement[] { status, notes, action, check, auto })
            panel.Children.Add(part);
    }
}
