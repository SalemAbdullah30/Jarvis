using System.Text.Json;

namespace Jarvis.Core.Speech;

/// <summary>
/// "Your voice only": a voiceprint made from a few seconds of the owner speaking (an average of
/// speaker embeddings), kept in data/voiceprint.json on this PC. A wake word or a conversation turn
/// counts only if its voice is close enough to it. Push-to-talk always counts: pressing the key is
/// proof enough.
/// </summary>
public sealed class VoicePrint
{
    public float[] Embedding { get; set; } = [];
    public int Samples { get; set; }
    public DateTime Created { get; set; }

    public bool Ready => Embedding.Length > 0 && Samples >= 3;

    /// <summary>Adds one recording's embedding to the average.</summary>
    public void Add(float[] embedding, DateTime now)
    {
        var unit = Normalize(embedding);
        if (Embedding.Length != unit.Length)
        {
            Embedding = unit;
            Samples = 1;
            Created = now;
            return;
        }
        for (var i = 0; i < unit.Length; i++) Embedding[i] = (Embedding[i] * Samples + unit[i]) / (Samples + 1);
        Embedding = Normalize(Embedding);
        Samples++;
        Created = now;
    }

    /// <summary>-1..1; above about 0.45 is the same person for this model.</summary>
    public double Similarity(float[] embedding)
    {
        if (Embedding.Length == 0 || embedding.Length != Embedding.Length) return 0;
        var unit = Normalize(embedding);
        double dot = 0;
        for (var i = 0; i < unit.Length; i++) dot += unit[i] * Embedding[i];
        return dot;
    }

    public bool IsSalem(float[] embedding, double threshold) => !Ready || Similarity(embedding) >= threshold;

    private static float[] Normalize(float[] v)
    {
        double sum = 0;
        foreach (var x in v) sum += x * x;
        var norm = Math.Sqrt(sum);
        return norm < 1e-9 ? v.ToArray() : v.Select(x => (float)(x / norm)).ToArray();
    }

    public static VoicePrint Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<VoicePrint>(File.ReadAllText(file)) ?? new VoicePrint() : new VoicePrint();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new VoicePrint();
        }
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(this));
    }
}

/// <summary>The voice check's suggestion: a speech threshold between the room's noise and the owner's voice.</summary>
public static class ThresholdAdvice
{
    /// <summary>noise and speech are RMS levels (0..1). Returns the suggested threshold and a plain verdict.</summary>
    public static (double Threshold, string Verdict) Suggest(double noise, double speech)
    {
        if (speech < 0.004) return (0.01, "I barely heard you. Check the mic is the right one and not muted.");
        if (speech < noise * 2) return (Math.Round(Math.Clamp(noise * 1.3, 0.002, 0.08), 3), "The room is almost as loud as your voice: a quieter room or a closer mic will help.");
        var t = Math.Sqrt(Math.Max(noise, 0.001) * speech); // halfway on a log scale
        t = Math.Clamp(t, Math.Max(noise * 1.5, 0.002), speech * 0.6);
        return (Math.Round(Math.Clamp(t, 0.002, 0.08), 3), "Your voice is well above the room noise.");
    }
}
