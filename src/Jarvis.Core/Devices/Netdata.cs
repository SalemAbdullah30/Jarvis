using System.Text.Json.Nodes;

namespace Jarvis.Core.Devices;

/// <summary>Reading Netdata's JSON (its v1 API, read only). Text in, numbers out, so it's tested without a Netdata.</summary>
public static class Netdata
{
    /// <summary>One chart's latest values by name, averaged over a few seconds. Null when there's nothing, or it's older than a minute.</summary>
    public static IReadOnlyDictionary<string, double>? Values(string json, long now)
    {
        if (Parse(json) is not JsonObject o || o["labels"] is not JsonArray labels || o["data"] is not JsonArray { Count: > 0 } data || data[0] is not JsonArray row) return null;
        if (row.Count != labels.Count || Number(row[0]) is not { } at || Math.Abs(now - at) > 60) return null;
        var values = new Dictionary<string, double>();
        for (var i = 1; i < row.Count; i++)
            if (Number(row[i]) is { } v) values[labels[i]!.ToString()] = v;
        return values.Count == 0 ? null : values;
    }

    public static string? MachineId(string info) => Parse(info)?["uid"]?.ToString();

    /// <summary>Its disks: the system's on Linux (the rest there are Docker's), every drive on Windows ("C:").</summary>
    public static IReadOnlyList<DiskReading>? Disks(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> charts)
    {
        const string prefix = "disk_space.";
        var all = charts.Where(c => c.Key.StartsWith(prefix, StringComparison.Ordinal) && c.Value.ContainsKey("used") && c.Value.ContainsKey("avail"))
            .Select(c => new DiskReading(c.Key[prefix.Length..], c.Value["used"], c.Value.Values.Sum(), c.Value["avail"])).Where(d => d.Name == "/" || d.Name.TrimEnd('\\', '_').Length <= 2)
            .Select(d => d.Name == "/" ? d : d with { Name = d.Name[..1].ToUpperInvariant() + ":" }).OrderBy(d => d.Name).ToList();
        return all.Count == 0 ? null : all;
    }

    /// <summary>RAM in GB: used is what programs can't get. Linux says what's available; elsewhere it's the "used" part itself.</summary>
    public static (double? Used, double? Total) Memory(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> charts)
    {
        if (!charts.TryGetValue("system.ram", out var ram) || ram.Count < 2) return (null, null);
        var total = ram.Values.Sum() / 1024;
        return charts.TryGetValue("mem.available", out var m) && m.TryGetValue("avail", out var free) ? (total - free / 1024, total) : ram.TryGetValue("used", out var used) ? (used / 1024, total) : (null, total);
    }

    public static int Cores(string info) => Number(Parse(info)?["cores_total"]) is > 0 and { } n ? (int)n : 1;

    /// <summary>The "containers-vms" function: id, processor percent (of the whole machine: Netdata counts it per core) and memory of each container.</summary>
    public static IReadOnlyList<ContainerReading>? Containers(string json, int cores)
    {
        if (Parse(json) is not JsonObject o || o["columns"] is not JsonObject columns || o["data"] is not JsonArray rows) return null;
        int? At(string name) => columns[name]?["index"] is { } n && Number(n) is { } i ? (int)i : null;
        if (At("Name") is not { } name || At("CPU") is not { } cpu || At("RAM") is not { } ram) return null;
        return rows.OfType<JsonArray>().Where(r => r.Count > Math.Max(name, Math.Max(cpu, ram)))
            .Select(r => new ContainerReading(r[name]?.ToString() ?? "", "", Number(r[cpu]) / cores, Number(r[ram]))).ToList();
    }

    /// <summary>"allmetrics": every chart asked for with its latest values, by chart name. Charts that stopped over a minute ago are left out.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Charts(string json, long now)
    {
        var charts = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        foreach (var (name, chart) in Parse(json) as JsonObject ?? [])
        {
            if (Number(chart?["last_updated"]) is not { } at || Math.Abs(now - at) > 60 || chart!["dimensions"] is not JsonObject values) continue;
            charts[name] = values.Where(d => Number(d.Value?["value"]) is not null).ToDictionary(d => d.Key, d => Number(d.Value!["value"])!.Value);
        }
        return charts;
    }

    public const string ProcessMemory = "_mem_private_usage", ProcessSwap = "_swap_usage", ProcessCpu = "_cpu_utilization";

    /// <summary>Each program's own memory (pages shared between programs aren't counted for each), what of it is in swap (MiB) and its
    /// share of the whole processor. The biggest in any of the three are kept, by memory.</summary>
    public static IReadOnlyList<ProcessReading> Processes(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> charts, int cores = 1)
    {
        double Of(string name, string what) => charts.TryGetValue("app." + name + what, out var c) ? c.Values.Sum() : 0;
        var all = charts.Keys.Where(k => k.StartsWith("app.", StringComparison.Ordinal)).Select(k => k["app.".Length..])
            .Select(k => new[] { ProcessMemory, ProcessSwap, ProcessCpu }.FirstOrDefault(k.EndsWith) is { } end ? k[..^end.Length] : "").Where(n => n.Length > 0).Distinct()
            .GroupBy(Friendly).Select(g => new ProcessReading(g.Key, g.Sum(n => Of(n, ProcessMemory)), g.Sum(n => Of(n, ProcessSwap)), g.Sum(n => Of(n, ProcessCpu)) / cores)).ToList();
        return Biggest(all);
    }

    public static IReadOnlyList<ProcessReading> Biggest(IReadOnlyList<ProcessReading> all) =>
        all.OrderByDescending(p => p.MemMb).Take(10).Concat(all.OrderByDescending(p => p.SwapMb).Take(4)).Concat(all.OrderByDescending(p => p.CpuPercent).Take(4))
            .Distinct().Where(p => p.MemMb >= 1 || p.CpuPercent >= 3).OrderByDescending(p => p.MemMb).ToList();

    /// <summary>The processor's temperature: its package sensor, or else the hottest core.</summary>
    public static double? CpuTemp(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> charts)
    {
        var cores = charts.Where(c => c.Key.StartsWith("sensors.temperature_", StringComparison.Ordinal) && (c.Key.Contains("coretemp") || c.Key.Contains("k10temp")) && c.Value.Count > 0)
            .Select(c => (c.Key, C: c.Value.Values.First())).ToList();
        return cores.Count == 0 ? null : cores.FirstOrDefault(c => c.Key.Contains("Package") || c.Key.Contains("Tctl")) is { Key: not null } package ? package.C : cores.Max(c => c.C);
    }

    private static string Friendly(string name) => name.StartsWith("next-server", StringComparison.Ordinal) ? "the Next.js web apps" : name.Replace('_', ' ');

    public static IReadOnlyList<string>? Alarms(string json, IReadOnlyList<string> ignore) => Parse(json)?["alarms"] is not JsonObject all ? null
        : all.Where(a => a.Value?["status"]?.ToString() is "CRITICAL" or "WARNING").Select(a => a.Value!["summary"]?.ToString() ?? a.Key).Distinct().Where(a => !ignore.Contains(a, StringComparer.OrdinalIgnoreCase)).Take(5).ToList();

    private static JsonNode? Parse(string json)
    {
        try { return JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static double? Number(JsonNode? n) => n is JsonValue v ? v.TryGetValue<double>(out var d) ? d
        : double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : null : null;
}
