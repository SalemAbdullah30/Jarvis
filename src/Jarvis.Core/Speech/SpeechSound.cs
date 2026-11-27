using System.Text;

namespace Jarvis.Core.Speech;

/// <summary>Sound for the human touches in speech: silence, clean joins, and a real breath recording.</summary>
public static class SpeechSound
{
    /// <summary>
    /// Reads a 16-bit PCM WAV (mono or stereo, any sample rate) and returns it at <paramref name="targetRate"/>,
    /// eased at both ends and scaled to a quiet, comfortable level. Null if it isn't a usable WAV.
    /// Generated noise was tried first and sounded like hiss, so breaths come from a real recording only.
    /// </summary>
    public static short[]? LoadWav(byte[] wav, int targetRate)
    {
        if (targetRate <= 0 || wav.Length < 44) return null;
        if (Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE") return null;
        int format = 0, channels = 0, rate = 0, bits = 0, dataAt = -1, dataLen = 0;
        var pos = 12;
        while (pos + 8 <= wav.Length)
        {
            var id = Encoding.ASCII.GetString(wav, pos, 4);
            var size = BitConverter.ToInt32(wav, pos + 4);
            if (size < 0) return null;
            var body = pos + 8;
            if (id == "fmt " && body + 16 <= wav.Length)
            {
                format = BitConverter.ToInt16(wav, body);
                channels = BitConverter.ToInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToInt16(wav, body + 14);
            }
            else if (id == "data")
            {
                dataAt = body;
                dataLen = Math.Min(size, wav.Length - body);
                break;
            }
            pos = body + size + (size & 1);
        }
        if (dataAt < 0 || format != 1 || bits != 16 || channels is < 1 or > 2 || rate <= 0) return null;

        var frames = dataLen / (2 * channels);
        if (frames == 0) return null;
        var mono = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            double sum = 0;
            for (var c = 0; c < channels; c++) sum += BitConverter.ToInt16(wav, dataAt + (f * channels + c) * 2);
            mono[f] = sum / channels;
        }

        // straight-line resample to the voice's rate
        var outLength = (int)Math.Max(1, (long)frames * targetRate / rate);
        var values = new double[outLength];
        double peak = 0;
        for (var i = 0; i < outLength; i++)
        {
            var src = i * (double)rate / targetRate;
            var at = (int)src;
            var frac = src - at;
            var a = mono[Math.Min(at, frames - 1)];
            var b = mono[Math.Min(at + 1, frames - 1)];
            values[i] = a + (b - a) * frac;
            peak = Math.Max(peak, Math.Abs(values[i]));
        }
        if (peak < 1) return null; // silent file

        var gain = 0.15 * short.MaxValue / peak;
        var samples = new short[outLength];
        for (var i = 0; i < outLength; i++) samples[i] = (short)Math.Clamp(values[i] * gain, short.MinValue, short.MaxValue);
        Ease(samples, targetRate);
        return samples;
    }

    public static short[] Silence(int ms, int sampleRate) => new short[Math.Max(0, sampleRate * ms / 1000)];

    /// <summary>Eases the start and end of a piece, so pieces joined back to back don't click.</summary>
    public static void Ease(short[] samples, int sampleRate)
    {
        var n = Math.Min(samples.Length / 2, sampleRate * 8 / 1000);
        for (var i = 0; i < n; i++)
        {
            var factor = (double)i / n;
            var end = samples.Length - 1 - i;
            samples[i] = (short)(samples[i] * factor);
            samples[end] = (short)(samples[end] * factor);
        }
    }
}
