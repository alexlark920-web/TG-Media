namespace TExplorer;

/// <summary>Covers from outside Telegram: off until the user switches them on in the settings.</summary>
public sealed partial class MainWindow
{
    private bool _findsCovers;
    private OnlineCovers? _onlineCovers;

    private void StartOnlineCovers(ViewPreferences saved)
    {
        _findsCovers = saved.FindsCovers;
        var folder = Path.Combine(_vm.DataDirectory, "covers");
#if DEBUG
        // Checks must not send made-up songs to the real sites: they name a local address.
        if (Environment.GetEnvironmentVariable("TEXPLORER_COVERS_FEED") is { } feed)
            _onlineCovers = new OnlineCovers(folder, feed, feed);
        else if (Environment.GetEnvironmentVariable("TEXPLORER_DEMO") != "1")
            _onlineCovers = new OnlineCovers(folder);
#else
        _onlineCovers = new OnlineCovers(folder);
#endif
    }

    private Task<string?> FindOnlineCoverAsync(TelegramMediaItem item, CancellationToken ct)
    {
        var (title, performer) = ChatModes.TrackText(item.Name, item.PerformerOrTitle);
        return _findsCovers && _onlineCovers is not null ? _onlineCovers.FindAsync(performer, title, ct) : Task.FromResult<string?>(null);
    }

    private string? KnownOnlineCover(TelegramMediaItem item)
    {
        var (title, performer) = ChatModes.TrackText(item.Name, item.PerformerOrTitle);
        return _findsCovers ? _onlineCovers?.Known(performer, title) : null;
    }
}
