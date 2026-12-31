using System.Security.Cryptography;
using System.Text.Json;

namespace TExplorer;

/// <summary>A published version of the app.</summary>
internal sealed record AppRelease(Version Version, string Notes, Uri Setup, long Size, string Sha256);

/// <summary>
/// New versions come from the releases of the project on GitHub. The installer is accepted only from that project and only
/// when its checksum is the one GitHub shows for it.
/// </summary>
internal sealed class AppUpdates(string folder, string feed = AppUpdates.GitHubFeed, string source = AppUpdates.GitHubSource)
{
    public const string Repository = "alexlark920-web/TG-Media";
    public const string SetupName = "TG-Media-Setup.exe";
    public const string GitHubFeed = $"https://api.github.com/repos/{Repository}/releases/latest";
    public const string GitHubSource = $"https://github.com/{Repository}/releases/download/";

    private static readonly HttpClient Http = CreateClient();

    public static Version Current { get; } = Clean(typeof(AppUpdates).Assembly.GetName().Version ?? new Version(0, 0));

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TG-Media"); // GitHub refuses requests without a name.
        return client;
    }

    private static Version Clean(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <returns>The newest release, or null when nothing newer has been published.</returns>
    public async Task<AppRelease?> FindAsync(Version current, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await Http.GetAsync(feed, limit.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null; // Nothing has been published yet.
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(limit.Token), source) is { } release && release.Version > Clean(current) ? release : null;
    }

    public static AppRelease? Parse(string json, string source)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out var tag) || !Version.TryParse(tag.GetString()?.TrimStart('v', 'V'), out var version) ||
            !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (Text(asset, "name") != SetupName || !asset.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes))
                continue;
            var digest = Text(asset, "digest");
            var url = Text(asset, "browser_download_url");
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 7 + 64 || !digest[7..].All(char.IsAsciiHexDigit) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var setup) || !setup.AbsoluteUri.StartsWith(source, StringComparison.OrdinalIgnoreCase))
                return null;
            return new AppRelease(Clean(version), Text(root, "body").Trim(), setup, bytes, digest[7..]);
        }
        return null;

        static string Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
    }

    /// <summary>Downloads the installer unless it is here already. Only a file with the right checksum gets its name.</summary>
    public async Task<string> DownloadAsync(AppRelease release, Action<long> report, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"TG-Media-Setup-{release.Version}.exe");
        if (await IsGenuineAsync(path, release, ct))
            return path;
        CleanUp();
        var part = path + ".part";
        using (var response = await Http.GetAsync(release.Setup, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(part);
            var buffer = new byte[128 * 1024];
            long done = 0;
            while (true)
            {
                // A connection that has died silently must not hold the download for ever.
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                patience.CancelAfter(TimeSpan.FromSeconds(60));
                int read;
                try
                {
                    read = await input.ReadAsync(buffer, patience.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException(Tr("Связь прервалась."));
                }
                if (read == 0)
                    break;
                if ((done += read) > release.Size)
                    break;
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                report(done);
            }
        }
        if (!await IsGenuineAsync(part, release, ct))
        {
            File.Delete(part);
            throw new InvalidDataException(Tr("Файл обновления повреждён. Попробуйте ещё раз."));
        }
        File.Move(part, path, overwrite: true);
        return path;
    }

    public static async Task<bool> IsGenuineAsync(string path, AppRelease release, CancellationToken ct)
    {
        if (new FileInfo(path) is not { Exists: true } file || file.Length != release.Size)
            return false;
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Installers of versions that are installed by now, and downloads that were cut off.</summary>
    public void CleanUp()
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder, "TG-Media-Setup-*"))
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // The installer has only just finished.
        }
    }
}
