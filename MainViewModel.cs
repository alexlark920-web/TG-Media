using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TExplorer;

public sealed class MainViewModel
{
    /// <summary>Overrides the data folder, so a development run never touches the real session.</summary>
    internal const string DataDirectoryVariable = "TEXPLORER_DATA_DIR";

    private readonly string _dataDirectory;
    private readonly TelegramCredentials? _builtIn;
    private readonly string _credentialPath;
    private readonly string _themePath;
    private readonly string _databaseKeyPath;
    private readonly string _viewPrefsPath;

    public string DataDirectory => _dataDirectory;

    public AppTheme Theme
    {
        get
        {
            try
            {
                return File.ReadAllText(_themePath).Trim().ToLowerInvariant() switch
                {
                    "dark" => AppTheme.Dark,
                    "light" => AppTheme.Light,
                    _ => AppTheme.System
                };
            }
            catch (IOException) { return AppTheme.System; }
            catch (UnauthorizedAccessException) { return AppTheme.System; }
        }
    }

    /// <param name="builtIn">The keys of the program itself, if it has them.</param>
    internal MainViewModel(string? dataDirectory = null, TelegramCredentials? builtIn = null)
    {
        _builtIn = builtIn;
        dataDirectory ??= Environment.GetEnvironmentVariable(DataDirectoryVariable);
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TExplorer")
            : Path.GetFullPath(dataDirectory);
        _credentialPath = Path.Combine(_dataDirectory, "credentials.dat");
        _themePath = Path.Combine(_dataDirectory, "theme.preference");
        _databaseKeyPath = Path.Combine(_dataDirectory, "tdlib.key");
        _viewPrefsPath = Path.Combine(_dataDirectory, "view.preferences");
    }

    /// <summary>Keys of the user's own. They go before those of the program.</summary>
    public bool HasSavedCredentials() => File.Exists(_credentialPath);

    public bool HasBuiltInCredentials => _builtIn is not null;

    public bool HasCredentials() => _builtIn is not null || HasSavedCredentials();

    /// <summary>There was a sign-in on this PC, so the program connects by itself at the start.</summary>
    public bool HasSession() => HasSavedCredentials() || _builtIn is not null && File.Exists(_databaseKeyPath);

    /// <summary>Goes back to the keys of the program.</summary>
    public void ForgetSavedCredentials() => File.Delete(_credentialPath);

    public void SaveTheme(AppTheme theme)
    {
        Directory.CreateDirectory(_dataDirectory);
        var tempPath = _themePath + ".tmp";
        try
        {
            File.WriteAllText(tempPath, theme.ToString().ToLowerInvariant());
            File.Move(tempPath, _themePath, overwrite: true);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    internal ViewPreferences ReadViewPreferences()
    {
        try
        {
            if (!File.Exists(_viewPrefsPath))
                return new ViewPreferences(0, 0);
            var json = File.ReadAllText(_viewPrefsPath);
            return JsonSerializer.Deserialize(json, TExplorerJsonContext.Default.ViewPreferences)
                   ?? new ViewPreferences(0, 0);
        }
        catch (IOException) { return new ViewPreferences(0, 0); }
        catch (UnauthorizedAccessException) { return new ViewPreferences(0, 0); }
        catch (JsonException) { return new ViewPreferences(0, 0); }
    }

    internal void SaveViewPreferences(ViewPreferences preferences)
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            var tempPath = _viewPrefsPath + ".tmp";
            var json = JsonSerializer.Serialize(preferences, TExplorerJsonContext.Default.ViewPreferences);
            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _viewPrefsPath, overwrite: true);
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void SaveCredentials(int apiId, string apiHash)
    {
        if (apiId <= 0) throw new ArgumentOutOfRangeException(nameof(apiId));
        if (string.IsNullOrWhiteSpace(apiHash)) throw new ArgumentException("API hash is required.", nameof(apiHash));

        Directory.CreateDirectory(_dataDirectory);
        var bytes = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new StoredCredentials(apiId, apiHash.Trim()), TExplorerJsonContext.Default.StoredCredentials));
        byte[]? protectedBytes = null;
        var tempPath = _credentialPath + ".tmp";
        try
        {
            protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(tempPath, protectedBytes);
            File.Move(tempPath, _credentialPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (protectedBytes is not null) CryptographicOperations.ZeroMemory(protectedBytes);
            TryDelete(tempPath);
        }
    }

    internal TelegramCredentials? ReadCredentials()
    {
        if (!File.Exists(_credentialPath)) return _builtIn;
        var protectedBytes = File.ReadAllBytes(_credentialPath);
        byte[]? bytes = null;
        try
        {
            bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            var stored = JsonSerializer.Deserialize(bytes, TExplorerJsonContext.Default.StoredCredentials);
            return stored is null ? _builtIn : new TelegramCredentials(stored.ApiId, stored.ApiHash);
        }
        catch (Exception ex) when (_builtIn is not null && ex is (CryptographicException or JsonException))
        {
            return _builtIn; // Saved by another Windows user, or damaged.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public byte[] GetOrCreateDatabaseKey()
    {
        Directory.CreateDirectory(_dataDirectory);
        if (File.Exists(_databaseKeyPath))
        {
            var protectedBytes = File.ReadAllBytes(_databaseKeyPath);
            try
            {
                return ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedBytes);
            }
        }

        var key = RandomNumberGenerator.GetBytes(32);
        var protectedKey = ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser);
        var tempPath = _databaseKeyPath + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, protectedKey);
            File.Move(tempPath, _databaseKeyPath, overwrite: false);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedKey);
            TryDelete(tempPath);
        }
    }

    public string OfflineDirectory => Path.Combine(_dataDirectory, "offline");

    /// <summary>The account's database and downloaded files, those for use without a connection included. The app keys and the look stay. False when a file is in use.</summary>
    public bool DeleteTelegramFiles()
    {
        var isEmpty = true;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var folders = new[] { Path.Combine(_dataDirectory, "tdlib"), OfflineDirectory }.Where(Directory.Exists);
        foreach (var file in folders.SelectMany(f => Directory.EnumerateFiles(f, "*", options)))
        {
            TryDelete(file);
            isEmpty &= !File.Exists(file);
        }
        return isEmpty;
    }

    public void DeleteLocalData()
    {
        if (Directory.Exists(_dataDirectory))
            Directory.Delete(_dataDirectory, recursive: true);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public enum AppTheme
{
    System,
    Light,
    Dark
}

internal sealed record StoredCredentials(int ApiId, string ApiHash);
internal sealed record TelegramCredentials(int ApiId, string ApiHash);

/// <param name="ChatModes">Chats and topics whose mode the user has chosen.</param>
/// <param name="ModeOrder">The order of the modes; the first one is for chats without a choice.</param>
/// <param name="ShowsArchive">The archive has its item on the left. Hidden, it is still searched.</param>
/// <param name="ColorTheme">Id of a theme in <see cref="ColorThemes"/>.</param>
/// <param name="CacheDays">See <see cref="CacheCleaning"/>.</param>
/// <param name="Language">Id from <see cref="Texts.Languages"/>, or null for the language of Windows.</param>
/// <param name="ChatList">What the list of chats on the left shows, see ChatLists. Null means all chats.</param>
internal sealed record ViewPreferences(
    int SortIndex,
    int ViewModeIndex,
    Dictionary<string, int>? ChatModes = null,
    int GallerySize = 1,
    double Volume = 1,
    string? ColorTheme = null,
    int CacheDays = 0,
    int CacheLimitGb = 0,
    DateTimeOffset? CacheCleanedAt = null,
    bool ChecksUpdates = true,
    Dictionary<string, BotRecord>? BotRecords = null,
    List<int>? ModeOrder = null,
    bool ShowsArchive = true,
    string? Language = null,
    bool PlaysInBackground = false,
    bool LevelsVolume = true,
    string? ChatList = null,
    bool FindsCovers = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredCredentials))]
[JsonSerializable(typeof(TelegramCredentials))]
[JsonSerializable(typeof(ViewPreferences))]
internal partial class TExplorerJsonContext : JsonSerializerContext
{
}
