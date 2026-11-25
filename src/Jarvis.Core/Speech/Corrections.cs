using System.Text.RegularExpressions;

namespace Jarvis.Core.Speech;

/// <summary>Replaces words speech-to-text keeps getting wrong ("KuwaitGate.com" → "kuwaitgates.com"), whole words only, longest first.</summary>
public static class Corrections
{
    public static string Apply(string text, IReadOnlyDictionary<string, string>? fixes)
    {
        if (fixes is null || fixes.Count == 0 || text.Length == 0) return text;
        foreach (var (heard, meant) in fixes.OrderByDescending(f => f.Key.Length))
        {
            if (string.IsNullOrWhiteSpace(heard)) continue;
            var pattern = @"(?<![\w.])" + Regex.Escape(heard.Trim()).Replace(@"\ ", @"[\s-]+") + @"(?![\w])";
            text = Regex.Replace(text, pattern, meant, RegexOptions.IgnoreCase);
        }
        return text;
    }
}
