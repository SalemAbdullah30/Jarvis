using System.Text.RegularExpressions;

namespace Jarvis.Core.Hud;

/// <summary>
/// Short, plain wording for the island: what went wrong and what to do about it, without error codes
/// or API names. The full message still goes to the log.
/// </summary>
public static partial class Friendly
{
    public const int MaxLength = 150;

    public static string Problem(string message)
    {
        var m = message.Trim();
        if (m.StartsWith("FAILED:", StringComparison.OrdinalIgnoreCase)) m = m[7..].Trim();
        var lower = m.ToLowerInvariant();
        if (lower.Contains("executescript") || lower.Contains("rejected script"))
            return "Brave blocked that. Reload JARVIS Tab Control in brave://extensions and try again.";
        if (lower.Contains("permission") && lower.Contains("brave") || lower.Contains("page control isn't allowed"))
            return "I need your OK on this site first: click the JARVIS icon in Brave, then Allow.";
        if (lower.Contains("extension isn't connected") || lower.Contains("tab control is turned off"))
            return "I can't reach Brave. Is it open, with the JARVIS extension on?";
        if (lower.Contains("ollama isn't running")) return "My brain isn't running. Start Ollama, then ask again.";
        if (lower.StartsWith("speech-to-text", StringComparison.Ordinal)) return "I couldn't make out what you said. Try again?";
        if (lower.Contains("took too long")) return "That took too long. Try again in a moment.";
        if (NoWindow().Match(m) is { Success: true } w)
            return $"I can't see {w.Groups[1].Value} open.{(w.Groups[2].Success ? $" Open now: {Trim(w.Groups[2].Value, 60)}" : "")}";
        m = TechnicalTail().Replace(m, "");
        m = ErrorCode().Replace(m, "");
        return Trim(m, MaxLength);
    }

    /// <summary>Cuts at a word boundary with an ellipsis.</summary>
    public static string Trim(string text, int max)
    {
        text = text.Trim();
        if (text.Length <= max) return text;
        var cut = text.LastIndexOf(' ', max - 1);
        return text[..(cut > max / 2 ? cut : max - 1)].TrimEnd(',', ';', ':', '-') + "…";
    }

    [GeneratedRegex(@"^No open window matches ""([^""]+)""\.(?: Open apps: ([^.]+)\.)?")]
    private static partial Regex NoWindow();

    /// <summary>"…failed (Error in invocation of x.y(z…))" → "…failed".</summary>
    [GeneratedRegex(@"\s*\((?:[^()]*(?:error|exception|invocation|0x[0-9a-f]+|code \d+)[^()]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex TechnicalTail();

    [GeneratedRegex(@"\b[A-Z]+(?:_[A-Z]+)+\b:?\s*")]
    private static partial Regex ErrorCode();
}
