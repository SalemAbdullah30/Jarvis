using System.Text.RegularExpressions;

namespace Jarvis.Core.Speech;

/// <summary>The wake word: its keyword list, when it may wake JARVIS, and tidying what was heard after it.</summary>
public static partial class WakeWords
{
    /// <summary>
    /// The keyword spotter's list: one phrase per line, written in the model's own word pieces
    /// (see config/wake-words.txt). Comments (#) and blank lines are dropped.
    /// </summary>
    public static string Keywords(string fileText) =>
        string.Join("\n", fileText.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#')));

    /// <summary>"Hey Jarvis, open Steam" → "open Steam". Just "Jarvis" → "".</summary>
    public static string StripLeading(string transcript)
    {
        var rest = Leading().Replace(transcript.Trim(), "", 1);
        return rest.Length > 0 ? char.ToUpperInvariant(rest[0]) + rest[1..] : rest;
    }

    /// <summary>
    /// Whether hearing "Jarvis" should start listening right now. Saying it while he talks cuts him
    /// off (like pressing the key), but not while he's still working on the last request.
    /// </summary>
    public static bool MayWake(bool enabled, bool pushToTalkOn, bool gaming, bool idle, bool busy, DateTime now, DateTime quietUntil) =>
        enabled && pushToTalkOn && !gaming && idle && !busy && now >= quietUntil;

    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay|yo)[\s,]+)?j[ae]rv[iu]s\b[\s,.!?:;-]*", RegexOptions.IgnoreCase)]
    private static partial Regex Leading();
}
