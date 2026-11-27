using Jarvis.Core.Config;

namespace Jarvis.Core.Speech;

/// <summary>One piece of a spoken reply: a chunk of words, a silence, or a breath.</summary>
public enum BeatKind { Speech, Pause, Breath }

public readonly record struct Beat(BeatKind Kind, string? Text = null, int Ms = 0);

/// <summary>
/// Lays out the gaps between a reply's speech chunks so it sounds spoken rather than read out: a
/// short, varied pause between phrases, and a soft breath every so often on a longer reply.
/// </summary>
public static class HumanDelivery
{
    /// <summary>A breath comes after a short lead-in pause of this length.</summary>
    public const int BreathLeadMinMs = 60, BreathLeadMaxMs = 120;

    public static IReadOnlyList<Beat> Plan(IReadOnlyList<string> chunks, HumanSpeechSettings settings, Random random)
    {
        var beats = new List<Beat>();
        var wordsSinceBreath = 0;
        for (var i = 0; i < chunks.Count; i++)
        {
            if (i > 0 && settings.Enabled)
            {
                if (settings.Breaths && wordsSinceBreath >= Math.Max(4, settings.BreathEveryWords))
                {
                    beats.Add(new Beat(BeatKind.Pause, Ms: random.Next(BreathLeadMinMs, BreathLeadMaxMs + 1)));
                    beats.Add(new Beat(BeatKind.Breath));
                    wordsSinceBreath = 0;
                }
                else
                {
                    beats.Add(new Beat(BeatKind.Pause, Ms: PauseMs(settings, random)));
                }
            }
            beats.Add(new Beat(BeatKind.Speech, chunks[i]));
            wordsSinceBreath += CountWords(chunks[i]);
        }
        return beats;
    }

    public static int CountWords(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    private static int PauseMs(HumanSpeechSettings settings, Random random)
    {
        var min = Math.Clamp(settings.PauseMinMs, 0, 2000);
        var max = Math.Max(min, Math.Min(settings.PauseMaxMs, 2000));
        return random.Next(min, max + 1);
    }
}
