namespace TExplorer;

/// <summary>
/// A colour theme. It works in both light and dark mode: the surfaces get a tint of the accent, the text stays neutral.
/// Colours are 0xRRGGBB.
/// </summary>
/// <param name="Light">Accent in light mode: white text is readable on it.</param>
/// <param name="Dark">Accent in dark mode: black text is readable on it.</param>
internal sealed record ColorTheme(string Id, string Name, uint Light, uint Dark)
{
    /// <summary>Accent of Windows and untinted surfaces.</summary>
    public bool FollowsWindows => Id == ColorThemes.WindowsId;

    public uint Accent(bool dark) => dark ? Dark : Light;

    /// <summary>The colour of a surface, or null when the theme leaves it as it is.</summary>
    public uint? Surface(string key, bool dark)
    {
        if (FollowsWindows)
            return null;
        // Dark surfaces are tinted with the deep shade, the bright one would make them look faded.
        (uint Color, double Tint)? surface = (key, dark) switch
        {
            ("CanvasBrush", false) => (0xF6F7FB, 0.06),
            ("SidebarBrush", false) => (0xFFFFFF, 0.05),
            ("CardBrush", false) => (0xFFFFFF, 0.015),
            ("CardHoverBrush", false) => (0xF3F5FA, 0.06),
            ("SubtleBrush", false) => (0xEEF1F7, 0.08),
            ("BorderBrush", false) => (0xE5E8F0, 0.12),
            ("CanvasBrush", true) => (0x15161B, 0.12),
            ("SidebarBrush", true) => (0x1E2027, 0.14),
            ("CardBrush", true) => (0x1F222A, 0.14),
            ("CardHoverBrush", true) => (0x282C36, 0.16),
            ("SubtleBrush", true) => (0x2A2E38, 0.16),
            ("BorderBrush", true) => (0x353A45, 0.18),
            _ => null
        };
        return surface is { } s ? ColorThemes.Mix(s.Color, Light, s.Tint) : null;
    }
}

internal static class ColorThemes
{
    public const string WindowsId = "windows";

    public static IReadOnlyList<ColorTheme> All { get; } =
    [
        new(WindowsId, "Как в Windows", 0x5148D8, 0x938BFF),
        new("telegram", "Telegram", 0x1C74BC, 0x6AB3F3),
        new("graphite", "Графит", 0x5A5F6B, 0xB4BAC6),
        new("lavender", "Лаванда", 0x6B4FC9, 0xB39DFF),
        new("mint", "Мята", 0x1B7F5C, 0x6FD6AE),
        new("sunset", "Закат", 0xC2410C, 0xFF9F6B),
        new("rose", "Роза", 0xBE2D6B, 0xFF8DB8)
    ];

    /// <summary>An unknown name, for example from a newer version, means the first theme.</summary>
    public static ColorTheme Find(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];

    public static uint Mix(uint color, uint tint, double amount)
    {
        uint Channel(int shift) =>
            (uint)Math.Round((color >> shift & 0xFF) * (1 - amount) + (tint >> shift & 0xFF) * amount) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    /// <summary>Contrast of two colours by WCAG: from 1 to 21. Ordinary text needs 4.5.</summary>
    public static double Contrast(uint a, uint b)
    {
        static double Luminance(uint color)
        {
            double Channel(int shift)
            {
                var c = (color >> shift & 0xFF) / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(16) + 0.7152 * Channel(8) + 0.0722 * Channel(0);
        }
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
