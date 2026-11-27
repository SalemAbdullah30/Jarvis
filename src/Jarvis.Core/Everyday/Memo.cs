using System.Globalization;

namespace Jarvis.Core.Everyday;

/// <summary>Voice memos: where they're saved and how a long one is cut up for speech-to-text.</summary>
public static class Memo
{
    /// <summary>"2026-11-26 1705" (a second memo in the same minute gets " (2)").</summary>
    public static string FileName(DateTime startedLocal, Func<string, bool> exists)
    {
        var name = startedLocal.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
        var candidate = name;
        for (var i = 2; exists(candidate); i++) candidate = $"{name} ({i})";
        return candidate;
    }

    /// <summary>
    /// Byte ranges of 16-bit mono audio, about 25 seconds each, cut at the quietest moment near each
    /// boundary so a word isn't split in half.
    /// </summary>
    public static IReadOnlyList<(int Start, int Length)> Chunks(ReadOnlySpan<byte> pcm, int sampleRate, double seconds = 25)
    {
        var chunk = (int)(sampleRate * seconds) * 2;
        var window = sampleRate / 10 * 2; // 100 ms steps
        var search = sampleRate * 3 * 2;  // look up to 3 s back for a pause
        var list = new List<(int, int)>();
        var start = 0;
        while (start < pcm.Length)
        {
            var end = Math.Min(pcm.Length, start + chunk);
            if (end < pcm.Length)
            {
                var best = end;
                var quietest = double.MaxValue;
                for (var at = end; at > end - search && at - window > start; at -= window)
                {
                    var level = Jarvis.Core.Audio.AudioLevel.Rms(pcm[(at - window)..at]);
                    if (level < quietest) { quietest = level; best = at; }
                }
                end = best & ~1;
            }
            list.Add((start, end - start));
            start = end;
        }
        return list.Where(c => c.Item2 >= sampleRate / 5 * 2).ToList(); // drop slivers under 0.2 s
    }

    public static string Length(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
