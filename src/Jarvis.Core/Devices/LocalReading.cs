using System.Globalization;

namespace Jarvis.Core.Devices;

/// <summary>More of Linux's own status files, as text in and numbers out (the rest is in ServerHealth).</summary>
public static class LocalReading
{
    private static double? Kb(string text, string key) => text.Split('\n').FirstOrDefault(l => l.StartsWith(key + ":", StringComparison.Ordinal))?
        .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) is { } n && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>/proc/meminfo's swap, in GB.</summary>
    public static (double? Used, double? Total) Swap(string meminfo) =>
        Kb(meminfo, "SwapTotal") is { } total && Kb(meminfo, "SwapFree") is { } free ? ((total - free) / 1048576, total / 1048576) : (null, null);

    /// <summary>/proc/PID/status: the name and the memory it has to itself (RssAnon, readable by everyone). Null for the kernel's own.</summary>
    public static ProcessReading? Process(string status) => Kb(status, "RssAnon") is { } kb
        ? new(status.Split('\n')[0].Split('\t', 2).ElementAtOrDefault(1)?.Trim() ?? "?", kb / 1024, (Kb(status, "VmSwap") ?? 0) / 1024) : null;

    /// <summary>/proc/pressure/memory: the share of the last minute in which something waited for memory.</summary>
    public static double? Pressure(string psi) => psi.Split('\n')[0].Split(' ').FirstOrDefault(f => f.StartsWith("avg60=", StringComparison.Ordinal)) is { } f &&
        double.TryParse(f["avg60=".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>/proc/vmstat: pages moved in and out of swap so far, as kB (4 kB pages).</summary>
    public static double SwapMoved(string vmstat) => vmstat.Split('\n').Where(l => l.StartsWith("pswpin ", StringComparison.Ordinal) || l.StartsWith("pswpout ", StringComparison.Ordinal))
        .Sum(l => double.TryParse(l.Split(' ')[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n * 4 : 0);

    /// <summary>/proc/PID/stat: processor time used so far, in ticks (user and system).</summary>
    public static double Ticks(string stat) => stat.LastIndexOf(')') is > 0 and { } end && stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 13 } f
        && double.TryParse(f[11], out var u) && double.TryParse(f[12], out var k) ? u + k : 0;

    /// <summary>/proc/net/dev: bytes in and out so far, over the interfaces that count.</summary>
    public static (double In, double Out) Traffic(string netDev, Func<string, bool> counts)
    {
        double received = 0, sent = 0;
        foreach (var line in netDev.Split('\n'))
        {
            var parts = line.Split(':', 2);
            if (parts.Length < 2 || !counts(parts[0].Trim())) continue;
            var f = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 9) continue;
            received += double.TryParse(f[0], out var r) ? r : 0;
            sent += double.TryParse(f[8], out var t) ? t : 0;
        }
        return (received, sent);
    }
}
