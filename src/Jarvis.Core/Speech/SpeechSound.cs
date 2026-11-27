namespace Jarvis.Core.Speech;

/// <summary>Sound made in code for the human touches in speech: a breath, a silence, and clean joins.</summary>
public static class SpeechSound
{
    /// <summary>A soft breath in: filtered noise that swells and fades, quiet enough to sit under the words.</summary>
    public static short[] Breath(int sampleRate, Random random)
    {
        var length = sampleRate * 420 / 1000;
        var attack = sampleRate * 140 / 1000;
        var release = sampleRate * 280 / 1000;
        var samples = new short[length];
        double low = 0;
        for (var i = 0; i < length; i++)
        {
            low += ((random.NextDouble() * 2 - 1) - low) * 0.08; // low-pass: breath is soft, not hiss
            var envelope = i < attack ? (double)i / attack : i > length - release ? (double)(length - i) / release : 1.0;
            samples[i] = (short)Math.Clamp(low * envelope * 0.25 * short.MaxValue, short.MinValue, short.MaxValue);
        }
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
