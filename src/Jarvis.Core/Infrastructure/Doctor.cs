using System.Globalization;
using System.Text;

namespace Jarvis.Core.Infrastructure;

public enum CheckStatus { Ok, Warn, Fail }

/// <summary>One health check: what was checked, how it went, and what to do about it.</summary>
public sealed record HealthCheck(string Name, CheckStatus Status, string Detail, string? Fix = null);

/// <summary>Turns health checks into a report file, a spoken summary, and a one-line startup warning.</summary>
public static class Doctor
{
    /// <summary>Whether an installed version ("1.10.0") is older than the one shipped ("1.10.2"). Unknown versions count as older.</summary>
    public static bool OlderVersion(string? have, string? want)
    {
        if (!Version.TryParse(want, out var w)) return false;
        return !Version.TryParse(have, out var h) || h < w;
    }

    public static string Report(IReadOnlyList<HealthCheck> checks, DateTime when)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"JARVIS health check, {when:yyyy-MM-dd HH:mm}");
        sb.AppendLine(Summary(checks));
        sb.AppendLine();
        foreach (var c in checks.OrderBy(c => c.Status == CheckStatus.Fail ? 0 : c.Status == CheckStatus.Warn ? 1 : 2))
        {
            var mark = c.Status switch { CheckStatus.Ok => "OK  ", CheckStatus.Warn => "WARN", _ => "FAIL" };
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{mark}] {c.Name}: {c.Detail}");
            if (c.Fix is not null && c.Status != CheckStatus.Ok) sb.AppendLine(CultureInfo.InvariantCulture, $"       Fix: {c.Fix}");
        }
        return sb.ToString();
    }

    public static string Summary(IReadOnlyList<HealthCheck> checks)
    {
        var fails = checks.Count(c => c.Status == CheckStatus.Fail);
        var warns = checks.Count(c => c.Status == CheckStatus.Warn);
        if (fails == 0 && warns == 0) return $"All {checks.Count} checks passed.";
        return $"{checks.Count - fails - warns} of {checks.Count} checks passed" +
               (fails > 0 ? $", {fails} failed" : "") + (warns > 0 ? $", {warns} {(warns == 1 ? "warning" : "warnings")}" : "") + ".";
    }

    /// <summary>What he hears: the summary, then each failure with its fix (warnings only if nothing failed).</summary>
    public static string Spoken(IReadOnlyList<HealthCheck> checks)
    {
        var sb = new StringBuilder(Summary(checks));
        var fails = checks.Where(c => c.Status == CheckStatus.Fail).ToList();
        var shown = fails.Count > 0 ? fails : checks.Where(c => c.Status == CheckStatus.Warn).ToList();
        foreach (var c in shown.Take(3))
            sb.Append(' ').Append(c.Detail.TrimEnd('.')).Append('.').Append(c.Fix is null ? "" : " " + c.Fix.TrimEnd('.') + ".");
        if (shown.Count > 3) sb.Append(" The rest are in logs\\doctor.txt.");
        return sb.ToString();
    }

    /// <summary>After startup: one line, only when something he relies on is broken. Null when all is well.</summary>
    public static string? StartupLine(IReadOnlyList<HealthCheck> checks)
    {
        var fails = checks.Where(c => c.Status == CheckStatus.Fail).ToList();
        if (fails.Count == 0) return null;
        var first = fails[0].Detail.TrimEnd('.');
        return fails.Count == 1
            ? $"Heads up: {first}. Say \"run a check\" for the fix."
            : $"Heads up: {first}, and {fails.Count - 1} more {(fails.Count == 2 ? "problem" : "problems")}. Say \"run a check\" for the fixes.";
    }
}
