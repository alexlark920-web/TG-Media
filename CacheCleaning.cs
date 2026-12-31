using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>When the files downloaded to this PC are deleted by themselves. Nothing in Telegram is touched.</summary>
internal static class CacheCleaning
{
    /// <summary>0: never.</summary>
    public static IReadOnlyList<int> Days { get; } = [0, 1, 3, 7, 30];

    /// <summary>In gigabytes, 0: no limit.</summary>
    public static IReadOnlyList<int> Limits { get; } = [0, 1, 2, 5, 10, 20, 50];

    /// <summary>A value from an edited or damaged file must not start deleting: it means "off".</summary>
    public static int Known(int value, IReadOnlyList<int> choices) => choices.Contains(value) ? value : 0;

    public static bool IsDue(int days, DateTimeOffset last, DateTimeOffset now) => days > 0 && now - last >= TimeSpan.FromDays(days);

    public static bool IsOverLimit(int gigabytes, long bytes) => gigabytes > 0 && bytes >= gigabytes * 1024L * 1024 * 1024;

    public static string NameOfDays(int days) => days switch
    {
        0 => Tr("Никогда"),
        1 => Tr("Каждый день"),
        3 => Tr("Раз в 3 дня"),
        _ => Tr($"Раз в {days} дней")
    };

    /// <summary>
    /// Everything except thumbnails, chat photos, stickers and wallpapers: TDLib keeps those when no types are named.
    /// Its immunity counts from the download, not from the last use, so never call this while a file is open.
    /// </summary>
    public static JsonObject BuildOptimizeStorage() => new()
    {
        ["size"] = 0L,
        ["ttl"] = 0,
        ["count"] = 0,
        ["immunity_delay"] = 60,
        ["file_types"] = new JsonArray(),
        ["chat_ids"] = new JsonArray(),
        ["exclude_chat_ids"] = new JsonArray(),
        ["return_deleted_file_statistics"] = false,
        ["chat_limit"] = 25
    };

    /// <summary>Null when TDLib answered with an error.</summary>
    public static long? ReadFilesSize(JsonElement storageStatisticsFast) =>
        storageStatisticsFast.TryGetProperty("files_size", out var size) && size.TryGetInt64(out var bytes) ? bytes : null;
}
