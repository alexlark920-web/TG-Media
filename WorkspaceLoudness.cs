namespace TExplorer;

// Tracks from different channels sound equally loud: each is measured once it is on this PC, the next one in advance.
public sealed partial class MainWindow
{
    private const long LargestAhead = 60L << 20; // A mix of several hours is not fetched before anybody wants it.

    private readonly HashSet<string> _measuring = [];
    private LoudnessMemory? _loudness;
    private bool _levelsVolume = true;
    private double _trackLoudness = LevelVolume.Typical; // Of the current track; moves smoothly when it becomes known.
    private double _fade = 1; // Below 1 while the sleep timer lets the music go quiet.
    private int _glide;

    private double PlayerVolume => (_levelsVolume ? LevelVolume.For(_volume, _trackLoudness) : _volume) * _fade;

    private LoudnessMemory Loudness => _loudness ??= new LoudnessMemory(Path.Combine(_vm.DataDirectory, "loudness.json"));

    private static string LoudnessKey(TelegramMediaItem item) => item.ChatId == 0 ? SongOf(item) : $"{item.ChatId}/{item.MessageId}";

    private void StartTrackVolume(TelegramMediaItem item)
    {
        _glide++;
        _trackLoudness = Loudness.Find(LoudnessKey(item)) ?? LevelVolume.Typical;
    }

    private void ApplyVolume()
    {
        if (_mediaPlayer is not null && _activeMediaItem is { } item && IsAudioItem(item))
            _mediaPlayer.Volume = PlayerVolume;
    }

    /// <summary>The file of this track is complete on this PC.</summary>
    private async Task OnTrackLoadedAsync(TelegramMediaItem item, string path)
    {
        _trackFile = (item.Key, path);
        if (_activeMediaItem?.Key == item.Key)
            _onTrackFile?.Invoke(path);
        if (!_levelsVolume)
            return;
        var key = LoudnessKey(item);
        if (Loudness.Find(key) is null)
        {
            if (!_measuring.Add(key))
                return;
            try
            {
                var ct = _workspaceLifetime.Token;
                if (await Task.Run(() => AudioFile.Measure(path, ct), ct) is { } loudness)
                    Loudness.Add(key, loudness);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            // A track that cannot be measured stays in the list: another try would end the same way.
            if (Loudness.Find(key) is not null)
                _measuring.Remove(key);
        }
        if (_isClosing || _activeMediaItem?.Key != item.Key)
            return;
        if (Loudness.Find(key) is { } known)
            await GlideToAsync(known);
        await PrepareNextTrackAsync();
    }

    private async Task GlideToAsync(double loudness)
    {
        var mine = ++_glide;
        var from = _trackLoudness;
        for (var step = 1; step <= 20 && mine == _glide; step++)
        {
            _trackLoudness = from + (loudness - from) * step / 20;
            ApplyVolume();
            await Task.Delay(60);
        }
    }

    private async Task PrepareNextTrackAsync()
    {
        if (!_queue.NextTrack.Exists || _queue.NextTrack.Track is not { } next || Loudness.Find(LoudnessKey(next)) is not null ||
            !next.IsPlayable || next.Size > LargestAhead || _telegramService is not { IsOffline: false } service)
            return;
        try
        {
            // Not cancelled when the user goes on to this track: the player is already reading the same file then.
            await OnTrackLoadedAsync(next, next is { IsDownloaded: true, LocalPath.Length: > 0 } ? next.LocalPath : await service.DownloadFileAsync(next.FileId, null, _workspaceLifetime.Token, priority: 4));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            // It will be measured while it plays.
        }
    }
}
