using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace TExplorer;

/// <summary>
/// Puts files on the clipboard as CF_HDROP, the format every Windows program understands. The WinRT clipboard
/// is not used: after Flush it left the clipboard empty, and without it the files vanish when the app closes.
/// </summary>
internal static class FileClipboard
{
    private const uint FileDropFormat = 15;
    private const uint Movable = 0x0002;

    /// <summary>A DROPFILES header followed by the paths, each ending with a zero, and one more zero.</summary>
    public static byte[] BuildDropList(IReadOnlyList<string> paths)
    {
        const int headerSize = 20;
        var names = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + '\0')) + '\0');
        var data = new byte[headerSize + names.Length];
        BitConverter.TryWriteBytes(data.AsSpan(0), headerSize);
        BitConverter.TryWriteBytes(data.AsSpan(16), 1); // Unicode paths
        names.CopyTo(data, headerSize);
        return data;
    }

    public static async Task SetFilesAsync(IReadOnlyList<string> paths, nint window)
    {
        // Another program may hold the clipboard for a moment.
        for (var attempt = 1; !OpenClipboard(window); attempt++)
        {
            if (attempt == 10)
                throw new IOException(Tr("буфер обмена занят другой программой, повторите."));
            await Task.Delay(50);
        }

        try
        {
            var data = BuildDropList(paths);
            var memory = GlobalAlloc(Movable, (nuint)data.Length);
            if (memory == 0)
                throw new Win32Exception();
            Marshal.Copy(data, 0, GlobalLock(memory), data.Length);
            GlobalUnlock(memory);
            if (!EmptyClipboard() || SetClipboardData(FileDropFormat, memory) == 0)
            {
                GlobalFree(memory);
                throw new IOException(Tr("Windows не приняла файлы в буфер обмена."));
            }
            // From here the memory belongs to Windows.
        }
        finally
        {
            CloseClipboard();
        }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
