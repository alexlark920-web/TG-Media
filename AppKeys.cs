using System.Reflection;

namespace TExplorer;

/// <summary>The Telegram keys of the program itself, put into it from .env by the build (see TG-Media.csproj). They name the program, not a person. A build without .env has none and asks for the user's own.</summary>
internal static class AppKeys
{
    public static TelegramCredentials? BuiltIn { get; } = ReadFrom(typeof(AppKeys).Assembly);

    private static TelegramCredentials? ReadFrom(Assembly assembly)
    {
        var values = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToLookup(a => a.Key, a => a.Value);
        return Parse(values["TG_API_ID"].FirstOrDefault(), values["TG_API_HASH"].FirstOrDefault());
    }

    /// <summary>Null when something is missing or is clearly not a key: then it is as if there were none.</summary>
    public static TelegramCredentials? Parse(string? id, string? hash)
    {
        hash = hash?.Trim();
        return int.TryParse(id?.Trim(), out var number) && number > 0 && hash is { Length: 32 } && hash.All(char.IsAsciiHexDigit)
            ? new TelegramCredentials(number, hash)
            : null;
    }
}
