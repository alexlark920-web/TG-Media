using System.Net;
using System.Text;
using Xunit;

namespace TExplorer.Tests;

public sealed class OnlineCoverTests : IDisposable
{
    private const string Album = "b1392450-e666-3926-a536-22c65f834433", Single = "d8758f15-65c9-3f34-baf9-475b30755e2b", Other = "88c6d7cd-2c4d-45c4-b03e-3c17fd14c248";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"обложки {Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static string Release(string id, string date, string type = "Album", string other = "", string by = "Radiohead") =>
        $$$"""{"date":"{{{date}}}","artist-credit":[{"name":"{{{by}}}"}],"release-group":{"id":"{{{id}}}","primary-type":"{{{type}}}","secondary-types":[{{{(other.Length > 0 ? $"\"{other}\"" : "")}}}]}}""";

    private static string Answer(params string[] releases) =>
        $$"""{"recordings":[{"title":"Karma Police","artist-credit":[{"name":"Radiohead"}],"releases":[{{string.Join(',', releases)}}]}]}""";

    [Fact]
    public void TheFirstAlbumComesBeforeSinglesAndForeignCollections()
    {
        var answer = Answer(Release(Other, "1990", by: "Various Artists"), Release(Single, "1996", "Single"), Release(Album, "2009"), Release(Album, "1997"),
            Release("00000000-0000-0000-0000-000000000001", "1995", other: "Live"), Release("00000000-0000-0000-0000-000000000002", "1995", other: "Compilation"));
        Assert.Equal([Album, Single], OnlineCovers.Albums(answer, "Radiohead feat. Guest", "03. Karma Police (Remastered)"));
    }

    [Theory]
    [InlineData("Another Band", "Karma Police")]
    [InlineData("Radiohead", "Another Song")]
    public void AnotherSongGivesNoCover(string performer, string title) =>
        Assert.Empty(OnlineCovers.Albums(Answer(Release(Album, "1997")), performer, title));

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"recordings":null}""")]
    [InlineData("""{"recordings":[{"title":"Karma Police","artist-credit":[null],"releases":[{}]}]}""")]
    [InlineData("""{"recordings":[{"title":"Karma Police","artist-credit":[{"name":"Radiohead"}],"releases":[{"release-group":{"id":"../../x"}}]}]}""")]
    public void OddAnswersAreHarmless(string answer) => Assert.Empty(OnlineCovers.Albums(answer, "Radiohead", "Karma Police"));

    [Fact]
    public void QuotesCannotChangeTheQuestion() =>
        Assert.StartsWith("recording:\"Say \\\"Hi\\\"\" AND artist:\"A \\\\ B\" AND ", OnlineCovers.Query("A \\ B", "Say \"Hi\""));

    [Fact]
    public async Task AFoundCoverIsKeptAndAskedForOnce()
    {
        var site = new Site(Answer(Release(Album, "1997"), Release(Single, "1997", "Single"))) { Busy = 2, WithPicture = Single };
        var covers = New(site);
        var path = await covers.FindAsync("Radiohead", "Karma Police", default);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path!));
        Assert.Equal(5, site.Asked.Count); // Busy twice, the search, the album without a picture, the single.
        Assert.Equal(path, await covers.FindAsync("RADIOHEAD", "Karma Police", default));
        Assert.Equal(path, New(site).Known("Radiohead", "Karma Police"));
        Assert.Equal(5, site.Asked.Count);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task NothingFoundIsRememberedButABusySiteIsNot()
    {
        var site = new Site(Answer()) { Busy = 100 };
        var covers = New(site);
        Assert.Null(await covers.FindAsync("Radiohead", "Karma Police", default));
        Assert.False(Directory.Exists(_folder));

        (site.Busy, site.Asked) = (0, []);
        Assert.Null(await covers.FindAsync("Radiohead", "Karma Police", default));
        Assert.Null(await covers.FindAsync("Radiohead", "Karma Police", default));
        Assert.Single(site.Asked);
        Assert.Matches(@"^TG-Media/\d+\.\d+\.\d+ \( https://github\.com/\S+ \)$", site.Name);
    }

    [Theory]
    [InlineData("", "Karma Police")]
    [InlineData("Unknown Artist", "Karma Police")]
    [InlineData("Radiohead", " ")]
    public async Task ATrackWithoutNamesIsNotAskedAbout(string performer, string title)
    {
        var site = new Site(Answer());
        Assert.Null(await New(site).FindAsync(performer, title, default));
        Assert.Empty(site.Asked);
    }

    [Fact]
    public async Task APageInsteadOfAPictureIsNotSaved()
    {
        var site = new Site(Answer(Release(Album, "1997"))) { WithPicture = Album, Type = "text/html" };
        Assert.Null(await New(site).FindAsync("Radiohead", "Karma Police", default));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task SearchesKeepTheirDistance()
    {
        var site = new Site(Answer()) { Busy = 2 };
        var covers = new OnlineCovers(_folder, "http://a.test", "http://b.test", site, TimeSpan.FromMilliseconds(150));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await covers.FindAsync("Radiohead", "Karma Police", default);
        Assert.True(clock.ElapsedMilliseconds >= 280, $"{clock.ElapsedMilliseconds} ms");
    }

    private OnlineCovers New(Site site) => new(_folder, "http://a.test", "http://b.test", site, TimeSpan.Zero);

    private sealed class Site(string answer) : HttpMessageHandler
    {
        public int Busy { get; set; }
        public string WithPicture { get; init; } = "";
        public string Type { get; init; } = "image/jpeg";
        public List<string> Asked { get; set; } = [];
        public string Name { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var address = request.RequestUri!;
            Asked.Add(address.AbsoluteUri);
            Name = request.Headers.UserAgent.ToString();
            if (address.Host == "a.test")
                return Task.FromResult(Busy-- > 0 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : new HttpResponseMessage { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
            if (WithPicture.Length == 0 || !address.AbsolutePath.Contains(WithPicture))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var picture = new ByteArrayContent([1, 2, 3]);
            picture.Headers.ContentType = new(Type);
            return Task.FromResult(new HttpResponseMessage { Content = picture });
        }
    }
}
