using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace TExplorer.Tests;

public sealed class AppUpdatesTests : IDisposable
{
    private const string Good = "https://github.com/alexlark920-web/TG-Media/releases/download/v1.2.0/TG-Media-Setup.exe";
    private static readonly string Hash = new('a', 64);
    private readonly string _dir = Directory.CreateTempSubdirectory("texplorer-tests-").FullName;
    private HttpListener _server = new();
    private string _address = "";
    private byte[] _file = [];
    private string _feed = "";

    public AppUpdatesTests()
    {
        for (var attempt = 0; !_server.IsListening; attempt++)
        {
            _server = new HttpListener();
            _address = $"http://127.0.0.1:{Random.Shared.Next(20000, 49000)}/";
            _server.Prefixes.Add(_address);
            try { _server.Start(); }
            catch (HttpListenerException) when (attempt < 20) { } // The port is taken by another program.
        }
        _ = Task.Run(async () =>
        {
            while (_server.IsListening)
            {
                var context = await _server.GetContextAsync();
                var body = context.Request.Url!.AbsolutePath == "/feed" ? Encoding.UTF8.GetBytes(_feed) : _file;
                context.Response.StatusCode = body.Length == 0 ? 404 : 200;
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
        });
    }

    public void Dispose()
    {
        _server.Close();
        Directory.Delete(_dir, recursive: true);
    }

    private static string Feed(string tag, string url, string digest, long size = 10, string name = "TG-Media-Setup.exe") =>
        $$"""{"tag_name":"{{tag}}","body":" Новое ","assets":[{"name":"notes.txt","size":1},{"name":"{{name}}","size":{{size}},"digest":"{{digest}}","browser_download_url":"{{url}}"}]}""";

    [Fact]
    public void AReleaseIsRead()
    {
        var release = AppUpdates.Parse(Feed("v1.2.0", Good, "sha256:" + Hash), AppUpdates.GitHubSource)!;
        Assert.Equal((new Version(1, 2, 0), "Новое", 10L, Hash), (release.Version, release.Notes, release.Size, release.Sha256));
    }

    [Theory]
    [InlineData("v1.2.0", "https://example.com/TG-Media-Setup.exe", "sha256:", "TG-Media-Setup.exe")]
    [InlineData("v1.2.0", "https://github.com/alexlark920-web/TG-Media/releases/download/../../../../evil/x.exe", "sha256:", "TG-Media-Setup.exe")]
    [InlineData("v1.2.0", "http://github.com/alexlark920-web/TG-Media/releases/download/v1/x.exe", "sha256:", "TG-Media-Setup.exe")]
    [InlineData("v1.2.0", Good, "md5:", "TG-Media-Setup.exe")]
    [InlineData("v1.2.0", Good, "sha256:", "Other.exe")]
    [InlineData("latest", Good, "sha256:", "TG-Media-Setup.exe")]
    public void AnythingUnexpectedIsNotAnUpdate(string tag, string url, string kind, string name) =>
        Assert.Null(AppUpdates.Parse(Feed(tag, url, kind + Hash, name: name), AppUpdates.GitHubSource));

    [Fact]
    public async Task OnlyANewerVersionIsOffered()
    {
        var updates = new AppUpdates(_dir, _address + "feed", _address);
        Assert.Null(await updates.FindAsync(new Version(1, 0, 0, 0), default)); // Nothing published: 404.
        _feed = Feed("v1.0.0", _address + "x", "sha256:" + Hash);
        Assert.Null(await updates.FindAsync(new Version(1, 0, 0, 0), default));
        Assert.Null(await updates.FindAsync(new Version(1, 1), default));
        _feed = Feed("v1.0.10", _address + "x", "sha256:" + Hash);
        Assert.Equal(new Version(1, 0, 10), (await updates.FindAsync(new Version(1, 0, 9), default))!.Version);
    }

    [Fact]
    public async Task ADownloadIsCheckedAndUsedAgain()
    {
        _file = RandomNumberGenerator.GetBytes(300_000);
        var updates = new AppUpdates(_dir, _address + "feed", _address);
        var release = new AppRelease(new Version(1, 2, 0), "", new Uri(_address + "x"), _file.Length, Convert.ToHexString(SHA256.HashData(_file)).ToLowerInvariant());
        long last = 0;
        var path = await updates.DownloadAsync(release, done => last = done, default);
        Assert.Equal(_file, File.ReadAllBytes(path));
        Assert.Equal(_file.Length, last);

        _file = []; // Would be a 404 now.
        Assert.Equal(path, await updates.DownloadAsync(release, _ => { }, default));
        updates.CleanUp();
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task AChangedFileIsThrownAway(int extra)
    {
        _file = RandomNumberGenerator.GetBytes(1000 + extra);
        var release = new AppRelease(new Version(1, 2, 0), "", new Uri(_address + "x"), 1000, Hash);
        await Assert.ThrowsAsync<InvalidDataException>(() => new AppUpdates(_dir, "", _address).DownloadAsync(release, _ => { }, default));
        Assert.Empty(Directory.GetFiles(_dir));
    }
}
