using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// The sleep timer: the music stops by itself.
public sealed partial class MainWindow
{
    private readonly DispatcherTimer _sleepClock = new();
    private DateTimeOffset? _sleepAt;
    private bool _sleepsAfterTrack;

    private bool IsSleepSet => _sleepsAfterTrack || _sleepAt is not null;

    private string SleepText => _sleepsAfterTrack ? Tr("Музыка остановится после этого трека") : Tr($"Музыка остановится в {_sleepAt?.LocalDateTime:t}");

    private string SleepShortText => _sleepsAfterTrack ? Tr("после трека") : Tr($"до {_sleepAt?.LocalDateTime:t}");

    private void SetSleep(TimeSpan? after, bool afterTrack = false)
    {
        _sleepClock.Stop();
        _sleepClock.Tick -= OnSleep;
        _sleepsAfterTrack = afterTrack;
        _sleepAt = after is { } time ? DateTimeOffset.Now + time : null;
        if (after is not null)
        {
            _sleepClock.Interval = after.Value;
            _sleepClock.Tick += OnSleep;
            _sleepClock.Start();
        }
        FitPlayerBar();
    }

    private async void OnSleep(object? sender, object e)
    {
        SetSleep(null);
        // Quietly, not with a jerk that wakes up. The track may change meanwhile, then the next one goes quiet.
        for (var left = 40; left > 0 && IsPlaying; left--)
        {
            _fade = left / 40.0;
            ApplyVolume();
            await Task.Delay(150);
        }
        _mediaPlayer?.Pause();
        _fade = 1;
        ApplyVolume();
    }

    private MenuFlyoutSubItem BuildSleepMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = Tr("Таймер сна"), Icon = new FontIcon { Glyph = "\uE708" } };
        void Add(string text, bool isOn, Action choose)
        {
            var entry = new RadioMenuFlyoutItem { Text = text, GroupName = "sleep", IsChecked = isOn };
            entry.Click += (_, _) => choose();
            menu.Items.Add(entry);
        }
        Add(Tr("Выключен"), !IsSleepSet, () => SetSleep(null));
        foreach (var minutes in new[] { 15, 30, 60 })
            Add(Tr($"Через {minutes} мин"), false, () => SetSleep(TimeSpan.FromMinutes(minutes)));
        Add(Tr("После этого трека"), _sleepsAfterTrack, () => SetSleep(null, afterTrack: true));
        if (_sleepAt is not null)
            Add(SleepText, true, () => { });
        return menu;
    }
}
