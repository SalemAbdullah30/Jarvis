using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Coding;

/// <summary>
/// One problem JARVIS found in his own logs: a tool that failed, a turn that broke, a crash, a claim with no tool
/// behind it. The same problem seen several times is one entry with a count.
/// </summary>
/// <param name="Kind">tool, turn, crash, claim, vision, drag, quick or setup.</param>
/// <param name="Summary">One line for the box: "page_scroll failed: Nothing in that window scrolls for me."</param>
/// <param name="Tool">The tool's name, when a tool failed.</param>
/// <param name="Heard">What Salem said just before (the latest time), when the log has it.</param>
/// <param name="Evidence">The log line itself (the latest time).</param>
public sealed record SelfIssue(string Kind, string Summary, int Count, string LastAt, string? Tool, string? Heard, string Evidence)
{
    /// <summary>"Seen 3 times, last at 21:15:47".</summary>
    public string Seen => Count == 1 ? $"Seen once, at {LastAt}" : $"Seen {Count} times, last at {LastAt}";
}

/// <summary>
/// Reads JARVIS's daily logs ("HH:mm:ss.fff  text" lines) and lists what went wrong: the problems worth fixing in
/// the code, most frequent and most recent first. Nothing is changed; this only reads.
/// </summary>
public static partial class SelfCheck
{
    public static IReadOnlyList<SelfIssue> Find(IEnumerable<string> lines, int max = 10)
    {
        var found = new Dictionary<string, (SelfIssue Issue, int Order)>(StringComparer.Ordinal);
        string? heard = null;
        var order = 0;
        foreach (var raw in lines)
        {
            order++;
            var line = raw.TrimEnd('\r', '\0');
            var m = Stamp().Match(line);
            if (!m.Success) continue;
            var at = m.Groups[1].Value;
            var text = m.Groups[2].Value.Trim();
            if (You().Match(text) is { Success: true } you) { heard = you.Groups[1].Value; continue; }

            (string Kind, string Summary, string? Tool, string Key)? issue = null;
            if (ToolFailed().Match(text) is { Success: true } tf)
            {
                var message = tf.Groups[3].Value.Trim();
                // A repeat that was refused, or a missing app or game, is about what was said, not the code.
                if (!message.StartsWith("Already done in this request", StringComparison.Ordinal))
                    issue = ("tool", $"{tf.Groups[1].Value} failed: {Short(message)}", tf.Groups[1].Value, "tool:" + tf.Groups[1].Value + ":" + Key(message));
            }
            else if (Threw().Match(text) is { Success: true } th)
                issue = ("crash", $"{th.Groups[1].Value} crashed: {th.Groups[2].Value}: {Short(th.Groups[3].Value)}", th.Groups[1].Value, "crash:" + th.Groups[1].Value + ":" + th.Groups[2].Value);
            else if (TurnFailed().Match(text) is { Success: true } turn)
                issue = ("turn", $"A request failed: {Short(turn.Groups[1].Value)}", null, "turn:" + Key(turn.Groups[1].Value));
            else if (text.StartsWith("Conversation reply claimed an action", StringComparison.Ordinal))
                issue = ("claim", "He said he did something without doing it (the reply claimed an action with no tool)", null, "claim");
            else if (text.StartsWith("Vision model gave nothing back", StringComparison.Ordinal))
                issue = ("vision", "The vision model gave an empty answer", null, "vision");
            else if (QuickMiss().Match(text) is { Success: true } quick)
                issue = ("quick", $"A plain command missed: {quick.Groups[1].Value} ({Short(quick.Groups[2].Value)})", quick.Groups[1].Value, "quick:" + quick.Groups[1].Value + ":" + Key(quick.Groups[2].Value));
            else if (text.StartsWith("Drag answers:", StringComparison.Ordinal) && text.Contains("isn't in its target", StringComparison.Ordinal))
                issue = ("drag", "A dragged label didn't land in its target", "drag_answers_on_screen", "drag");
            else if (Health().Match(text) is { Success: true } health && health.Groups[1].Value != "0")
                issue = ("setup", $"The startup health check had {health.Groups[1].Value} warning(s) (say \"run a health check\" for the details)", null, "setup:health");
            else if (Unhandled().IsMatch(text))
                issue = ("crash", Short(text), null, "error:" + Key(text));
            if (issue is not { } i) continue;

            found[i.Key] = found.TryGetValue(i.Key, out var had)
                ? (had.Issue with { Count = had.Issue.Count + 1, LastAt = at, Heard = heard ?? had.Issue.Heard, Evidence = Short(text, 400) }, order)
                : (new SelfIssue(i.Kind, i.Summary, 1, at, i.Tool, heard, Short(text, 400)), order);
        }
        return found.Values
            .OrderBy(v => v.Issue.Kind == "setup" ? 1 : 0)       // the code's own problems first
            .ThenByDescending(v => v.Issue.Count)
            .ThenByDescending(v => v.Order)
            .Take(max).Select(v => v.Issue).ToList();
    }

    /// <summary>What makes two failures the same: the message without the quoted names and numbers in it.</summary>
    public static string Key(string message)
    {
        var t = Quoted().Replace(message.ToLowerInvariant(), "…");
        t = Digits().Replace(t, "#");
        return Spaces().Replace(t, " ").Trim();
    }

    private static string Short(string text, int max = 160) =>
        text.Length <= max ? text : text[..max].TrimEnd() + "…";

    [GeneratedRegex(@"^(\d{2}:\d{2}:\d{2})(?:\.\d+)?\s+(.+)$")]
    private static partial Regex Stamp();

    [GeneratedRegex("^You: \"(.+?)\"(?: \\(|$)")]
    private static partial Regex You();

    [GeneratedRegex(@"^Tool (\w+) (\{.*?\}|\[\]) → FAILED: (.+)$")]
    private static partial Regex ToolFailed();

    [GeneratedRegex(@"^Tool (\w+) threw (\w+): (.+)$")]
    private static partial Regex Threw();

    [GeneratedRegex(@"^Turn failed: (.+)$")]
    private static partial Regex TurnFailed();

    [GeneratedRegex(@"^Quick try (\w+) \{.*?\} didn't work \((.+?)\); asking the model\.?$")]
    private static partial Regex QuickMiss();

    [GeneratedRegex(@"^Health check at startup: \d+ of \d+ checks passed, (\d+) warning")]
    private static partial Regex Health();

    [GeneratedRegex(@"\b(?:Unhandled exception|NullReferenceException|InvalidOperationException|IndexOutOfRangeException|ArgumentOutOfRangeException|KeyNotFoundException)\b")]
    private static partial Regex Unhandled();

    [GeneratedRegex("\"[^\"]*\"|“[^”]*”")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
