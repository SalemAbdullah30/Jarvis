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
        ? new(status.Split('\n')[0].Split('\t', 2).ElementAtOrDefault(1)?.Trim() ?? "?", kb / 1024) : null;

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
