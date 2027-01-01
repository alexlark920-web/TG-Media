using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// Music without the window: it hides to an icon next to the clock.
public sealed partial class MainWindow
{
    private bool _playsInBackground;
    private TrayIcon? _tray;

    /// <summary>Closed, the program is not running for a new start any more.</summary>
    internal SingleInstance? Instance { get; set; }

    /// <returns>False when there is no reason to stay: the program closes as usual.</returns>
    private bool HideToTray()
    {
        if (!_playsInBackground || !IsMusicOn || !IsPlaying)
            return false;
        _tray ??= new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), Path.Combine(AppContext.BaseDirectory, "assets", "app.ico"), TrayTip(), ShowFromAnywhere, () =>
        [
            (Tr("Открыть TG-Media"), ShowFromAnywhere),
            null,
            (IsPlaying ? Tr("Пауза") : Tr("Играть"), TogglePlay),
            (Tr("Следующий трек"), () => SkipTrack(1)),
            null,
            (Tr("Закрыть программу"), () =>
            {
                if (_transfers.ActiveCount > 0)
                    ShowFromAnywhere(); // There is a question to answer.
                RequestClose();
            })
        ]);
        AppWindow.Hide();
        return true;
    }

    private string TrayTip() => _queue.Current is { } item && ChatModes.ShownTrack(item.Name, item.PerformerOrTitle) is var (title, performer)
        ? performer.Length > 0 ? $"{title}\n{performer}" : title
        : "TG-Media";

    private void RemoveTray()
    {
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>Brings the window back: hidden, minimized or behind others.</summary>
    internal void ShowFromAnywhere()
    {
        if (_isClosing)
            return;
        RemoveTray();
        CloseMiniPlayer();
        AppWindow.Show();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private Border BuildMusicCard()
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = Tr("Музыка"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        void Add(string title, string note, bool isOn, Action<bool> set)
        {
            var toggle = new ToggleSwitch { Header = title, IsOn = isOn, OnContent = Tr("Да"), OffContent = Tr("Нет") };
            if (panel.Children.Count > 1)
                toggle.Margin = new Thickness(0, 8, 0, 0); // Further from the note above than from its own.
            AutomationProperties.SetName(toggle, title);
            toggle.Toggled += (_, _) =>
            {
                set(toggle.IsOn);
                SavePreferences();
            };
            panel.Children.Add(toggle);
            panel.Children.Add(new TextBlock { Text = note, FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap });
        }
        Add(Tr("Играть при закрытом окне"), Tr("Если закрыть окно, пока играет музыка, программа останется значком у часов. Без музыки она закроется как обычно."), _playsInBackground, isOn => _playsInBackground = isOn);
        Add(Tr("Ровная громкость"), Tr("Треки из разных каналов звучат одинаково громко: слишком громкие становятся тише. Для этого следующий трек скачивается заранее."), _levelsVolume, isOn =>
        {
            _levelsVolume = isOn;
            ApplyVolume();
            if (isOn && _activeMediaItem is { IsDownloaded: true, LocalPath: { Length: > 0 } path } item && IsAudioItem(item))
                _ = OnTrackLoadedAsync(item, path);
        });
        Add(Tr("Искать обложки в интернете"), Tr("Если у трека нет обложки ни в файле, ни в Telegram, большой плеер ищет её на сайтах MusicBrainz и Cover Art Archive. Они получают исполнителя, название трека и ваш IP-адрес. Найденные обложки хранятся на этом компьютере."), _findsCovers, isOn => _findsCovers = isOn);
        var card = Card();
        card.Child = panel;
        return card;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
