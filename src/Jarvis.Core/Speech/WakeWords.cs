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

    /// <summary>
    /// Talking over JARVIS: his voice stops once the owner's voice is above the speech threshold, times 1.5,
    /// for about 0.3 s (three 100 ms buffers), so a cough or a click doesn't cut him off. The bar used to be
    /// twice the threshold, and ordinary speech through a headset rarely reached it, so he kept talking.
    /// </summary>
    public sealed class Interruption(double threshold, int buffersNeeded = 3)
    {
        private int _loud;

        /// <summary>Feed each mic buffer's level while he's speaking. True once: stop him now.</summary>
        public bool Hear(double level)
        {
            _loud = level >= threshold * 1.5 ? _loud + 1 : 0;
            if (_loud < buffersNeeded) return false;
            _loud = int.MinValue / 2; // fire once per reply
            return true;
        }

        public void Reset() => _loud = 0;
    }

    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay|yo)[\s,]+)?j[ae]rv[iu]s\b[\s,.!?:;-]*", RegexOptions.IgnoreCase)]
    private static partial Regex Leading();
}
