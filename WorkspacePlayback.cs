namespace TExplorer;

// The player goes on after a restart: the track, the place in it and what was to come.
public sealed partial class MainWindow
{
    private const int SavedBefore = 20, SavedAfter = 150; // The rest of a chat is loaded again when it is needed.

    private DateTimeOffset _playbackSavedAt;
    private bool _isPlaybackRestored;

    private string PlaybackPath => Path.Combine(_vm.DataDirectory, "playback.json");

    private void SavePlayback()
    {
        // In a viewer the queue may still hold the music that a video has stopped.
        if (_queue.Current is null || _resumeAt is null && (_mediaPlayer is null || _activeMediaItem?.Key != _queue.Current.Key))
            return;
        static SavedTrack Saved(TelegramMediaItem item) => item.ChatId == 0 ? new(0, 0, SongOf(item)) : new(item.ChatId, item.MessageId);
        _playbackSavedAt = DateTimeOffset.Now;
        var (tracks, index) = _queue.Around(SavedBefore, SavedAfter);
        new SavedPlayback(_queueSource, tracks.Select(Saved).ToList(), index, (_mediaPlayer?.PlaybackSession.Position ?? _resumeAt ?? TimeSpan.Zero).TotalSeconds,
            _queue.Shuffle, _queue.Repeat, _queueTail, _queue.Wanted.Select(Saved).ToList()).Save(PlaybackPath);
    }

    /// <summary>Shows the last track in the player. Nothing is downloaded or played until the user asks for it.</summary>
    private async Task RestorePlaybackAsync()
    {
        if (_isPlaybackRestored || _telegramService is not { IsReady: true } service)
            return;
        _isPlaybackRestored = true;
        if (SavedPlayback.Load(PlaybackPath) is not { } saved)
            return;
        try
        {
            var found = new Dictionary<(long, long), TelegramMediaItem>();
            foreach (var (chatId, messages) in saved.Requests())
            {
                foreach (var item in OfflineItems(chatId, 0, MediaFilterKind.Audio, "").Where(i => messages.Contains(i.MessageId)))
                    found[(chatId, item.MessageId)] = item;
                var request = service.GetFilesAsync(chatId, messages, _workspaceLifetime.Token);
                if (service.IsOffline || !await service.AnswersAsync(request, _workspaceLifetime.Token))
                    continue; // What is kept on this PC plays without a connection too.
                foreach (var item in await request)
                    found[(chatId, item.MessageId)] = WithLocalCopy(item);
            }
            if (saved.Tracks.Concat(saved.Wanted ?? []).Any(t => t.ChatId == 0))
                await LoadMyAudioAsync();
            var mine = (_myTracks ?? []).GroupBy(SongOf).ToDictionary(g => g.Key, g => g.First());
            TelegramMediaItem? Find(SavedTrack track) => track.ChatId == 0 ? mine.GetValueOrDefault(track.Song) : found.GetValueOrDefault((track.ChatId, track.MessageId));

            if (service != _telegramService || _isClosing || _queue.Current is not null || _quickLookOverlay is not null)
                return; // Something has been opened meanwhile.
            var (tracks, index, seconds) = saved.Rebuild(Find);
            if (tracks.Count == 0)
                return;
            _queue.Restore(tracks, index, saved.Shuffle, (saved.Wanted ?? []).Select(Find).OfType<TelegramMediaItem>());
            _queue.Repeat = saved.Repeat;
            _queueSource = saved.Source;
            _queueTail = saved.Tail;
            _resumeKey = _queue.Current!.Key;
            _resumeAt = TimeSpan.FromSeconds(seconds);
            ShowPlayerBar(_queue.Current!);
            _onTrackChanged?.Invoke();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            // The player stays empty, as after a first start.
        }
    }
}
