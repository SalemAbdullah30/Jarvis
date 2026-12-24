using System.Text.RegularExpressions;
using Jarvis.Core.Devices;

namespace Jarvis.Core.Control;

public enum ControlVerb { Logs, Start, Stop, Restart, Close, Status }

/// <summary>Something on a machine that he approved for JARVIS there, and what for.</summary>
/// <param name="Kind">"container", "service" or "app".</param>
/// <param name="State">"running", "exited", "stopped", "failed", "missing"…</param>
public sealed record ControlTarget(string Kind, string Name, IReadOnlyList<ControlVerb> Allowed, string State = "", string Health = "")
{
    public string Spoken => Kind == "app" ? Name : $"the {Kind} {Name}";
    public bool Running => State is "running" or "restarting";
}

public sealed record ControlList(bool Changes, IReadOnlyList<ControlTarget> Targets);
public sealed record ControlReady(string Token, string State, string Health);
/// <param name="Good">Seen to be so afterwards, not just asked for.</param>
public sealed record ControlOutcome(bool Good, string Before, string After, string Health);

/// <summary>The way to a machine's helper (scripts/linux/control): one line there, its answer back. Null: no contact, so nothing is known.</summary>
public interface IRemoteHands
{
    Task<string?> AskAsync(Device device, string line, TimeSpan limit, CancellationToken ct);
}

/// <summary>
/// What goes over that line. There's no way to write a command here: a fixed verb, a kind and a plain name. The helper on the machine
/// checks all of it again against the list only its owner can change.
/// </summary>
public static partial class ControlProtocol
{
    public const string List = "1 list";
    public static string Logs(ControlTarget t, int lines) => $"1 logs {Plain(t)} {Math.Clamp(lines, 1, 999)}";
    public static string Prepare(ControlVerb v, ControlTarget t) => $"1 prepare {Word(v)} {Plain(t)}";
    public static string Do(string token, ControlVerb v, ControlTarget t) =>
        Token().IsMatch(token) ? $"1 do {token} {Word(v)} {Plain(t)}" : throw new ArgumentException("not a confirmation");

    public static string Word(ControlVerb v) => v is ControlVerb.Start or ControlVerb.Stop or ControlVerb.Restart or ControlVerb.Close ? v.ToString().ToLowerInvariant()
        : throw new ArgumentException("not a change");
    private static string Plain(ControlTarget t) => t.Kind is "container" or "service" or "app" && Name().IsMatch(t.Name) ? $"{t.Kind} {t.Name}" : throw new ArgumentException("not a plain name");

    private static IEnumerable<string[]> Lines(string? text) => (text ?? "").Split('\n').Select(l => l.TrimEnd('\r').Split('|'));

    public static ControlList? ParseList(string? text)
    {
        var lines = Lines(text).ToList();
        if (lines.Count == 0 || lines[0] is not ["jarvis-control", "1", ..]) return null;
        return new(lines.Any(l => l is ["changes", "on"]), lines.Where(l => l is ["target", _, _, _, _, _] && Name().IsMatch(l[2])).Select(l => new ControlTarget(l[1], l[2],
            l[3].Split(',').Select(v => Enum.TryParse<ControlVerb>(v, true, out var known) ? known : (ControlVerb?)null).OfType<ControlVerb>().ToList(), l[4], l[5])).ToList());
    }

    public static ControlReady? ParseReady(string? text) => Lines(text).FirstOrDefault(l => l is ["ready", _, _, _]) is { } l && Token().IsMatch(l[1]) ? new(l[1], l[2], l[3]) : null;
    public static ControlOutcome? ParseOutcome(string? text) => Lines(text).FirstOrDefault(l => l is ["did", _, _, _, _]) is { } l ? new(l[1] == "yes", l[2], l[3], l[4]) : null;
    /// <summary>The helper's reason for not doing something: "not allowed", "changes off", "not confirmed"… Null when it gave none.</summary>
    public static string? Error(string? text) => Lines(text).FirstOrDefault(l => l[0] == "error") is { Length: > 1 } l ? l[1] : null;
    /// <summary>Null: this isn't an answer with logs.</summary>
    public static IReadOnlyList<string>? ParseLogs(string? text) => text is null || !text.StartsWith("logs|", StringComparison.Ordinal) ? null
        : text.Split('\n').Where(l => l.StartsWith("log|", StringComparison.Ordinal)).Select(l => l[4..].TrimEnd()).Where(l => l.Length > 0).ToList();

    [GeneratedRegex(@"^[0-9a-f]{32}\z")]
    private static partial Regex Token();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.@-]{0,100}\z")]
    private static partial Regex Name();
}

/// <summary>
/// A log as something he can be told. By rule: a log is written by whoever visits his sites, so it never goes to the model, which
/// could take a line in it for an order. Passwords, keys and addresses are blanked first.
/// </summary>
public static partial class LogReading
{
    public static string Tell(string what, IReadOnlyList<string> raw, int last = 0)
    {
        var lines = raw.Select(Line).ToList();
        if (lines.Count == 0) return $"{what} wrote nothing in the last 24 hours.";
        if (last > 0) return $"{what}, the last {(lines.Count == 1 ? "line" : $"{Math.Min(last, lines.Count)} lines")}:\n" + string.Join("\n", lines.TakeLast(last).Select(l => $"{l.At} {Short(l.Text)}".Trim()));
        var bad = lines.Where(l => Bad().IsMatch(l.Text) && !NoneBad().IsMatch(l.Text)).ToList();
        var count = raw.Count >= Asked ? $"in its last {raw.Count} lines" : $"in {raw.Count} line{(raw.Count == 1 ? "" : "s")} from the last 24 hours";
        if (bad.Count == 0) return $"{what}: no errors {count}. The latest{At(lines[^1].At)}: \"{Short(lines[^1].Text)}\"";
        var kinds = bad.GroupBy(l => Digits().Replace(l.Text, "#")).OrderByDescending(g => g.Count()).ToList();
        var say = $"{what}: {bad.Count} line{(bad.Count == 1 ? " looks" : "s look")} like trouble {count}. ";
        say += kinds[0].Count() > 1 ? $"Most often, {kinds[0].Count()} times, last{At(kinds[0].Last().At)}: \"{Short(kinds[0].Last().Text)}\"" : $"The latest{At(bad[^1].At)}: \"{Short(bad[^1].Text)}\"";
        return kinds.Count > 1 && kinds[0].Count() > 1 && bad[^1] != kinds[0].Last() ? say + $" The latest{At(bad[^1].At)}: \"{Short(bad[^1].Text)}\"" : say;
    }

    public const int Asked = 400;
    private static string At(string at) => at.Length > 0 ? $", {at}" : "";
    private static string Short(string s) => s.Length <= 220 ? s : s[..220] + "…";

    private static (string At, string Text) Line(string raw)
    {
        var m = Stamp().Match(raw);
        var at = m.Success && DateTimeOffset.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t.LocalDateTime.ToString("H:mm", System.Globalization.CultureInfo.InvariantCulture) : "";
        return (at, Clean(m.Success ? raw[m.Length..] : raw));
    }

    /// <summary>Without colour codes, and without what nobody should read out or keep.</summary>
    public static string Clean(string text)
    {
        var t = Regex.Replace(text, @"\x1b?\[[0-9;]*m", "");
        t = Regex.Replace(t, @"(?<=://)[^/\s:@]+:[^/\s@]+(?=@)", "[hidden]");
        t = Regex.Replace(t, @"(?i)\b([\w-]*(?:password|passwd|pwd|secret|token|api[_-]?key|authorization|cookie|session(?:id)?|otp|pin|code)[\w-]*[""']?\s*(?:[:=]|\bis\b)\s*[""']?)(?:(?:bearer|basic)\s+)?[^\s""',;&]+", "$1[hidden]");
        t = Regex.Replace(t, @"(?i)\b(bearer|basic)\s+[A-Za-z0-9._~+/=-]{8,}", "$1 [hidden]");
        t = Regex.Replace(t, @"\beyJ[\w-]+\.[\w-]+(?:\.[\w-]*)?", "[hidden]");
        t = Regex.Replace(t, @"[\w.+-]+@[\w-]+\.[\w.-]+", "[address]");
        t = Regex.Replace(t, @"(?<![\w])\+?\d(?:[ -]?\d){7,}(?![\w:.])", "[number]");
        return Regex.Replace(t, @"(?<![\w/.-])(?=[\w+/=-]*\d)(?=[\w+/=-]*[A-Za-z])[A-Za-z0-9+/_=-]{28,}", "[hidden]").Trim();
    }

    [GeneratedRegex(@"^(\d{4}-\d\d-\d\d[T ][\d:.,]+(?:Z|[+-]\d\d:?\d\d)?)\s+")]
    private static partial Regex Stamp();
    [GeneratedRegex(@"\b(?:error|errors|err|fatal|panic|exception|traceback|failed|failure|critical|crit|emerg|refused|denied|unhandled|segfault|oom|out of memory|killed)\b|\b\w+(?:Error|Exception)\b|"" 5\d\d ", RegexOptions.IgnoreCase)]
    private static partial Regex Bad();
    [GeneratedRegex(@"\b(?:0|no|without) (?:errors?|failures?|failed)\b|\berrors?[:=] ?0\b", RegexOptions.IgnoreCase)]
    private static partial Regex NoneBad();
    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
