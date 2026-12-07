using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Speech;

/// <summary>
/// Turns a reply into text the Kokoro voice can read. Kokoro (sherpa-onnx 2.x) reads only words it
/// finds in its pronunciation list and silently skips anything else, so numbers, times and symbols
/// become words here, short unknown words (PC, GPU, ms) are spelled out letter by letter, and the
/// words it still can't read are returned so the log can name them.
/// </summary>
public static partial class KokoroText
{
    public sealed record Result(string Text, IReadOnlyList<string> Unknown);

    public static Result Prepare(string reply, Func<string, bool> isKnown)
    {
        var text = SpokenText.Prepare(reply);
        text = SayAs().Replace(text, m => SaidAs[Key(m.Value)]);
        text = Markdown().Replace(text, " ");
        text = text.Replace("&", " and ").Replace("%", " percent").Replace("+", " plus ").Replace("@", " at ")
            .Replace("°C", " degrees Celsius").Replace("°F", " degrees Fahrenheit").Replace("°", " degrees")
            .Replace("—", ", ").Replace("–", ", ").Replace("/", " ").Replace("=", " equals ");
        text = text.Replace('’', '\'').Replace('‘', '\'');

        text = Clock().Replace(text, m => " " + NumberWords.Time(Int(m.Groups[1].Value), Int(m.Groups[2].Value), AmPm(m.Groups[3].Value)) + " ");
        text = HourAmPm().Replace(text, m => " " + NumberWords.Time(Int(m.Groups[1].Value), 0, AmPm(m.Groups[2].Value)) + " ");
        text = Ordinals().Replace(text, m => NumberWords.Ordinal(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));
        text = Money().Replace(text, m => $"{Amount(m.Groups[2].Value)} {(m.Groups[1].Value == "£" ? "pounds" : m.Groups[1].Value == "€" ? "euros" : "dollars")}");
        text = Grouped().Replace(text, m => m.Value.Replace(",", ""));
        text = DigitLetter().Replace(text, " ");
        text = Decimals().Replace(text, m => Amount(m.Value));
        text = Negative().Replace(text, m => " minus " + m.Groups[1].Value);
        text = Years().Replace(text, m => NumberWords.Year(Int(m.Value)));
        text = Integers().Replace(text, m => m.Value.Length > 15 ? NumberWords.Digits(m.Value) : NumberWords.Cardinal(long.Parse(m.Value, CultureInfo.InvariantCulture)));
        text = Hyphen().Replace(text, " ");

        var unknown = new List<string>();
        text = Words().Replace(text, m => Word(m.Value, isKnown, unknown));
        text = Spaces().Replace(text, " ").Trim();
        text = SpaceBeforePunctuation().Replace(text, "$1");
        if (!text.Any(char.IsLetter)) text = ""; // nothing sayable: say nothing rather than a stray sound
        return new Result(text, unknown);
    }

    private static string Word(string original, Func<string, bool> isKnown, List<string> unknown)
    {
        var word = original.ToLowerInvariant();
        if (isKnown(word)) return word;
        var trimmed = word.Trim('\'');
        if (trimmed.Length > 0 && isKnown(trimmed)) return trimmed;
        if (trimmed.EndsWith("'s", StringComparison.Ordinal) && isKnown(trimmed[..^2])) return trimmed[..^2];
        var letters = trimmed.Replace("'", "");
        var allCaps = original.Length >= 2 && original.Where(char.IsLetter).All(char.IsUpper);
        if (letters.Length > 0 && (letters.Length <= 3 || allCaps && letters.Length <= 6))
            return string.Join(" ", letters.Select(c => c.ToString()));
        if (Plural(trimmed, isKnown) is { } stem) return stem; // "questions" → "question", "entries" → "entry"
        if (Segment(letters, isKnown) is { } pieces) return pieces; // "ratemyprofessors" → "rate my professors"
        if (letters.Length > 0 && letters.Length <= 6 && letters.All(char.IsLetter))
            return string.Join(" ", letters.Select(c => c.ToString())); // unknown and short (vmmem, lghub): spell it, don't drop it
        if (!unknown.Contains(word)) unknown.Add(word);
        return word;
    }

    /// <summary>A plural Kokoro doesn't know, read as its singular when that is known.</summary>
    private static string? Plural(string word, Func<string, bool> isKnown)
    {
        if (word.Length < 4 || !word.EndsWith('s')) return null;
        if (word.EndsWith("ies", StringComparison.Ordinal) && isKnown(word[..^3] + "y")) return word[..^3] + "y";
        if (word.EndsWith("es", StringComparison.Ordinal) && isKnown(word[..^2])) return word[..^2];
        return isKnown(word[..^1]) ? word[..^1] : null;
    }

    /// <summary>Splits run-together words into the fewest known words (each at least two letters, or "a"/"i"), up to four.</summary>
    private static string? Segment(string word, Func<string, bool> isKnown)
    {
        if (word.Length < 5 || word.Length > 40) return null;
        var best = new int[word.Length + 1];
        var from = new int[word.Length + 1];
        Array.Fill(best, int.MaxValue);
        best[0] = 0;
        for (var end = 1; end <= word.Length; end++)
        {
            for (var start = Math.Max(0, end - 20); start < end; start++)
            {
                if (best[start] == int.MaxValue) continue;
                var piece = word[start..end];
                if (piece.Length == 1 && piece is not ("a" or "i")) continue;
                if (!isKnown(piece) || best[start] + 1 >= best[end]) continue;
                best[end] = best[start] + 1;
                from[end] = start;
            }
        }
        if (best[word.Length] is > 4 or int.MaxValue) return null;
        var parts = new List<string>();
        for (var end = word.Length; end > 0; end = from[end]) parts.Insert(0, word[from[end]..end]);
        return string.Join(" ", parts);
    }

    // Names Kokoro gets wrong on its own: "MobaXterm" came out as "mob ax term", and "MOBA XTERM" spelled letter by letter.
    private static readonly Dictionary<string, string> SaidAs = new()
    {
        ["mobaxterm"] = "mo ba ex term",
    };

    private static string Key(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex(@"(?<![\w])moba[\s-]?x[\s-]?term(?![\w])", RegexOptions.IgnoreCase)]
    private static partial Regex SayAs();

    private static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    private static string? AmPm(string s) => s.Length == 0 ? null : s.Replace(".", "").ToLowerInvariant();

    private static string Amount(string number)
    {
        var dot = number.IndexOf('.');
        if (dot < 0) return NumberWords.Cardinal(long.Parse(number.Replace(",", ""), CultureInfo.InvariantCulture));
        var whole = number[..dot].Replace(",", "");
        var w = whole.Length == 0 ? "zero" : whole.Length > 15 ? NumberWords.Digits(whole) : NumberWords.Cardinal(long.Parse(whole, CultureInfo.InvariantCulture));
        return $"{w} point {NumberWords.Digits(number[(dot + 1)..])}";
    }

    [GeneratedRegex(@"[*#_`\[\]{}<>|~^\\]")]
    private static partial Regex Markdown();

    [GeneratedRegex(@"\b(\d{1,2}):(\d{2})(?:\s*([AaPp](?:\.[Mm]\.?|[Mm]))(?![A-Za-z]))?")]
    private static partial Regex Clock();

    [GeneratedRegex(@"\b(\d{1,2})\s*([AaPp](?:\.[Mm]\.?|[Mm]))(?![A-Za-z])")]
    private static partial Regex HourAmPm();

    [GeneratedRegex(@"\b(\d+)(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Ordinals();

    [GeneratedRegex(@"([$£€])\s?(\d[\d,]*(?:\.\d+)?)")]
    private static partial Regex Money();

    [GeneratedRegex(@"\b\d{1,3}(?:,\d{3})+\b")]
    private static partial Regex Grouped();

    [GeneratedRegex(@"(?<=\d)(?=[A-Za-z])|(?<=[A-Za-z])(?=\d)")]
    private static partial Regex DigitLetter();

    [GeneratedRegex(@"\d*\.\d+")]
    private static partial Regex Decimals();

    [GeneratedRegex(@"(?<![\w])-(\d)")]
    private static partial Regex Negative();

    [GeneratedRegex(@"(?<![\d.])(1[1-9]\d\d|20\d\d)(?![\d.])")]
    private static partial Regex Years();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Integers();

    [GeneratedRegex(@"(?<=\w)-(?=\w)")]
    private static partial Regex Hyphen();

    [GeneratedRegex(@"[A-Za-z][A-Za-z']*")]
    private static partial Regex Words();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s+([,.!?;:])")]
    private static partial Regex SpaceBeforePunctuation();
}

/// <summary>Splits a reply so the first sentence can play while the rest is still being made.</summary>
public static partial class SpeechChunks
{
    public static IReadOnlyList<string> Split(string text, int firstMax = 140, int max = 260)
    {
        var sentences = SentenceEnd().Split(text.Trim()).Where(s => s.Length > 0).ToList();
        var chunks = new List<string>();
        var pending = new StringBuilder();
        foreach (var sentence in sentences)
        {
            var limit = chunks.Count == 0 && pending.Length == 0 ? firstMax : max;
            foreach (var piece in Cut(sentence, limit))
            {
                if (chunks.Count == 0)
                {
                    chunks.Add(piece); // the first piece plays as soon as it's ready, however short
                    continue;
                }
                if (pending.Length > 0 && pending.Length + 1 + piece.Length > max)
                {
                    chunks.Add(pending.ToString());
                    pending.Clear();
                }
                if (pending.Length > 0) pending.Append(' ');
                pending.Append(piece);
                if (pending.Length >= 40) // short sentences ride along with the next one
                {
                    chunks.Add(pending.ToString());
                    pending.Clear();
                }
            }
        }
        if (pending.Length > 0) chunks.Add(pending.ToString());
        return chunks;
    }

    /// <summary>Cuts an over-long sentence at a comma, or else at a space.</summary>
    private static IEnumerable<string> Cut(string sentence, int limit)
    {
        var rest = sentence.Trim();
        while (rest.Length > limit)
        {
            var at = rest.LastIndexOfAny([',', ';', ':'], limit);
            if (at < limit / 4) at = rest.LastIndexOf(' ', limit);
            if (at < 1) at = limit;
            yield return rest[..(at + 1)].Trim();
            rest = rest[(at + 1)..].Trim();
        }
        if (rest.Length > 0) yield return rest;
    }

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceEnd();
}
