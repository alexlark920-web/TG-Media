using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TExplorer;

/// <param name="IsShown">Music is in the player. Windows cannot remove the buttons, only hide them.</param>
internal readonly record struct TaskbarPlayerState(bool IsShown, bool IsPlaying, bool CanGoBack, bool CanGoOn);

/// <summary>Previous, play and next under the preview of the window in the taskbar.</summary>
internal sealed partial class TaskbarButtons : IDisposable
{
    private const int PreviousId = 1, PlayId = 2, NextId = 3;
    private const uint WmCommand = 0x0111, ThumbButtonClicked = 0x1800;

    private readonly nint _window;
    private readonly Action<int> _skip;
    private readonly Action _togglePlay;
    private readonly SubclassProc _onMessage; // Windows holds only the address, so the delegate has to live as long as the window.
    private readonly uint _taskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
    private readonly Dictionary<string, nint> _icons = [];
    private ITaskbarList3? _taskbar;
    private (uint Dpi, bool IsLight) _look;
    private TaskbarPlayerState _state;
    private bool _isAdded;

    public TaskbarButtons(nint window, Action<int> skip, Action togglePlay)
    {
        (_window, _skip, _togglePlay, _onMessage) = (window, skip, togglePlay, OnMessage);
        SetWindowSubclass(window, _onMessage, 1, 0);
    }

    public void Update(TaskbarPlayerState state)
    {
        var look = (GetDpiForWindow(_window), IsTaskbarLight());
        if (state == _state && look == _look || !state.IsShown && !_isAdded)
            return;
        _state = state;
        var old = look == _look ? [] : _icons.Values.ToList();
        if (old.Count > 0)
            _icons.Clear();
        _look = look;
        Send();
        old.ForEach(icon => DestroyIcon(icon)); // Only after the taskbar has got the new ones.
    }

    /// <summary>The colors of Windows have changed.</summary>
    public void Refresh() => Update(_state);

    public void Dispose()
    {
        RemoveWindowSubclass(_window, _onMessage, 1);
        foreach (var icon in _icons.Values)
            DestroyIcon(icon);
        _icons.Clear();
    }

    private void Send()
    {
        try
        {
            if (_taskbar is null)
            {
                _taskbar = (ITaskbarList3)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!)!;
                _taskbar.HrInit();
            }
            ThumbButton[] buttons =
            [
                Button(PreviousId, "\uE892", Tr("Предыдущий трек"), _state.CanGoBack),
                Button(PlayId, _state.IsPlaying ? "\uE769" : "\uE768", _state.IsPlaying ? Tr("Пауза") : Tr("Играть"), true),
                Button(NextId, "\uE893", Tr("Следующий трек"), _state.CanGoOn)
            ];
            if (_isAdded)
                _taskbar.ThumbBarUpdateButtons(_window, (uint)buttons.Length, buttons);
            else
                _isAdded = _taskbar.ThumbBarAddButtons(_window, (uint)buttons.Length, buttons) >= 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            // Without Explorer there is no taskbar. The player itself does not need it.
        }
    }

    private ThumbButton Button(uint id, string glyph, string name, bool isEnabled)
    {
        const uint hasIcon = 2, hasTip = 4, hasFlags = 8, disabled = 1, hidden = 8;
        if (!_icons.TryGetValue(glyph, out var icon))
            _icons[glyph] = icon = CreateGlyphIcon(glyph, GetSystemMetricsForDpi(49, _look.Dpi), _look.IsLight); // 49: a small icon.
        return new ThumbButton
        {
            Mask = hasIcon | hasTip | hasFlags,
            Id = id,
            Icon = icon,
            Tip = name,
            Flags = !_state.IsShown ? hidden : isEnabled ? 0 : disabled
        };
    }

    private nint OnMessage(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == _taskbarButtonCreated)
        {
            // The button is new, for example after a restart of Explorer, and knows nothing of what it was told before.
            _isAdded = false;
            _taskbar = null;
            if (_state.IsShown)
                Send();
        }
        else if (message == WmCommand && ((uint)wParam >> 16 & 0xFFFF) == ThumbButtonClicked)
        {
            switch ((int)wParam & 0xFFFF)
            {
                case PreviousId: _skip(-1); return 0;
                case PlayId: _togglePlay(); return 0;
                case NextId: _skip(1); return 0;
            }
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private static bool IsTaskbarLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;

    // ---- Icons

    /// <summary>One sign of the icon font, white or black on nothing, as pixels from top to bottom.</summary>
    internal static uint[] DrawGlyph(string glyph, int size, bool isDark)
    {
        var info = new BitmapInfo { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        var dc = CreateCompatibleDC(0);
        var bitmap = CreateDIBSection(dc, ref info, 0, out var bits, 0, 0);
        const int antialiased = 4, center = 1, middle = 4, singleLine = 0x20, noClip = 0x100;
        // GDI takes another font by itself if there is no such one: Windows 10 has only the second.
        var family = Environment.OSVersion.Version.Build >= 22000 ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        var font = CreateFont(-size, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, antialiased, 0, family);
        try
        {
            SelectObject(dc, bitmap);
            SelectObject(dc, font);
            SetBkMode(dc, 1);
            SetTextColor(dc, 0xFFFFFF);
            var area = new Rect { Right = size, Bottom = size };
            DrawText(dc, glyph, glyph.Length, ref area, center | middle | singleLine | noClip);
            GdiFlush();
            var pixels = new int[size * size];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            // White on black: how bright a pixel is tells how much of it the sign covers.
            return pixels.Select(p => ((uint)p & 0xFF) << 24 | (isDark ? 0u : 0xFFFFFFu)).ToArray();
        }
        finally
        {
            DeleteDC(dc);
            DeleteObject(bitmap);
            DeleteObject(font);
        }
    }

    private static nint CreateGlyphIcon(string glyph, int size, bool isDark)
    {
        var pixels = DrawGlyph(glyph, size, isDark);
        var info = new BitmapInfo { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        var color = CreateDIBSection(0, ref info, 0, out var bits, 0, 0);
        Marshal.Copy(pixels.Select(p => (int)p).ToArray(), 0, bits, pixels.Length);
        var mask = CreateBitmap(size, size, 1, 1, new byte[(size + 15) / 16 * 2 * size]);
        var icon = new IconInfo { IsIcon = true, Mask = mask, Color = color };
        var created = CreateIconIndirect(ref icon);
        DeleteObject(color);
        DeleteObject(mask);
        return created;
    }

    // ---- Windows

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ThumbButton
    {
        public uint Mask, Id, Bitmap;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Tip;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, XPerMeter, YPerMeter, ColorsUsed, ColorsImportant, FirstColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public int HotspotX, HotspotY;
        public nint Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    // Only the last two are called, but the order of the methods is the interface itself.
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(nint window);
        void DeleteTab(nint window);
        void ActivateTab(nint window);
        void SetActiveAlt(nint window);
        void MarkFullscreenWindow(nint window, int isFullscreen);
        void SetProgressValue(nint window, ulong completed, ulong total);
        void SetProgressState(nint window, int state);
        void RegisterTab(nint tab, nint window);
        void UnregisterTab(nint tab);
        void SetTabOrder(nint tab, nint before);
        void SetTabActive(nint tab, nint window, uint reserved);
        [PreserveSig] int ThumbBarAddButtons(nint window, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ThumbButton[] buttons);
        [PreserveSig] int ThumbBarUpdateButtons(nint window, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ThumbButton[] buttons);
    }

    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern nint CreateIconIndirect(ref IconInfo icon);
    [DllImport("user32.dll", EntryPoint = "DrawTextW", CharSet = CharSet.Unicode)] private static extern int DrawText(nint dc, string text, int length, ref Rect area, uint format);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint CreateBitmap(int width, int height, uint planes, uint bitCount, byte[] bits);
    [DllImport("gdi32.dll", EntryPoint = "CreateFontW", CharSet = CharSet.Unicode)]
    private static extern nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint precision, uint clip, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
