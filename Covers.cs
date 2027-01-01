using System.Text.Json;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace TExplorer;

/// <summary>Size and source of the cover in the big player.</summary>
internal static class Covers
{
    public const double Smallest = 120;
    public const double Largest = 360; // The large covers of Telegram are 600 pixels wide, which is enough for 360 at 150%.
    public const double Gap = 12;

    /// <summary>The largest square that leaves room for the text under it.</summary>
    /// <param name="details">Height of the line under the title. In a low window it goes first, then the cover.</param>
    /// <returns>A side of 0 when there is no room for a cover.</returns>
    public static (double Side, bool ShowsDetails) Fit(double width, double height, double title, double details)
    {
        double Side(double text) => Math.Floor(Math.Min(Math.Min(width, height - text - Gap), Largest) / 8) * 8;

        if (Side(title + details) is var side && side >= Smallest)
            return (side, true);
        return (Side(title) is var bare && bare >= Smallest ? bare : 0, false);
    }

    /// <summary>The widest of the covers Telegram knows from elsewhere, 0 without one.</summary>
    public static int LargestFileId(JsonElement audio)
    {
        if (!audio.TryGetProperty("external_album_covers", out var covers) || covers.ValueKind != JsonValueKind.Array)
            return 0;
        var (best, widest) = (0, -1);
        foreach (var cover in covers.EnumerateArray())
        {
            if (cover.ValueKind != JsonValueKind.Object || !cover.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.Object ||
                !file.TryGetProperty("id", out var id) || !id.TryGetInt32(out var fileId))
                continue;
            var width = cover.TryGetProperty("width", out var value) && value.TryGetInt32(out var known) ? known : 0;
            if (width > widest)
                (best, widest) = (fileId, width);
        }
        return best;
    }

    /// <summary>"Performer · Album" from what is known. A single is often named after its song: that says nothing new.</summary>
    public static string AuthorLine(string performer, string album, string title) =>
        string.Join(" · ", new[] { performer, string.Equals(album, title, StringComparison.CurrentCultureIgnoreCase) ? "" : album }.Where(t => t.Length > 0));

    /// <summary>The album written in a complete audio file, or an empty string. Telegram does not tell it.</summary>
    public static async Task<string> AlbumInFileAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            return (await file.Properties.GetMusicPropertiesAsync()).Album?.Trim() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty; // Gone, or Windows cannot read it: the line does without the album.
        }
    }

    /// <summary>The picture inside a complete audio file, or null when it has none.</summary>
    public static async Task<StorageItemThumbnail?> InFileAsync(string path, uint side)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var picture = await file.GetThumbnailAsync(ThumbnailMode.MusicView, side);
        if (picture is { Type: ThumbnailType.Image, Size: > 0 })
            return picture;
        picture?.Dispose(); // Only the icon of the program that opens such files.
        return null;
    }
}
