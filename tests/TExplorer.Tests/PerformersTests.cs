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

        Assert.Equal(["Queen", "Simon & Garfunkel", "AC/DC", "Tyler, The Creator", "Little Feat"], found.Select(p => p.Name));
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
        Assert.Equal(8, all.Skip(2).Take(9).Select(p => p.Genre).Distinct().Count()); // Queen was the first of its genre.

        var first = Performers.First(all, ["ABBA", "Свой"], 12);
        Assert.Equal(["ABBA", "Свой", "Queen"], first.Take(3).Select(p => p.Name));
        Assert.Equal(first.Count, first.Select(p => p.Key).Distinct().Count());
    }

    [Fact]
    public void NeighboursInASmallChannelAreCloser()
    {
        var all = Performers.Collect([Song("A1", 1), Song("Close", 1), Song("A1", 2), .. Enumerable.Range(0, 30).Select(i => Song($"Far {i}", 2)), Song("Else", 3)]);
        var a = all.Single(p => p.Name == "A1");
        var related = Performers.Related(a, all, new HashSet<string> { "far0" }, 4);
        Assert.Equal("Close", related[0].Name);
        Assert.DoesNotContain(related, p => p.Name is "A1" or "Else" or "Far 0");

        var known = Performers.WithKnown(all);
        Assert.All(Performers.Related(known.Single(p => p.Name == "Metallica"), known, new HashSet<string>(), 3), p => Assert.Equal(Genre.Metal, p.Genre));
    }

    [Fact]
    public void SearchPutsBeginningsFirst()
    {
        var all = Performers.Collect([Song("The Queens"), Song("The Queens"), Song("Queen"), Song("ABBA")]);
        Assert.Equal(["Queen", "The Queens"], Performers.Find(all, "que").Select(p => p.Name));
        Assert.Empty(Performers.Find(all, "?!"));
    }
}
