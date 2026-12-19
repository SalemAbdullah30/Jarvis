using System.Globalization;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Server;

/// <summary>A snapshot of the server: processor, memory, disk, temperature, uptime. Read from Linux's /proc and /sys.</summary>
public sealed record ServerSnapshot(double CpuPercent, double MemUsedGb, double MemTotalGb, double DiskFreeGb, double DiskTotalGb,
    double? CpuTempC, TimeSpan Uptime, double? GpuTempC = null)
{
    public double MemPercent => MemTotalGb <= 0 ? 0 : 100 * MemUsedGb / MemTotalGb;

    /// <summary>What JARVIS says when asked how the server is doing.</summary>
    public string Spoken()
    {
        var parts = new List<string>
        {
            $"The server's processor is at {Math.Round(CpuPercent):0} percent",
            $"memory is {Math.Round(MemPercent):0} percent used, {MemUsedGb:0.#} of {MemTotalGb:0.#} gigabytes",
            $"the main disk has {DiskFreeGb:0} gigabytes free",
        };
        if (CpuTempC is { } c) parts.Add($"the processor is at {Math.Round(c):0} degrees");
        if (GpuTempC is { } g) parts.Add($"the graphics card at {Math.Round(g):0}");
        var text = string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1] + ".";
        text += $" Up for {ServerHealth.Duration(Uptime)}.";
        if (MemPercent >= 90) text += " Memory is nearly full.";
        if (DiskTotalGb > 0 && DiskFreeGb / DiskTotalGb < 0.1) text += " The disk is nearly full.";
        if (CpuTempC >= 85) text += " That's running hot.";
        return text;
    }

    public JsonObject ToJson() => new()
    {
        ["cpu_percent"] = Math.Round(CpuPercent, 1),
        ["mem_used_gb"] = Math.Round(MemUsedGb, 2),
        ["mem_total_gb"] = Math.Round(MemTotalGb, 2),
        ["disk_free_gb"] = Math.Round(DiskFreeGb, 1),
        ["disk_total_gb"] = Math.Round(DiskTotalGb, 1),
        ["cpu_temp_c"] = CpuTempC is { } c ? Math.Round(c, 1) : null,
        ["gpu_temp_c"] = GpuTempC is { } g ? Math.Round(g, 1) : null,
        ["uptime_seconds"] = (long)Uptime.TotalSeconds,
    };
}

/// <summary>Parsing Linux's own status files. Pure text in, numbers out, so it's tested without a Linux box.</summary>
public static class ServerHealth
{
    /// <summary>The "cpu" line of /proc/stat: (busy, total) jiffies. CPU percent is the change in busy over the change in total.</summary>
    public static (ulong Busy, ulong Total)? CpuTimes(string procStat)
    {
        var line = procStat.Split('\n').FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
        if (line is null) return null;
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(f => ulong.TryParse(f, out var v) ? v : 0).ToArray();
        if (fields.Length < 4) return null;
        var total = fields.Take(Math.Min(fields.Length, 8)).Aggregate(0UL, (a, b) => a + b); // guest time is already counted in user
        var idle = fields[3] + (fields.Length > 4 ? fields[4] : 0); // idle + iowait
        return (total - idle, total);
    }

    public static double CpuPercent((ulong Busy, ulong Total) before, (ulong Busy, ulong Total) after)
    {
        var total = after.Total - before.Total;
        return total == 0 ? 0 : Math.Clamp(100.0 * (after.Busy - before.Busy) / total, 0, 100);
    }

    /// <summary>/proc/meminfo: (used GB, total GB), where used = total − available (what Linux could hand out now).</summary>
    public static (double UsedGb, double TotalGb) Memory(string meminfo)
    {
        double Kb(string key)
        {
            var line = meminfo.Split('\n').FirstOrDefault(l => l.StartsWith(key + ":", StringComparison.Ordinal));
            var number = line?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
            return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }
        var total = Kb("MemTotal");
        var available = Kb("MemAvailable");
        if (available == 0) available = Kb("MemFree") + Kb("Buffers") + Kb("Cached");
        const double perGb = 1024 * 1024;
        return ((total - available) / perGb, total / perGb);
    }

    /// <summary>/proc/uptime's first number (seconds).</summary>
    public static TimeSpan Uptime(string procUptime) =>
        double.TryParse(procUptime.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
            ? TimeSpan.FromSeconds(s) : TimeSpan.Zero;

    /// <summary>
    /// The processor's temperature from /sys/class/thermal (type, millidegrees) pairs: the "x86_pkg_temp" or a "coretemp"
    /// zone when there is one, otherwise the hottest sensible reading. Null when there's nothing.
    /// </summary>
    public static double? CpuTemp(IEnumerable<(string Type, string MilliC)> zones)
    {
        var readings = zones
            .Select(z => (Type: z.Type.Trim(), C: double.TryParse(z.MilliC.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? m / 1000 : double.NaN))
            .Where(z => !double.IsNaN(z.C) && z.C is > 0 and < 130)
            .ToList();
        if (readings.Count == 0) return null;
        var package = readings.FirstOrDefault(z => z.Type is "x86_pkg_temp" or "coretemp" or "k10temp" or "cpu-thermal");
        return package.Type is not null ? package.C : readings.Max(z => z.C);
    }

    /// <summary>"3 days and 4 hours", "5 hours and 12 minutes", "8 minutes".</summary>
    public static string Duration(TimeSpan span)
    {
        static string N(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
        if (span.TotalDays >= 1) return span.Hours > 0 ? $"{N((int)span.TotalDays, "day")} and {N(span.Hours, "hour")}" : N((int)span.TotalDays, "day");
        if (span.TotalHours >= 1) return span.Minutes > 0 ? $"{N((int)span.TotalHours, "hour")} and {N(span.Minutes, "minute")}" : N((int)span.TotalHours, "hour");
        return N(Math.Max(1, (int)span.TotalMinutes), "minute");
    }
}
