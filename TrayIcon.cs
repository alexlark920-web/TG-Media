using System.Runtime.InteropServices;

namespace TExplorer;

/// <summary>The icon next to the clock. It is there only while the window is hidden and the music goes on.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint WmTray = 0x8000 + 21, WmNull = 0, WmContextMenu = 0x7B, Select = 0x400, KeySelect = 0x401;

    private readonly nint _window;
    private readonly Action _open;
    private readonly Func<IReadOnlyList<(string Text, Action Action)?>> _menu;
    private readonly SubclassProc _onMessage; // Windows keeps only a pointer to it.
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly nint _icon;
    private string _tip;

    /// <param name="menu">The lines of the menu, null for a separator. The first line is what a click on the icon does.</param>
    public TrayIcon(nint window, string iconPath, string tip, Action open, Func<IReadOnlyList<(string Text, Action Action)?>> menu)
    {
        const uint icon = 1, fromFile = 0x10;
        (_window, _tip, _open, _menu, _onMessage) = (window, tip, open, menu, OnMessage);
        var size = GetSystemMetricsForDpi(49, GetDpiForWindow(window)); // 49: a small icon.
        _icon = LoadImage(0, iconPath, icon, size, size, fromFile);
        SetWindowSubclass(window, _onMessage, 2, 0);
        Add();
    }

    public string Tip
    {
        set
        {
            if (value == _tip)
                return;
            _tip = value;
            Send(1);
        }
    }

    public void Dispose()
    {
        Send(2);
        RemoveWindowSubclass(_window, _onMessage, 2);
        DestroyIcon(_icon);
    }

    private void Add()
    {
        Send(0);
        Send(4); // The version of the messages.
    }

    private void Send(uint what)
    {
        const uint hasMessage = 1, hasIcon = 2, hasTip = 4, showTip = 0x80;
        var data = new IconData
        {
            Size = Marshal.SizeOf<IconData>(),
            Window = _window,
            Id = 1,
            Flags = hasMessage | hasIcon | hasTip | showTip,
            Message = WmTray,
            Icon = _icon,
            Tip = _tip.Length > 127 ? _tip[..126] + "…" : _tip,
            Info = "",
            InfoTitle = "",
            Version = 4
        };
        ShellNotifyIcon(what, ref data);
    }

    private nint OnMessage(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == _taskbarCreated)
            Add(); // Explorer has been restarted and knows nothing of the icon.
        else if (message == WmTray)
        {
            switch ((uint)lParam & 0xFFFF)
            {
                case Select or KeySelect: _open(); break;
                case WmContextMenu: ShowMenu((short)(wParam & 0xFFFF), (short)(wParam >> 16 & 0xFFFF)); break;
            }
            return 0;
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        const uint separator = 0x800, returnCommand = 0x100, rightButton = 2;
        var lines = _menu();
        var menu = CreatePopupMenu();
        for (var i = 0; i < lines.Count; i++)
            AppendMenu(menu, lines[i] is null ? separator : 0, (nuint)(i + 1), lines[i]?.Text);
        SetMenuDefaultItem(menu, 1, 0);
        SetForegroundWindow(_window); // Otherwise a click elsewhere does not close the menu.
        var chosen = TrackPopupMenuEx(menu, returnCommand | rightButton, x, y, _window, 0);
        PostMessage(_window, WmNull, 0, 0);
        DestroyMenu(menu);
        if (chosen > 0)
            lines[chosen - 1]?.Action();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)] private static extern bool ShellNotifyIcon(uint what, ref IconData data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)] private static extern nint LoadImage(nint module, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
