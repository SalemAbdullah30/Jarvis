using System.Text.RegularExpressions;

namespace Jarvis.Core.Speech;

/// <summary>Replaces words speech-to-text keeps getting wrong ("ExampleStore.com" → "example.com"), whole words only, longest first.</summary>
public static partial class Corrections
{
    /// <summary>
    /// A command word glued to the name after it ("OpenJarvis directly in PowerShell", 7 Dec) gets its space back.
    /// Only before a capital and a small letter, so "OpenAI" and "PlayStation" stay as they are.
    /// </summary>
    public static string Unglue(string text) => Glued().Replace(text, "$1 ");

    [GeneratedRegex(@"\b(Open|Close|Launch|Focus|Minimize|Maximize|Restore)(?=[A-Z][a-z])")]
    private static partial Regex Glued();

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
