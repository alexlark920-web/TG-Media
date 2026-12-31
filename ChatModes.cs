using System.Globalization;

namespace TExplorer;

/// <summary>What a chat is used as: a folder with files, a photo album, a music playlist or a feed of posts.
/// The numbers are kept in the preferences.</summary>
internal enum ChatMode
{
    Files,
    Gallery,
    Playlist,
    Feed
}

/// <summary>A titled part of a list. It lasts until the next one starts.</summary>
internal sealed record FileSection(int Start, string Title);

internal static class ChatModes
{
    public static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    /// <param name="saved">May be old or damaged: unknown modes are dropped, missing ones are added at the end.</param>
    public static List<ChatMode> Order(IEnumerable<int>? saved) =>
        (saved ?? []).Select(m => (ChatMode)m).Where(Enum.IsDefined).Concat(Enum.GetValues<ChatMode>()).Distinct().ToList();

    public static List<ChatMode> Move(IReadOnlyList<ChatMode> order, ChatMode mode, int to)
    {
        var moved = order.Where(m => m != mode).ToList();
        moved.Insert(Math.Clamp(to, 0, moved.Count), mode);
        return moved;
    }

    /// <summary>The mode chosen for this chat, otherwise the first one.</summary>
    public static ChatMode Of(IReadOnlyDictionary<string, int> chosen, string? chat, IReadOnlyList<ChatMode> order) =>
        chat is null ? ChatMode.Files : chosen.TryGetValue(chat, out var mode) && Enum.IsDefined((ChatMode)mode) ? (ChatMode)mode : order[0];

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
