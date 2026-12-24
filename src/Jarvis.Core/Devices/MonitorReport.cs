using System.Globalization;

namespace Jarvis.Core.Devices;

/// <summary>
/// The fixed text report a machine gives over SSH (scripts/linux/monitor/install.sh): "kind|field|field" lines. Unknown kinds are skipped,
/// so an older JARVIS can read a newer report. Containers are only used while the collector's note is under a minute old.
/// </summary>
public sealed record MonitorReport(GpuReading? Gpu, IReadOnlyList<DiskReading> Disks, IReadOnlyList<string> FailedUnits, IReadOnlyList<ContainerReading>? Containers)
{
    public static MonitorReport? Parse(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r').Split('|')).ToList();
        if (lines.Count == 0 || lines[0] is not ["jarvis-monitor", "1", ..]) return null;
        static double? N(string s) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        const double gb = 1024d * 1024 * 1024;
        GpuReading? gpu = null;
        var disks = new List<DiskReading>();
        var failed = new List<string>();
        var containers = new List<ContainerReading>();
        double? now = null, collected = null;
        foreach (var f in lines.Skip(1))
            switch (f)
            {
                case ["time", var t]: now = N(t); break;
                case ["gpu", var name, var use, var temp, var used, var total]:
                    gpu ??= new(name.Trim(), N(use), N(temp), N(used) / 1024, N(total) / 1024);
                    break;
                case ["disk", var mount, var used, var free, var total] when N(used) is { } u && N(free) is { } a && N(total) is > 0 and { } all:
                    disks.Add(new(mount, u / gb, all / gb, a / gb));
                    break;
                case ["failed", var unit]: failed.Add(unit.EndsWith(".service", StringComparison.Ordinal) ? unit[..^8] : unit); break;
                case ["collected", var t]: collected = N(t); break;
                case ["container", var id, var name, var state, var status]:
                    containers.Add(new(id, name, null, null, state, status.Contains("(unhealthy)") ? "unhealthy" : status.Contains("(healthy)") ? "healthy" : status.Contains("(health: starting)") ? "starting" : "", status));
                    break;
            }
        return new(gpu, disks, failed, collected is { } c && now is { } n && n - c is >= -5 and < 60 ? containers : null);
    }
}
