using System.Globalization;
using System.Text.RegularExpressions;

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

internal static partial class ChatModes
{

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

    /// <summary>The search of all chats starts with posts every time, only Back returns to the category that was left.</summary>
    public static ChatMode OfSearch(PageState? left) => left?.Mode ?? ChatMode.Feed;

    /// <summary>Splits files that are already sorted by date into months.</summary>
    public static List<FileSection> Months(IReadOnlyList<DateTime> dates)
    {
        var sections = new List<FileSection>();
        for (var i = 0; i < dates.Count; i++)
        {
            if (i > 0 && dates[i].Year == dates[i - 1].Year && dates[i].Month == dates[i - 1].Month)
                continue;
            var title = dates[i].ToString("MMMM yyyy", Texts.Culture);
            sections.Add(new FileSection(i, char.ToUpper(title[0], Texts.Culture) + title[1..]));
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

    /// <summary>
    /// The track as a person would write it: "Some_Band_-_Some_Song.mp3" without tags is "Some Song" by "Some Band".
    /// Only for the eye. The performer is a guess here, so the radio, covers and "my audio" go by <see cref="TrackText"/>.
    /// </summary>
    public static (string Title, string Performer) ShownTrack(string fileName, string performerAndTitle)
    {
        var (title, performer) = TrackText(fileName, performerAndTitle);
        var isFileName = string.IsNullOrWhiteSpace(performerAndTitle) || IsWrittenForFiles(title);
        (title, performer) = (Readable(title), Readable(performer));
        if (!isFileName || performer.Length > 0)
            return (title, performer);
        var name = TrackNumber().Replace(title, "");
        var dash = name.IndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 && name[..dash].Any(char.IsLetter) && name[(dash + 3)..].Trim() is { Length: > 0 } song
            ? (song, name[..dash].Trim())
            : (title, performer);
    }

    private static bool IsWrittenForFiles(string text) => text.Contains('_') && !text.Any(char.IsWhiteSpace);

    private static string Readable(string text) => IsWrittenForFiles(text) && Underscores().Replace(text, " ").Trim() is { Length: > 0 } words ? words : text;

    [GeneratedRegex("_+")] private static partial Regex Underscores();

    // "03. " and "03 - ", but not "30 Seconds to Mars".
    [GeneratedRegex(@"^\d{1,3}(\.\s*|\s+-\s+)(?=\D)")] private static partial Regex TrackNumber();

    public static string Clock(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.Minutes}:{time.Seconds:00}";

    public static string TotalTime(long seconds) => seconds switch
    {
        < 60 => Tr($"{seconds} сек"),
        < 3600 => Tr($"{seconds / 60} мин"),
        _ => Tr($"{seconds / 3600} ч {seconds % 3600 / 60} мин")
    };
}
