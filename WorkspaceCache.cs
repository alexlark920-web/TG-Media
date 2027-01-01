using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TExplorer;

// Deleting downloaded files by itself: every few days or when they take too much room.
public sealed partial class MainWindow
{
    private static readonly TimeSpan CacheCheckEvery = TimeSpan.FromMinutes(5);

    private readonly DispatcherTimer _cacheClock = new() { Interval = TimeSpan.FromSeconds(30) };
    private int _cacheDays;
    private int _cacheLimit;
    private DateTimeOffset _cacheCleanedAt = DateTimeOffset.Now;
    private DateTimeOffset _cacheCheckedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _limitCleanedAt = DateTimeOffset.MinValue;
    private bool _isCleaningCache;
    private Action? _onCacheCleaned;

    private void StartCacheClock(ViewPreferences saved)
    {
        _cacheDays = CacheCleaning.Known(saved.CacheDays, CacheCleaning.Days);
        _cacheLimit = CacheCleaning.Known(saved.CacheLimitGb, CacheCleaning.Limits);
        // A date from the future (the clock was changed) would put the cleaning off for good.
        if (saved.CacheCleanedAt is { } last && last <= DateTimeOffset.Now)
            _cacheCleanedAt = last;
        _cacheClock.Tick += (_, _) => _ = CleanCacheIfNeededAsync();
        _cacheClock.Start();
    }

    // A file that is open or on its way must not disappear. The next tick tries again.
    private bool IsCacheInUse => _transfers.ActiveCount > 0 || _mediaPlayer is not null || _quickLookOverlay is not null;

    private async Task CleanCacheIfNeededAsync()
    {
        var now = DateTimeOffset.Now;
        if (_isCleaningCache || _isClosing || _isSigningOut || IsCacheInUse || (_cacheDays == 0 && _cacheLimit == 0) ||
            now - _cacheCheckedAt < CacheCheckEvery || _telegramService is not { IsReady: true } service)
            return;

        _isCleaningCache = true;
        try
        {
            var isDue = CacheCleaning.IsDue(_cacheDays, _cacheCleanedAt, now);
            // Thumbnails stay and count too. If they alone are over the limit, cleaning every five minutes would not help.
            if (!isDue && _cacheLimit > 0 && now - _limitCleanedAt >= TimeSpan.FromHours(1) &&
                CacheCleaning.IsOverLimit(_cacheLimit, await service.GetDownloadedSizeAsync()))
            {
                isDue = true;
                _limitCleanedAt = now;
            }
            _cacheCheckedAt = now;
            if (!isDue || IsCacheInUse || _isClosing || _isSigningOut)
                return;
            await service.OptimizeStorageAsync();
            OnCacheCleaned();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            _cacheCheckedAt = now; // Not worth a message: it is tried again later.
        }
        finally
        {
            _isCleaningCache = false;
        }
    }

    private void OnCacheCleaned()
    {
        _thumbFilePathCache.Clear();
        _cacheCleanedAt = DateTimeOffset.Now;
        SavePreferences();
        _onCacheCleaned?.Invoke();
    }

    private FrameworkElement BuildCacheRules()
    {
        var note = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };
        void Explain()
        {
            var text = Tr($"Очистка начнётся, когда файлы займут больше {_cacheLimit} ГБ.");
            if (_cacheDays == 0 && _cacheLimit == 0)
                text = Tr("Файлы удаляются только кнопкой выше.");
            else if (_cacheDays > 0)
                text = Tr($"Следующая очистка: {_cacheCleanedAt.LocalDateTime.AddDays(_cacheDays):dd.MM.yyyy HH:mm}{(_cacheLimit > 0 ? Tr(" или раньше, если файлов станет слишком много") : "")}.");
            note.Text = text + (_cacheDays == 0 && _cacheLimit == 0 ? "" : Tr(" Удаляются все скачанные файлы, пока приложение открыто. Если вы что-то смотрите, слушаете или передаёте, очистка подождёт."));
        }

        ComboBox Choice(string header, IEnumerable<string> names, int selected, Action<int> choose)
        {
            var box = new ComboBox { Header = header, Width = 240 };
            foreach (var name in names)
                box.Items.Add(name);
            box.SelectedIndex = selected;
            box.SelectionChanged += (_, _) =>
            {
                choose(box.SelectedIndex);
                SavePreferences();
                Explain();
            };
            return box;
        }

        var days = Choice(Tr("Очищать автоматически"), CacheCleaning.Days.Select(CacheCleaning.NameOfDays),
            CacheCleaning.Days.ToList().IndexOf(_cacheDays), index =>
            {
                // The days count from the choice, so that choosing never deletes anything at once.
                _cacheDays = CacheCleaning.Days[index];
                _cacheCleanedAt = DateTimeOffset.Now;
            });
        var limit = Choice(Tr("Очищать, когда занято больше"), CacheCleaning.Limits.Select(gb => gb == 0 ? Tr("Без ограничения") : Tr($"{gb} ГБ")),
            CacheCleaning.Limits.ToList().IndexOf(_cacheLimit), index =>
            {
                _cacheLimit = CacheCleaning.Limits[index];
                _limitCleanedAt = DateTimeOffset.MinValue;
                _cacheCheckedAt = DateTimeOffset.Now; // Leaves five minutes to change one's mind.
            });
        Explain();
        _onCacheCleaned = () =>
        {
            Explain();
            if (_showingSettings)
                _ = RefreshCacheStatsUiAsync(clean: false);
        };
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { days, limit } };
        FitInCard(choices, room => choices.Orientation = room < 494 ? Orientation.Vertical : Orientation.Horizontal);
        return new StackPanel { Spacing = 10, Children = { choices, note } };
    }
}
