using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TExplorer;

/// <summary>
/// One program for one data folder: TDLib locks its database, and the window may be hidden while the music plays.
/// A second start shows the window of the first and ends.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _show;
    private readonly RegisteredWaitHandle _wait;

    private SingleInstance(EventWaitHandle show, Action onShow)
    {
        _show = show;
        _wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <param name="onShow">Called on a thread of the pool when the program is started again.</param>
    /// <returns>Null when the program is running already and has been told to show itself.</returns>
    public static SingleInstance? TryStart(string dataDirectory, Action onShow)
    {
        var folder = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDirectory).ToUpperInvariant())))[..16];
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\TG-Media-{folder}", out var isFirst);
        if (isFirst)
            return new SingleInstance(show, onShow);
        AllowSetForegroundWindow(-1); // Only the program the user has just started may let another one come to the front.
        show.Set();
        show.Dispose();
        return null;
    }

    /// <summary>From now on a new start is a start of its own.</summary>
    public void Dispose()
    {
        _wait.Unregister(null);
        _show.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
