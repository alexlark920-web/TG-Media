using System.Globalization;

namespace TExplorer;

/// <summary>What a chat is used as: a folder with files, a photo album or a music playlist.</summary>
internal enum ChatMode
{
    Files,
    Gallery,
    Playlist
}

/// <summary>A titled part of a list. It lasts until the next one starts.</summary>
internal sealed record FileSection(int Start, string Title);

internal static class ChatModes
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Splits files that are already sorted by date into months.</summary>
    public static List<FileSection> Months(IReadOnlyList<DateTime> dates)
    {
        var sections = new List<FileSection>();
        for (var i = 0; i < dates.Count; i++)
        {
            if (i > 0 && dates[i].Year == dates[i - 1].Year && dates[i].Month == dates[i - 1].Month)
                continue;
            var title = dates[i].ToString("MMMM yyyy", Russian);
            sections.Add(new FileSection(i, char.ToUpper(title[0], Russian) + title[1..]));
        }
        return sections;
    }

    /// <summary>
    /// Telegram offers a photo in several sizes, from the smallest. The smallest one is blurred on a gallery tile,
    /// the largest is slow to load: takes the first that is at least 300 pixels on its longer side.
    /// </summary>
    public static int PreviewSize(IReadOnlyList<(int Width, int Height)> sizes)
    {
        for (var i = 0; i < sizes.Count; i++)
        {
            if (Math.Max(sizes[i].Width, sizes[i].Height) >= 300)
                return i;
        }
        return sizes.Count - 1;
    }

    /// <param name="performerAndTitle">"Performer — Title", or only one of them.</param>
    public static (string Title, string Performer) TrackText(string fileName, string performerAndTitle)
    {
        if (string.IsNullOrWhiteSpace(performerAndTitle))
            return (Path.GetFileNameWithoutExtension(fileName), string.Empty);
        var dash = performerAndTitle.IndexOf(" — ", StringComparison.Ordinal);
        return dash < 0 ? (performerAndTitle, string.Empty) : (performerAndTitle[(dash + 3)..], performerAndTitle[..dash]);
    }

    public static string Clock(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.Minutes}:{time.Seconds:00}";

    public static string TotalTime(long seconds) => seconds switch
    {
        < 60 => $"{seconds} сек",
        < 3600 => $"{seconds / 60} мин",
        _ => $"{seconds / 3600} ч {seconds % 3600 / 60} мин"
    };
}
