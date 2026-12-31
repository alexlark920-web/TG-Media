using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public class RadioTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static RadioTrack<string> Track(long channel, string performer, string title, int seconds = 200) => new($"{channel}/{title}", channel, performer, title, seconds);

    [Theory]
    [InlineData(10, 200, false, nameof(RadioReaction.Skipped))]
    [InlineData(80, 200, false, nameof(RadioReaction.None))]
    [InlineData(150, 200, false, nameof(RadioReaction.Liked))]
    [InlineData(0, 0, true, nameof(RadioReaction.Liked))]
    [InlineData(5, 0, false, nameof(RadioReaction.None))]
    [InlineData(100, 600, false, nameof(RadioReaction.None))]
    public void AReactionIsReadFromTheTimePlayed(int played, int length, bool ended, string expected) =>
        Assert.Equal(expected, Radio.React(TimeSpan.FromSeconds(played), TimeSpan.FromSeconds(length), ended).ToString());

    [Fact]
    public void TasteGrowsFallsAndFades()
    {
        var memory = new RadioMemory();
        for (var i = 0; i < 5; i++)
        {
            Radio.Learn(memory, 1, "Queen", RadioReaction.Liked, Now);
            Radio.Learn(memory, 2, "ABBA", RadioReaction.Skipped, Now);
        }
        Radio.Learn(memory, 0, "", RadioReaction.Liked, Now);

        Assert.InRange(Radio.Taste(memory.Channels[1], Now), 1.6, 2);
        Assert.InRange(Radio.Taste(memory.Performers["abba"], Now), 0, 0.4);
        Assert.InRange(Radio.Taste(memory.Performers["abba"], Now.AddDays(600)), 0.95, 1);
        Assert.Equal(1, Radio.Taste(null, Now));
        Assert.Equal(2, memory.Performers.Count);
        Assert.DoesNotContain(0L, memory.Channels.Keys);
    }

    [Theory]
    [InlineData("Queen", "Bohemian Rhapsody (Remastered 2011)", "QUEEN", "Bohemian  Rhapsody [HQ]", true)]
    [InlineData("Кино", "Звезда", "Кино", "Звёзда", true)]
    [InlineData("Queen", "One", "Queen", "Two", false)]
    [InlineData("Queen", "One - Remastered 2011", "Queen", "One", true)]
    [InlineData("Queen feat. David Bowie", "Under Pressure", "Queen", "Under Pressure ft. David Bowie", true)]
    [InlineData("Kino", "Звезда", "Кино", "Звезда", true)]
    [InlineData("Queen", "Live Forever", "Queen", "Forever", false)]
    [InlineData("", "(1)", "", "(2)", false)]
    public void TheSameSongIsRecognised(string p1, string t1, string p2, string t2, bool same) =>
        Assert.Equal(same, Radio.SongKey(p1, t1) == Radio.SongKey(p2, t2));

    [Fact]
    public void TracksAreNotRepeated()
    {
        var memory = new RadioMemory { Muted = [9] };
        Radio.Remember(memory, Radio.SongKey("A", "old"));
        var picked = Radio.PickTracks([Track(1, "A", "old"), Track(1, "A", "new"), Track(2, "a", "New (live)"), Track(9, "B", "muted"), Track(1, "C", "podcast", 4000), Track(1, "C", "jingle", 10)],
            memory, 10, Now, new Random(1));

        Assert.Equal("new", Assert.Single(picked).Title);
    }

    [Fact]
    public void ASmallCollectionStartsAgainFromWhatPlayedLongAgo()
    {
        var memory = new RadioMemory();
        var pool = Enumerable.Range(0, 30).Select(i => Track(1, "A", $"t{i}")).ToList();
        foreach (var track in pool)
            Radio.Remember(memory, track.Song);

        Assert.Empty(Radio.PickTracks(pool, memory, 5, Now, new Random(1)));
        var again = Radio.PickTracks(pool, memory, 30, Now, new Random(1), rest: 20);
        Assert.Equal(pool.Take(10).Select(t => t.Title).Order(), again.Select(t => t.Title).Order());
    }

    [Fact]
    public void APerformerRestsBetweenTwoSongs()
    {
        var memory = new RadioMemory();
        Radio.SetFavorite(memory, "P0", true);
        var pool = Enumerable.Range(0, 400).Select(i => Track(i % 7, $"P{i % 20}", $"t{i}")).ToList();
        var heard = new List<string>();
        while (heard.Count < 100)
        {
            foreach (var track in Radio.PickTracks(pool, memory, 6, Now, new Random(heard.Count), strict: true))
            {
                Radio.Remember(memory, track.Song);
                heard.Add(track.Performer);
            }
        }
        for (var i = 0; i < heard.Count; i++)
            Assert.DoesNotContain(heard[i], heard.Skip(i + 1).Take(15));
        Assert.Contains("P0", heard);
    }

    [Fact]
    public void WithOnePerformerTheRadioWaitsForMoreMusicFirst()
    {
        var memory = new RadioMemory();
        Radio.SetFavorite(memory, "A", true);
        Radio.Remember(memory, Radio.SongKey("A", "first"));
        List<RadioTrack<string>> pool = [Track(1, "A", "second"), Track(1, "A", "third")];

        Assert.Empty(Radio.PickTracks(pool, memory, 2, Now, new Random(1), strict: true));
        Assert.Equal(2, Radio.PickTracks(pool, memory, 2, Now, new Random(1)).Count);
        Assert.All(Enumerable.Range(0, 20), seed => Assert.Null(Radio.PickFavorite(memory, Now, new Random(seed))));
        Assert.Equal("A", Radio.PickFavorite(memory, Now, new Random(1), always: true));
    }

    [Theory]
    [InlineData("Scary Kids Scaring Kids/Kat Leon", "Scary Kids Scaring Kids", true)]
    [InlineData("Scary Kids Scaring Kids/Kat Leon", "Scary Kids Scaring Kids/Rat Park", true)]
    [InlineData("Of Mice & Men/Somebody", "Of Mice & Men", true)]
    [InlineData("AC/DC/Somebody", "AC/DC", true)]
    [InlineData("Nobody Known & Friend", "Nobody Known", true)]
    [InlineData("Somebody (feat. Eminem)", "Eminem", true)]
    [InlineData("Of Mice & Men", "Men at Work", false)]
    [InlineData("Earth, Wind & Fire", "Fire", false)]
    public void TheSameBandIsKnownInAnyCompany(string one, string other, bool same) =>
        Assert.Equal(same, Performers.Voices(one).Intersect(Performers.Voices(other)).Any());

    [Fact]
    public void GuestsDoNotMakeASongNewNorABandRested()
    {
        const string Band = "Scary Kids Scaring Kids";
        var memory = new RadioMemory();
        List<RadioTrack<string>> pool = [Track(1, $"{Band}/Kat Leon", "Oblivion"), Track(1, Band, "Oblivion"), Track(1, Band, "Oblivion - Acoustic"), Track(1, $"{Band}/Rat Park", "Blackout")];
        for (var seed = 0; seed < 20; seed++)
        {
            Assert.Single(Radio.PickTracks(pool, memory, 4, Now, new Random(seed), strict: true));
            Assert.Equal(2, Radio.PickTracks(pool, memory, 4, Now, new Random(seed)).Count);
        }
        Radio.Remember(memory, pool[0].Song);
        Assert.Equal("Blackout", Assert.Single(Radio.PickTracks(pool, memory, 4, Now, new Random(1))).Title);
    }

    [Fact]
    public void MusicGoesWithWhatIsLikedAndWithTheTrackBefore()
    {
        var memory = new RadioMemory { Favorites = ["Architects", "August Burns Red", "Miss May I", "Eminem", "50 Cent", "Dr. Dre"] };
        List<RadioTrack<string>> pool = [.. new[] { "As I Lay Dying", "The Devil Wears Prada", "Blessthefall", "Snoop Dogg", "Ice Cube", "Miles Davis", "ABBA", "Queen" }.Select((p, i) => Track(i + 1, p, $"t{i}"))];
        List<string> First(string last)
        {
            memory.Last = (last, 99);
            return Enumerable.Range(0, 200).Select(seed => Radio.PickTracks(pool, memory, 1, Now, new Random(seed), fitting: true)[0].Performer).ToList();
        }
        var metal = First("Architects");
        var rap = First("Eminem");
        Assert.True(metal.Count(p => p is "As I Lay Dying" or "The Devil Wears Prada" or "Blessthefall") > 150);
        Assert.True(rap.Count(p => p is "Snoop Dogg" or "Ice Cube") > 1.5 * metal.Count(p => p is "Snoop Dogg" or "Ice Cube"));
        Assert.DoesNotContain("ABBA", metal.Concat(rap));
        Assert.DoesNotContain("Miles Davis", metal.Concat(rap));
    }

    [Fact]
    public void AnUnknownBandSoundsLikeItsNeighbours()
    {
        var memory = new RadioMemory { Favorites = ["Architects", "August Burns Red", "Miss May I"] };
        Radio.Meet(memory, 1, ["As I Lay Dying", "The Devil Wears Prada", "Blessthefall", "Alesana", "We Came As Romans/Guest", "Nobody Known"]);
        Radio.Meet(memory, 2, ["ABBA", "Boney M.", "Madonna", "Britney Spears", "Lady Gaga"]);
        Radio.Meet(memory, 3, ["ABBA"]);
        var sound = new RadioSound(memory, Now);

        Assert.Equal(5, memory.Neighbours[1].Count);
        Assert.True(sound.Fit(sound.Of("Nobody Known", 1)) > 1);
        Assert.True(sound.Fit(sound.Of("Nobody Known", 2)) < 0.45);
        Assert.Equal(1, sound.Fit(sound.Of("Nobody Known", 3))); // One neighbour says nothing.
        Assert.Equal(1, new RadioSound(new RadioMemory(), Now).Fit(sound.Of("ABBA", 1))); // Nothing liked yet: anything goes.
    }

    [Fact]
    public void WhenAllHasPlayedPerformersStillRest()
    {
        var memory = new RadioMemory();
        var pool = Enumerable.Range(0, 240).Select(i => Track(i % 5, $"Band{i % 24}", $"t{i}")).ToList();
        foreach (var track in pool)
            Radio.Remember(memory, track.Song);
        var heard = new List<string>();
        for (var step = 0; step < 60; step++)
        {
            var picked = Radio.WhenLittle.Select(w => Radio.PickTracks(pool, memory, 5, Now, new Random(step), w.Songs, w.Strict)).First(p => p.Count > 0);
            foreach (var track in picked)
            {
                Radio.Remember(memory, track.Song);
                heard.Add(track.Performer);
            }
        }
        for (var i = 0; i < heard.Count; i++)
            Assert.DoesNotContain(heard[i], heard.Skip(i + 1).Take(15));
    }

    [Fact]
    public void ALikeCanBeTakenBack()
    {
        var memory = new RadioMemory();
        Radio.Learn(memory, 1, "Queen", RadioReaction.Liked, Now, 3);
        Radio.Learn(memory, 1, "Queen", RadioReaction.Liked, Now.AddHours(1), -3);

        Assert.Equal(1, Radio.Taste(memory.Channels[1], Now.AddHours(1)), 3);
        Assert.True(memory.Performers["queen"].Liked >= 0); // It has faded a little in between.
    }

    [Fact]
    public void LikedMusicComesMoreOftenAndPerformersTakeTurns()
    {
        var memory = new RadioMemory();
        for (var i = 0; i < 10; i++)
        {
            Radio.Learn(memory, 1, "Good", RadioReaction.Liked, Now);
            Radio.Learn(memory, 2, "Bad", RadioReaction.Skipped, Now);
        }
        var pool = Enumerable.Range(0, 50).SelectMany(i => new[] { Track(1, "Good", $"g{i}"), Track(2, "Bad", $"b{i}") }).ToList();
        var first = Enumerable.Range(0, 200).Count(seed => Radio.PickTracks(pool, memory, 1, Now, new Random(seed))[0].Performer == "Good");
        Assert.InRange(first, 190, 200);

        var even = Radio.PickTracks(Enumerable.Range(0, 40).Select(i => Track(i % 4 + 1, $"P{i % 4}", $"t{i}")).ToList(), new RadioMemory(), 20, Now, new Random(5));
        Assert.InRange(even.Zip(even.Skip(1)).Count(p => p.First.Performer == p.Second.Performer), 0, 2);
    }

    [Fact]
    public void AChosenPerformerComesMoreOftenUntilItIsSkipped()
    {
        var memory = new RadioMemory();
        Radio.SetFavorite(memory, "Queen", true);
        Radio.SetFavorite(memory, "queen", true);
        Assert.Equal("queen", Assert.Single(memory.Favorites));

        Assert.True(Radio.PerformerTaste(memory, "Queen", Now) > 1.5);
        Assert.Equal(Radio.PerformerTaste(memory, "Queen", Now), Radio.PerformerTaste(memory, "Queen", Now.AddYears(1)), 5);
        Assert.True(Radio.PerformerTaste(memory, "David Bowie & Queen", Now) > 1.5);
        Assert.Equal(1, Radio.PerformerTaste(memory, "ABBA", Now));

        for (var i = 0; i < 8; i++)
            Radio.Learn(memory, 0, "Queen", RadioReaction.Skipped, Now);
        Assert.True(Radio.PerformerTaste(memory, "Queen", Now) < 1);
        Radio.SetFavorite(memory, "Queen", false);
        Assert.Empty(memory.Favorites);
        Assert.True(Radio.PerformerTaste(memory, "Queen", Now) < 0.3); // What was learned stays.
    }

    [Fact]
    public void ChosenPerformersAreLookedForHalfOfTheTime()
    {
        var memory = new RadioMemory { Favorites = ["Queen", "ABBA"] };
        for (var i = 0; i < 30; i++)
            Radio.Learn(memory, 0, "ABBA", RadioReaction.Skipped, Now);
        var picked = Enumerable.Range(0, 400).Select(seed => Radio.PickFavorite(memory, Now, new Random(seed))).ToList();
        Assert.InRange(picked.Count(p => p is null), 150, 250);
        Assert.True(picked.Count(p => p == "Queen") > 5 * picked.Count(p => p == "ABBA"));
        Assert.All(Enumerable.Range(0, 50), seed => Assert.NotNull(Radio.PickFavorite(memory, Now, new Random(seed), always: true)));
        Assert.All(Enumerable.Range(0, 50), seed => Assert.Equal("ABBA", Radio.PickFavorite(memory, Now, new Random(seed), always: true, chance: f => f == "ABBA" ? 1 : 0)));
        Assert.True(Radio.IsByFavorite(memory, "Queen feat. David Bowie"));
        Assert.False(Radio.IsByFavorite(memory, "Queensryche"));
        Assert.Null(Radio.PickFavorite(new RadioMemory(), Now, new Random(1)));
    }

    [Fact]
    public void ChannelsOfAChosenPerformerComeAndGoWithTheChoice()
    {
        var memory = new RadioMemory { Known = [new(1, "own", true, 5), new(3, "similar", false, 1)], Favorites = ["ABBA", "Queen"] };
        Assert.Equal("Queen", Radio.NextToSearch(memory, Now));
        Radio.Found(memory, "Queen", [new(2, "Queen library", false, 1, 7, Performer: "Queen"), new(3, "similar", false, 1, Performer: "Queen")], Now);
        Assert.Equal([1, 3, 2], memory.Known.Select(c => c.Id));
        Assert.Equal("ABBA", Radio.NextToSearch(memory, Now));
        Radio.Found(memory, "ABBA", [], Now);
        Assert.Null(Radio.NextToSearch(memory, Now));
        Assert.NotNull(Radio.NextToSearch(memory, Now.AddDays(15)));

        var own = memory.Known[0];
        Assert.Equal(2, Radio.ChannelFor(memory, "queen", null, own, new Random(1)).Id);
        Assert.Equal(1, Radio.ChannelFor(memory, "ABBA", null, own, new Random(1)).Id);
        Assert.Equal(3, Radio.ChannelFor(memory, "ABBA", new HashSet<long> { 3, 77 }, own, new Random(1)).Id);
        memory.Mode = RadioMode.Own;
        Assert.Equal(1, Radio.ChannelFor(memory, "Queen", null, own, new Random(1)).Id);
        memory.Mode = RadioMode.Mixed;
        memory.Muted.Add(2);
        Assert.Equal(1, Radio.ChannelFor(memory, "Queen", null, own, new Random(1)).Id);

        Assert.Equal([1, 2], Radio.WithPerformers(memory, [own]).Select(c => c.Id));
        Radio.SetFavorite(memory, "Queen", false);
        Assert.Equal([1, 3], memory.Known.Select(c => c.Id));
        Radio.Found(memory, "Queen", [new(2, "late", false, 1, Performer: "Queen")], Now); // The answer came after the choice was taken back.
        Assert.Equal(2, memory.Known.Count);
    }

    [Fact]
    public void TheModeChoosesChannels()
    {
        RadioChannel Own(long id) => new(id, "own", true, 50);
        RadioChannel Other(long id) => new(id, "new", false, 1);
        var memory = new RadioMemory { Known = [Own(1), Own(2), .. Enumerable.Range(10, 40).Select(i => Other(i)), new(99, "empty", false, 9, HasNoMusic: true)], Muted = [2] };
        List<RadioChannel> Pick(RadioMode mode, int seed)
        {
            memory.Mode = mode;
            return Radio.PickChannels(memory, 1, Now, new Random(seed));
        }

        Assert.All(Enumerable.Range(0, 30), seed => Assert.Equal(1, Pick(RadioMode.Own, seed)[0].Id));
        Assert.All(Enumerable.Range(0, 30), seed => Assert.False(Pick(RadioMode.New, seed)[0].IsOwn));
        Assert.InRange(Enumerable.Range(0, 400).Count(seed => Pick(RadioMode.Mixed, seed)[0].IsOwn), 150, 250);
        Assert.DoesNotContain(99L, Enumerable.Range(0, 100).Select(seed => Pick(RadioMode.New, seed)[0].Id));
        memory.Failed.Add(1);
        Assert.Empty(Pick(RadioMode.Own, 1));
        memory.Failed.Clear();
        memory.Muted.Add(1);
        Assert.Empty(Pick(RadioMode.Own, 1));
    }

    [Fact]
    public void ARandomStartIsAServerMessage()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var start = Radio.RandomStart(500L << 20, new Random(seed));
            Assert.InRange(start, 0, 500L << 20);
            Assert.Equal(0, start % (1 << 20));
        }
        Assert.Equal(0, Radio.RandomStart(0, new Random(1)));
    }

    [Theory]
    [InlineData(96, 500, true)]
    [InlineData(26, 5000, false)] // News with a song now and then.
    [InlineData(2, 2, false)]
    [InlineData(3, 3, true)]
    public void AMusicChannelPostsMusicOften(int songs, int posts, bool expected) =>
        Assert.Equal(expected, Radio.IsMusicChannel(songs, (10_000L + posts) << 20, 10_001L << 20));

    [Fact]
    public void SongsAreCountedByChannel()
    {
        var (channels, next) = Radio.ReadMusic(JsonDocument.Parse("""
            {"next_offset":"n","messages":[
              {"id":5,"chat_id":-1,"content":{"@type":"messageAudio","audio":{"duration":200,"performer":"Queen"}}},
              {"id":9,"chat_id":-1,"content":{"@type":"messageAudio","audio":{"duration":100,"performer":"","file_name":"Queen - One.mp3"}}},
              {"id":4,"chat_id":-3,"content":{"@type":"messageAudio","audio":{"duration":100,"performer":"<unknown>","file_name":"AUDIO-2023.mp3"}}},
              {"id":3,"chat_id":-2,"content":{"@type":"messageAudio","audio":{"duration":5000}}},
              {"id":3,"chat_id":-2,"content":{"@type":"messageText"}}]}
            """).RootElement);
        Assert.Equal([(-1L, 2, 9L, 5L)], channels);
        Assert.Equal("n", next);
    }

    [Fact]
    public void MemorySurvivesARestartAndADamagedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var memory = new RadioMemory { Mode = RadioMode.New, Muted = [-5], Known = [new(-1, "Музыка", true, 3, 7)], FoundAt = Now };
            Radio.Learn(memory, -1, "Queen", RadioReaction.Liked, Now);
            Radio.SetFavorite(memory, "Queen", true);
            Radio.Remember(memory, "queen|x");
            memory.Failed.Add(-1);
            memory.Save(path);

            var loaded = RadioMemory.Load(path);
            Assert.Equal((RadioMode.New, 1.0, "queen|x", memory.Known[0]), (loaded.Mode, loaded.Channels[-1].Liked, loaded.Recent[0], loaded.Known[0]));
            Assert.Contains(-5L, loaded.Muted);
            Assert.Equal(["Queen"], loaded.Favorites);
            Assert.Empty(loaded.Failed);
            File.WriteAllText(path, "{");
            Assert.Empty(RadioMemory.Load(path).Known);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
