using System.Buffers.Binary;

namespace Jarvis.Core.Audio;

public static class AudioLevel
{
    /// <summary>Root-mean-square loudness of 16-bit little-endian PCM, from 0 (silence) to 1 (full scale).</summary>
    public static float Rms(ReadOnlySpan<byte> pcm16)
    {
        var samples = pcm16.Length / 2;
        if (samples == 0) return 0;
        double sum = 0;
        for (var i = 0; i < samples; i++)
        {
            double s = BinaryPrimitives.ReadInt16LittleEndian(pcm16[(i * 2)..]) / 32768.0;
            sum += s * s;
        }
        return (float)Math.Sqrt(sum / samples);
    }
}

public static class WavFile
{
    public const int HeaderSize = 44;

    /// <summary>A complete PCM .wav file (16-bit).</summary>
    public static byte[] Build(ReadOnlySpan<byte> pcm16, int sampleRate, short channels = 1)
    {
        var bytes = new byte[HeaderSize + pcm16.Length];
        var span = bytes.AsSpan();
        const short bits = 16;
        var blockAlign = (short)(channels * bits / 8);
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + pcm16.Length);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], bits);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], pcm16.Length);
        pcm16.CopyTo(span[HeaderSize..]);
        return bytes;
    }
}

public static class ToneGenerator
{
    /// <summary>A short chime as a .wav file: each note is (frequency Hz, length ms), with soft edges so it doesn't click.</summary>
    public static byte[] Build(IReadOnlyList<(double Hz, int Ms)> notes, float volume, int sampleRate = 22050)
    {
        volume = Math.Clamp(volume, 0f, 1f);
        var total = notes.Sum(n => n.Ms) * sampleRate / 1000;
        var pcm = new byte[total * 2];
        var fade = sampleRate * 6 / 1000;
        var offset = 0;
        foreach (var (hz, ms) in notes)
        {
            var count = ms * sampleRate / 1000;
            for (var i = 0; i < count && offset + i < total; i++)
            {
                var envelope = Math.Min(1.0, Math.Min(i, count - 1 - i) / (double)Math.Max(1, fade));
                var value = Math.Sin(2 * Math.PI * hz * i / sampleRate) * envelope * volume;
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((offset + i) * 2), (short)(value * short.MaxValue));
            }
            offset += count;
        }
        return WavFile.Build(pcm, sampleRate);
    }

    public static byte[] Start(float volume) => Build([(660, 70), (880, 90)], volume);
    public static byte[] Stop(float volume) => Build([(880, 70), (660, 90)], volume);
    public static byte[] Error(float volume) => Build([(330, 120), (0, 40), (330, 120)], volume);
}
