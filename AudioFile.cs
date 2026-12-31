using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TExplorer;

/// <summary>Reads the sound of a file through Media Foundation, the decoders of Windows that the player uses too.</summary>
internal static unsafe class AudioFile
{
    private const uint FirstAudio = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE;
    private const uint ErrorFlag = 1, EndFlag = 2, FormatFlag = 0x20;
    private const int LongestMinutes = 10; // Enough of a mix of several hours.

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71"), Float = new("00000003-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), Bits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

    /// <returns>LUFS, or null when Windows cannot read the file or there is nothing to hear in it.</returns>
    public static double? Measure(string path, CancellationToken ct)
    {
        if (MFStartup(0x00020070, 0) < 0)
            return null;
        nint reader = 0;
        try
        {
            return MFCreateSourceReaderFromURL(path, 0, out reader) < 0 ? null : Measure(reader, ct);
        }
        finally
        {
            Release(reader);
            _ = MFShutdown();
        }
    }

    private static double? Measure(nint reader, CancellationToken ct)
    {
        // Without this the reader also decodes the cover of the album.
        _ = ((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Method(reader, 4))(reader, AllStreams, 0);
        _ = ((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Method(reader, 4))(reader, FirstAudio, 1);
        if (Format(reader) is not var (rate, channels, bits, isFloat))
            return null;

        var meter = new LoudnessMeter(rate, channels);
        var samples = Array.Empty<float>();
        long read = 0;
        while (read < (long)rate * 60 * LongestMinutes)
        {
            ct.ThrowIfCancellationRequested();
            uint index, flags;
            long time;
            nint sample = 0, buffer = 0;
            try
            {
                if (((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Method(reader, 9))(reader, FirstAudio, 0, &index, &flags, &time, &sample) < 0 ||
                    (flags & (ErrorFlag | EndFlag | FormatFlag)) != 0)
                    break;
                if (sample == 0)
                    continue;
                byte* data;
                uint most, length;
                if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(sample, 41))(sample, &buffer) < 0 ||
                    ((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Method(buffer, 3))(buffer, &data, &most, &length) < 0)
                    break;
                var bytes = new ReadOnlySpan<byte>(data, (int)length);
                var count = bytes.Length / (bits / 8);
                if (samples.Length < count)
                    samples = new float[count];
                for (var i = 0; i < count; i++)
                {
                    samples[i] = bits switch
                    {
                        16 => BinaryPrimitives.ReadInt16LittleEndian(bytes[(i * 2)..]) / 32768f,
                        24 => ((bytes[i * 3] << 8 | bytes[i * 3 + 1] << 16 | bytes[i * 3 + 2] << 24) >> 8) / 8388608f,
                        _ => isFloat ? BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * 4)..]) : BinaryPrimitives.ReadInt32LittleEndian(bytes[(i * 4)..]) / 2147483648f
                    };
                }
                _ = ((delegate* unmanaged[Stdcall]<nint, int>)Method(buffer, 4))(buffer);
                meter.Add(samples.AsSpan(0, count));
                read += count / channels;
            }
            finally
            {
                Release(buffer);
                Release(sample);
            }
        }
        return meter.Result();
    }

    private static (int Rate, int Channels, int Bits, bool IsFloat)? Format(nint reader)
    {
        foreach (var subtype in new[] { Float, Pcm })
        {
            nint wanted = 0, actual = 0;
            try
            {
                if (MFCreateMediaType(out wanted) < 0)
                    return null;
                SetGuid(wanted, MajorType, Audio);
                SetGuid(wanted, Subtype, subtype);
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Method(reader, 7))(reader, FirstAudio, 0, wanted) < 0 ||
                    ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(reader, 6))(reader, FirstAudio, &actual) < 0)
                    continue;
                var (rate, channels, bits) = (Number(actual, Rate), Number(actual, Channels), Number(actual, Bits));
                if (rate > 0 && channels > 0 && (bits == 32 || subtype == Pcm && bits is 16 or 24))
                    return (rate, channels, bits, subtype == Float);
            }
            finally
            {
                Release(actual);
                Release(wanted);
            }
        }
        return null;
    }

    private static void SetGuid(nint type, Guid key, Guid value) =>
        _ = ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Method(type, 24))(type, &key, &value);

    private static int Number(nint type, Guid key)
    {
        uint value;
        return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Method(type, 7))(type, &key, &value) < 0 ? 0 : (int)value;
    }

    private static nint Method(nint com, int index) => (*(nint**)com)[index];

    private static void Release(nint com)
    {
        if (com != 0)
            Marshal.Release(com);
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string path, nint attributes, out nint reader);
}
