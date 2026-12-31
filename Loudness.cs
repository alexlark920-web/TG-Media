using System.Text.Json;
using System.Text.Json.Serialization;

namespace TExplorer;

/// <summary>How loud a track sounds as a whole, in LUFS, by the recommendation ITU-R BS.1770.</summary>
internal sealed class LoudnessMeter
{
    private const double Silence = -70, BelowAverage = -10; // Pauses must not make a track look quieter than it is.

    private readonly int _channels;
    private readonly int _step; // Frames in 100 ms.
    private readonly (double B0, double B1, double B2, double A1, double A2) _shelf, _highPass;
    private readonly double[] _state;
    private readonly List<double> _steps = [];
    private double _sum;
    private int _frames;

    public LoudnessMeter(int sampleRate, int channels)
    {
        _channels = channels;
        _step = Math.Max(1, sampleRate / 10);
        _state = new double[channels * 4];

        // The ear: high tones sound louder, very low ones are hardly heard.
        var (k, q) = (Math.Tan(Math.PI * 1681.974450955533 / sampleRate), 0.7071752369554196);
        var high = Math.Pow(10, 3.999843853973347 / 20);
        var middle = Math.Pow(high, 0.4996667741545416);
        var a0 = 1 + k / q + k * k;
        _shelf = ((high + middle * k / q + k * k) / a0, 2 * (k * k - high) / a0, (high - middle * k / q + k * k) / a0, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
        (k, q) = (Math.Tan(Math.PI * 38.13547087602444 / sampleRate), 0.5003270373238773);
        a0 = 1 + k / q + k * k;
        _highPass = (1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
    }

    /// <param name="samples">Whole frames, channel by channel, from -1 to 1.</param>
    public void Add(ReadOnlySpan<float> samples)
    {
        for (var i = 0; i + _channels <= samples.Length; i += _channels)
        {
            for (var c = 0; c < _channels; c++)
            {
                var y = Filter(_highPass, Filter(_shelf, samples[i + c], c * 4), c * 4 + 2);
                _sum += y * y;
            }
            if (++_frames < _step)
                continue;
            _steps.Add(_sum / _step);
            (_sum, _frames) = (0, 0);
        }
    }

    private double Filter(in (double B0, double B1, double B2, double A1, double A2) f, double x, int at)
    {
        var y = f.B0 * x + _state[at];
        _state[at] = f.B1 * x - f.A1 * y + _state[at + 1];
        _state[at + 1] = f.B2 * x - f.A2 * y;
        return y;
    }

    /// <returns>Null for silence and for less than half a second of sound.</returns>
    public double? Result()
    {
        var blocks = new List<double>();
        for (var i = 3; i < _steps.Count; i++)
            blocks.Add((_steps[i] + _steps[i - 1] + _steps[i - 2] + _steps[i - 3]) / 4);
        blocks.RemoveAll(b => Loudness(b) <= Silence);
        if (blocks.Count == 0)
            return null;
        var gate = Loudness(blocks.Average()) + BelowAverage;
        return Loudness(blocks.Where(b => Loudness(b) > gate).Average());
    }

    private static double Loudness(double energy) => energy <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(energy);
}

/// <summary>Makes tracks from different sources sound equally loud.</summary>
internal static class LevelVolume
{
    public const double Target = -14; // LUFS, the level of the large music services.
    public const double Typical = -10; // Of today's music, until the track is measured.
    private const double MostGain = 2; // A whisper is not turned into noise.

    /// <summary>
    /// What to set in the player. It can only make a file quieter, so loud tracks come down to the target, and quiet ones
    /// are raised as far as the user's volume leaves room. This way nothing is ever distorted.
    /// </summary>
    public static double For(double volume, double loudness) =>
        Math.Clamp(volume * Math.Min(MostGain, Math.Pow(10, (Target - loudness) / 20)), 0, 1);
}

/// <summary>The measured tracks. They stay on this PC, so that each is measured once.</summary>
internal sealed class LoudnessMemory(string path)
{
    private const int Limit = 5000;

    private readonly Dictionary<string, double> _tracks = Load(path);

    public double? Find(string track) => _tracks.TryGetValue(track, out var loudness) ? loudness : null;

    public void Add(string track, double loudness)
    {
        if (_tracks.Count >= Limit)
        {
            foreach (var old in _tracks.Keys.Take(Limit / 5).ToList())
                _tracks.Remove(old);
        }
        _tracks[track] = Math.Round(loudness, 1);
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(_tracks, LoudnessJsonContext.Default.DictionaryStringDouble));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It will be measured again.
        }
    }

    /// <summary>The names of the tracks belong to the account.</summary>
    public void Forget()
    {
        _tracks.Clear();
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, double> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), LoudnessJsonContext.Default.DictionaryStringDouble) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}

[JsonSerializable(typeof(Dictionary<string, double>))]
internal sealed partial class LoudnessJsonContext : JsonSerializerContext;
