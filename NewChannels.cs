using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>Private channels created from the app: names, the request and what a refusal means.</summary>
internal static class NewChannels
{
    public const int MaxTitle = 128;

    /// <summary>Telegram stops accounts that create many channels in a row.</summary>
    public const int MaxAtOnce = 20;

    /// <summary>One name in a line. Empty lines and repeats are left out.</summary>
    public static List<string> Names(string text) => text
        .Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>Why these names cannot be used, or an empty string.</summary>
    public static string Problem(IReadOnlyList<string> names) =>
        names.FirstOrDefault(n => n.Length > MaxTitle) is { } tooLong ? Tr($"Название «{tooLong[..30]}…» слишком длинное: в Telegram не больше {MaxTitle} знаков.")
        : names.Count > MaxAtOnce ? Tr($"За один раз можно создать не больше {MaxAtOnce} каналов, а в списке {names.Count}.")
        : string.Empty;

    /// <summary>A channel is private until its owner gives it a public link.</summary>
    public static JsonObject BuildCreate(string title) => new()
    {
        ["title"] = title,
        ["is_forum"] = false,
        ["is_channel"] = true,
        ["description"] = string.Empty,
        ["location"] = null,
        ["message_auto_delete_time"] = 0,
        ["for_import"] = false
    };

    public static string DescribeError(string message, int waitSeconds)
    {
        if (waitSeconds > 0)
        {
            var wait = waitSeconds < 60 ? Tr($"{waitSeconds} сек") : waitSeconds < 3600 ? Tr($"{(waitSeconds + 59) / 60} мин") : Tr($"{(waitSeconds + 3599) / 3600} ч");
            return Tr($"Telegram просит подождать {wait}, прежде чем создавать каналы.");
        }
        return message.Contains("CHANNELS_TOO_MUCH", StringComparison.OrdinalIgnoreCase) ? Tr("У вас уже предельное число каналов и групп. Telegram разрешит создать новый, когда вы выйдете из лишних.")
            : message.Contains("USER_RESTRICTED", StringComparison.OrdinalIgnoreCase) ? Tr("Telegram ограничил создание каналов для этого аккаунта.")
            : Tr("Telegram не создал канал. Попробуйте позже.");
    }
}
