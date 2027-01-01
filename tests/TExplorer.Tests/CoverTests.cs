using System.Text;
using System.Text.Json;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Xunit;

namespace TExplorer.Tests;

public class CoverTests
{
    [Theory]
    [InlineData(460, 320, 240, true)] // 900×640 with its playlist.
    [InlineData(780, 500, 360, true)] // 1440×900 and more: never larger than the source is sharp.
    [InlineData(200, 500, 200, true)] // A narrow stage.
    [InlineData(460, 196, 120, true)]
    [InlineData(460, 190, 128, false)] // The line under the title goes first.
    [InlineData(460, 170, 0, false)] // Then the cover.
    public void TheCoverTakesTheFreeHeight(double width, double height, double side, bool showsDetails) =>
        Assert.Equal((side, showsDetails), Covers.Fit(width, height, 44, 20));

    [Theory]
    [InlineData("""{"external_album_covers":[{"width":100,"file":{"id":7}},{"width":600,"file":{"id":8}},{"width":300,"file":{"id":9}}]}""", 8)]
    [InlineData("""{"external_album_covers":[{"file":{"id":7}}]}""", 7)]
    [InlineData("""{"external_album_covers":[{"width":600},{"width":100,"file":{"id":7}},null]}""", 7)]
    [InlineData("""{"external_album_covers":[]}""", 0)]
    [InlineData("""{"external_album_covers":null}""", 0)]
    [InlineData("{}", 0)]
    public void TheWidestCoverIsTaken(string audio, int fileId)
    {
        using var json = JsonDocument.Parse(audio);
        Assert.Equal(fileId, Covers.LargestFileId(json.RootElement));
    }

    [Fact]
    public async Task ThePictureInsideATrackIsFound()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"cover {Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var wav = Path.Combine(folder, "a.wav");
            await using (var writer = new BinaryWriter(File.Create(wav)))
            {
                writer.Write("RIFF"u8);
                writer.Write(36 + 88_200);
                writer.Write("WAVEfmt "u8);
                foreach (var part in new[] { 16, 1 | 1 << 16, 44_100, 88_200, 2 | 16 << 16 })
                    writer.Write(part);
                writer.Write("data"u8);
                writer.Write(88_200);
                writer.Write(new byte[88_200]);
            }
            var plain = await (await StorageFolder.GetFolderFromPathAsync(folder)).CreateFileAsync("без обложки.mp3");
            var work = await new MediaTranscoder().PrepareFileTranscodeAsync(await StorageFile.GetFileFromPathAsync(wav), plain, MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High));
            await work.TranscodeAsync();

            var with = Path.Combine(folder, "с обложкой.mp3");
            File.WriteAllBytes(with, [.. Tag(await PictureAsync(500), "Альбом"), .. File.ReadAllBytes(plain.Path)]);

            Assert.Null(await Covers.InFileAsync(plain.Path, 360));
            using var cover = await Covers.InFileAsync(with, 360);
            Assert.NotNull(cover);
            Assert.Equal("Альбом", await Covers.AlbumInFileAsync(with));
            Assert.Equal("", await Covers.AlbumInFileAsync(plain.Path));
            Assert.Equal("", await Covers.AlbumInFileAsync(Path.Combine(folder, "нет такого.mp3")));
            Assert.True(cover.OriginalWidth >= 360, $"{cover.OriginalWidth}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<byte[]> PictureAsync(uint side)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, stream);
        var pixels = new byte[side * side * 4];
        Array.Fill(pixels, (byte)200);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, side, side, 96, 96, pixels);
        await encoder.FlushAsync();
        using var copy = new MemoryStream();
        stream.Seek(0);
        await stream.AsStreamForRead().CopyToAsync(copy);
        return copy.ToArray();
    }

    // ID3v2.3 with one front cover.
    [Theory]
    [InlineData("Band", "Album", "Band · Album")]
    [InlineData("Band", "", "Band")]
    [InlineData("", "Album", "Album")]
    [InlineData("Band", "song", "Band")] // A single named after its song.
    [InlineData("", "", "")]
    public void TheLineUnderTheTitle(string performer, string album, string line) =>
        Assert.Equal(line, Covers.AuthorLine(performer, album, "Song"));

    private static byte[] Tag(byte[] picture, string album)
    {
        byte[] body = [0, .. Encoding.ASCII.GetBytes("image/jpeg"), 0, 3, 0, .. picture];
        byte[] Frame(string name, byte[] body) => [.. Encoding.ASCII.GetBytes(name), (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length, 0, 0, .. body];
        byte[] frame = [.. Frame("TALB", [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes(album)]), .. Frame("APIC", body)];
        var n = frame.Length;
        return [.. "ID3"u8, 3, 0, 0, (byte)(n >> 21 & 127), (byte)(n >> 14 & 127), (byte)(n >> 7 & 127), (byte)(n & 127), .. frame];
    }
}
