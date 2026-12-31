using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Xunit;

namespace TExplorer.Tests;

public class LoudnessTests
{
    private static float[] Tone(double decibel, int rate, int channels, double seconds, double hertz = 997)
    {
        var samples = new float[(int)(rate * seconds) * channels];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (float)(Math.Pow(10, decibel / 20) * Math.Sin(2 * Math.PI * hertz * (i / channels) / rate));
        return samples;
    }

    private static double? Measure(int rate, int channels, params float[][] parts)
    {
        var meter = new LoudnessMeter(rate, channels);
        foreach (var part in parts)
            meter.Add(part);
        return meter.Result();
    }

    [Theory] // The reference signals of EBU Tech 3341: a stereo tone of -23 dBFS is -23 LUFS.
    [InlineData(48_000, -23)]
    [InlineData(48_000, -33)]
    [InlineData(44_100, -23)]
    [InlineData(22_050, -23)]
    public void ATestToneHasItsKnownLoudness(int rate, double decibel) => Assert.Equal(decibel, Measure(rate, 2, Tone(decibel, rate, 2, 5))!.Value, 0.1);

    [Fact]
    public void QuietPartsAndPausesDoNotCount()
    {
        Assert.Equal(-23, Measure(48_000, 2, Tone(-36, 48_000, 2, 10), Tone(-23, 48_000, 2, 60), Tone(-36, 48_000, 2, 10))!.Value, 0.1);
        Assert.Equal(-23, Measure(48_000, 2, Tone(-23, 48_000, 2, 10), new float[48_000 * 2 * 20])!.Value, 0.1);
        Assert.Null(Measure(48_000, 2, new float[48_000 * 4]));
        Assert.Null(Measure(48_000, 2));
    }

    [Fact]
    public void LoudTracksComeDownAndQuietOnesRiseWhileThereIsRoom()
    {
        Assert.Equal(0.5, LevelVolume.For(1, LevelVolume.Target + 6.02), 0.001);
        Assert.Equal(1, LevelVolume.For(1, LevelVolume.Target - 5));
        Assert.Equal(0.8, LevelVolume.For(0.4, -60), 0.001); // Never more than twice.
        Assert.Equal(0, LevelVolume.For(0, -10));
        // At half volume a loud and a quiet track sound the same.
        Assert.Equal(-8 + 20 * Math.Log10(LevelVolume.For(0.5, -8)), -18 + 20 * Math.Log10(LevelVolume.For(0.5, -18)), 0.001);
    }

    [Fact]
    public async Task FilesOfEveryUsualKindAreMeasured()
    {
        var folder = Directory.CreateTempSubdirectory("Громкость ").FullName;
        try
        {
            var source = Path.Combine(folder, "тон.wav");
            await using (var writer = new BinaryWriter(File.Create(source)))
            {
                var samples = Tone(-20, 44_100, 2, 4);
                writer.Write("RIFF"u8);
                writer.Write(36 + samples.Length * 2);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)2);
                writer.Write(44_100);
                writer.Write(44_100 * 4);
                writer.Write((short)4);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(samples.Length * 2);
                foreach (var sample in samples)
                    writer.Write((short)(sample * 32767));
            }
            Assert.Equal(-20, AudioFile.Measure(source, default)!.Value, 0.2);

            var to = await StorageFolder.GetFolderFromPathAsync(folder);
            foreach (var (name, profile) in new[]
            {
                ("a.mp3", MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High)),
                ("a.m4a", MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High)),
                ("a.flac", MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High))
            })
            {
                var target = await to.CreateFileAsync(name);
                var work = await new MediaTranscoder().PrepareFileTranscodeAsync(await StorageFile.GetFileFromPathAsync(source), target, profile);
                Assert.True(work.CanTranscode, name);
                await work.TranscodeAsync();
                var loudness = AudioFile.Measure(target.Path, default);
                Assert.True(loudness is > -20.7 and < -19.3, $"{name}: {loudness}");
            }

            var broken = Path.Combine(folder, "broken.mp3");
            File.WriteAllText(broken, "not music");
            Assert.Null(AudioFile.Measure(broken, default));
            Assert.Null(AudioFile.Measure(Path.Combine(folder, "missing.mp3"), default));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void MeasuredTracksAreRemembered()
    {
        var path = Path.Combine(Path.GetTempPath(), $"loudness-{Guid.NewGuid():N}.json");
        try
        {
            var memory = new LoudnessMemory(path);
            memory.Add("1/2", -9.876);
            Assert.Equal(-9.9, new LoudnessMemory(path).Find("1/2"));
            Assert.Null(new LoudnessMemory(path).Find("1/3"));
            memory.Forget();
            Assert.Null(memory.Find("1/2"));
            Assert.False(File.Exists(path));
            File.WriteAllText(path, "{");
            Assert.Null(new LoudnessMemory(path).Find("1/2"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
