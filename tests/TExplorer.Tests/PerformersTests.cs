using Xunit;

namespace TExplorer.Tests;

public class PerformersTests
{
    private static (string, long, string, bool) Song(string performer, long channel = 1, bool hasCover = false) => (performer, channel, $"{performer}@{channel}", hasCover);

    [Fact]
    public void GuestsDoNotMakeANewPerformer()
    {
        var found = Performers.Collect([Song("Queen"), Song("QUEEN", 2, true), Song("Queen feat. David Bowie"), Song("Queen (ft. Adam)"), Song("Queen, ABBA"), Song("Queen"),
            Song("Simon & Garfunkel"), Song("AC/DC"), Song("Tyler, The Creator"), Song("Little Feat")]);

        Assert.Equal(["Queen", "Simon & Garfunkel", "AC/DC", "Tyler, the Creator", "Little Feat"], found.Select(p => p.Name));
        Assert.Equal(6, found[0].Songs);
        Assert.Equal("QUEEN@2", found[0].Cover);
        Assert.Equal(Genre.Rock, found[0].Genre);
        Assert.Null(found[1].Cover);
    }

    [Theory]
    [InlineData("Queen", true)]
    [InlineData("deadmau5", true)]
    [InlineData("Кино", true)]
    [InlineData("@music_channel", false)]
    [InlineData("t.me/music", false)]
    [InlineData("Hits.com", false)]
    [InlineData("Various Artists", false)]
    [InlineData("Unknown Artist", false)]
    [InlineData("…", false)]
    public void AddressesAreNotNames(string name, bool expected) => Assert.Equal(expected, Performers.IsName(name));

    [Theory]
    [InlineData("Eminem feat. Dido", "dido", true)]
    [InlineData("Баста х Скриптонит", "баста", true)]
    [InlineData("Dido", "eminem", false)]
    [InlineData("AC/DC", "acdc", true)]
    public void ATrackIsByEveryoneNamed(string performer, string key, bool expected) => Assert.Equal(expected, Performers.IsBy(performer, key));

    [Fact]
    public void WellKnownOnesAreAddedOnce()
    {
        var all = Performers.WithKnown(Performers.Collect([Song("Queen"), Song("Мой сосед")]));
        Assert.Single(all, p => p.Key == "queen");
        Assert.Equal(all.Count, all.Select(p => p.Key).Distinct().Count());
        Assert.True(all.Count > 8000);
        Assert.Equal("Queen", all[0].Name);
        Assert.Equal(8, all.Take(40).Select(p => p.Genre).Distinct().Count());

        var first = Performers.First(all, ["ABBA", "Свой"], 12);
        Assert.Equal(["ABBA", "Свой", "Queen"], first.Take(3).Select(p => p.Name));
        Assert.Equal(first.Count, first.Select(p => p.Key).Distinct().Count());
    }

    [Fact]
    public void ANameNobodyKnowsWaitsAtTheEndButIsFound()
    {
        var all = Performers.WithKnown(Performers.Collect([Song("hehehe"), Song("Соседи"), Song("Соседи"), Song("Соседи")]));
        Assert.Equal("Соседи", all[0].Name);
        Assert.Equal("hehehe", all[^1].Name);
        Assert.Equal("hehehe", Performers.Find(all, "hehe")[0].Name);
    }

    [Theory]
    [InlineData("Bring Me The Horizon", "Bring Me the Horizon")]
    [InlineData("bring me", "Bring Me the Horizon")]
    [InlineData("BMTH", "Bring Me the Horizon")]
    [InlineData("Kino", "Кино")]
    [InlineData("Zemfira", "Земфира")]
    [InlineData("Architects", "Architects")]
    [InlineData("Okean Elzy", "Океан Ельзи")]
    public void AnySpellingFindsThem(string text, string name) =>
        Assert.Equal(name, Performers.Find(Performers.WithKnown(new List<Performer<string>>()), text)[0].Name);

    [Fact]
    public void SpellingsOfOneArtistAreOnePerformer()
    {
        var one = Assert.Single(Performers.Collect([Song("Kino"), Song("Кино"), Song("КИНО")]));
        Assert.Equal(("Кино", 3), (one.Name, one.Songs));
        Assert.True(Performers.IsBy("Kino feat. Someone", Radio.PerformerKey("Кино")));
    }

    [Fact]
    public void ListsOfNamesAreCutToTheFirst() =>
        Assert.Equal(["Zardonic", "HRVST", "I, Delusionist", "Earth, Wind & Fire"],
            Performers.Collect([Song("Zardonic, Neuroklast, Liv Sin"), Song("HRVST;VANTA"), Song("I, Delusionist"), Song("Earth, Wind & Fire")]).Select(p => p.Name));

    [Fact]
    public void ANewsChannelIsNotAPerformer()
    {
        const long step = 1 << 20;
        (long Channel, long Message, string Performer)[] songs =
        [
            .. Enumerable.Range(0, 15).Select(i => (1L, i * 50 * step, "Рубикон")), (1, 40 * step, "Queen"), // One recording in fifty posts.
            .. Enumerable.Range(0, 9).Select(i => (2L, i * step, i < 6 ? "Найдёныш" : "CORE CLUB")),
            .. Enumerable.Range(0, 5).Select(i => (3L, i * step, "Severals")) // The page of a band.
        ];
        var names = Performers.OnlyMusic(songs, s => s, new Dictionary<long, string> { [1] = "Рубикон. Новости", [2] = "CORE CLUB", [3] = "Severals" }).Select(s => s.Performer).Distinct();
        Assert.Equal(["Queen", "Найдёныш", "Severals"], names);
    }

    [Fact]
    public void NeighboursInASmallChannelAreCloser()
    {
        var all = Performers.Collect([Song("Qa1", 1), Song("Close", 1), Song("Qa1", 2), .. Enumerable.Range(0, 30).Select(i => Song($"Far {i}", 2)), Song("Else", 3)]);
        var a = all.Single(p => p.Name == "Qa1");
        var related = Performers.Related(a, all, new HashSet<string> { "far0" }, 4);
        Assert.Equal("Close", related[0].Name);
        Assert.DoesNotContain(related, p => p.Name is "Qa1" or "Else" or "Far 0");
    }

    [Fact]
    public void SimilarOnesPlayTheSameStyles()
    {
        var known = Performers.WithKnown(new List<Performer<string>>());
        Assert.InRange(Performers.Related(known.Single(p => p.Name == "Bring Me the Horizon"), known, new HashSet<string>(), 6).Count(p => p.Genre is Genre.Metal or Genre.Rock), 5, 6);
        var ofUser = Performers.WithKnown(Performers.Collect(Enumerable.Range(0, 9).Select(_ => Song("Architects")).ToList()));
        Assert.Contains(ofUser.Take(12), p => p.Songs == 0 && p.Genre == Genre.Metal);
    }

    [Fact]
    public void SearchPutsBeginningsFirst()
    {
        var all = Performers.Collect([Song("The Quests"), Song("The Quests"), Song("Queen"), Song("ABBA")]);
        Assert.Equal(["Queen", "The Quests"], Performers.Find(all, "que").Select(p => p.Name));
        Assert.Empty(Performers.Find(all, "?!"));
    }
}
