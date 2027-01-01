using System.IO.Compression;
using System.Text;
using Xunit;

namespace TExplorer.Tests;

public sealed class SpotifyImportTests
{
    private static MemoryStream Zip(params (string Name, string Json)[] files)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, json) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(json));
            }
        }
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void CountsPlaysLikesAndFollowedArtists()
    {
        using var zip = Zip(
            ("Spotify Account Data/StreamingHistory_music_0.json", """
                [{"artistName":"Muse","trackName":"a","msPlayed":200000},
                 {"artistName":"Muse","trackName":"b","msPlayed":200000},
                 {"artistName":"Queen","trackName":"c","msPlayed":200000}]
                """),
            ("Spotify Account Data/YourLibrary.json", """
                {"tracks":[{"artist":"Queen","track":"c"}],"artists":[{"name":"Björk"}]}
                """));

        var artists = SpotifyImport.Read(zip);

        Assert.Equal(["Björk", "Queen", "Muse"], artists.Select(a => a.Name));
        Assert.Equal(new SpotifyArtist("Queen", 1, 1, false), artists[1]);
        Assert.True(artists[0].IsFollowed);
    }

    [Fact]
    public void LeavesOutSkippedSongsAndPodcasts()
    {
        using var zip = Zip(
            ("StreamingHistory0.json", """[{"artistName":"Muse","msPlayed":29999}]"""),
            ("StreamingHistory_podcast_0.json", """[{"artistName":"Some Show","msPlayed":900000}]"""));

        Assert.Empty(SpotifyImport.Read(zip));
    }

    [Fact]
    public void ReadsTheExtendedHistory()
    {
        using var zip = Zip(("Streaming_History_Audio_2025_1.json", """
            [{"ms_played":60000,"master_metadata_album_artist_name":"Muse"},
             {"ms_played":60000,"master_metadata_album_artist_name":null}]
            """));

        Assert.Equal(new SpotifyArtist("Muse", 1, 0, false), Assert.Single(SpotifyImport.Read(zip)));
    }

    [Fact]
    public void JoinsTwoSpellingsOfOneArtist()
    {
        using var zip = Zip(("YourLibrary.json", """{"tracks":[{"artist":"MUSE"},{"artist":"Muse "}]}"""));

        Assert.Equal(2, Assert.Single(SpotifyImport.Read(zip)).Liked);
    }

    [Fact]
    public void AnArchiveWithoutMusicIsEmpty()
    {
        using var zip = Zip(("Userdata.json", """{"username":"someone"}"""));

        Assert.Empty(SpotifyImport.Read(zip));
    }

    [Fact]
    public void RefusesDamagedFiles()
    {
        using var zip = Zip(("YourLibrary.json", "{"));
        Assert.Throws<InvalidDataException>(() => SpotifyImport.Read(zip));

        using var notZip = new MemoryStream("hello"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => SpotifyImport.Read(notZip));
    }
}
