using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jarvis.Core.Watch;

[JsonConverter(typeof(JsonStringEnumConverter<Level>))]
public enum Level { Notice, Warning, Critical }

/// <summary>When a measurement is an incident: from <see cref="Warn"/> (or <see cref="Critical"/>) on, for <see cref="Minutes"/> without a break. 0 turns that level off.</summary>
public sealed class Limit
{
    public double Warn { get; set; }
    public double Critical { get; set; }
    public double Minutes { get; set; }
}

/// <summary>Something he did on purpose, so its consequences aren't reported as faults: "one RAM stick is on loan".</summary>
public sealed class KnownChange
{
    public string Device { get; set; } = "";
    /// <summary>As he'd say it, after "because": "one 8 GB RAM stick is on loan to Server Two".</summary>
    public string What { get; set; } = "";
    /// <summary>The incidents it explains: "swap", "hardware", … They're kept and explained, but only written down, not sent.</summary>
    public List<string> Kinds { get; set; } = [];
    public DateTime? Until { get; set; }
}

/// <summary>config/watch.json. Everything has a default, so the file may hold only what differs.</summary>
public sealed class WatchSettings
{
    public bool Enabled { get; set; } = true;
    public int EverySeconds { get; set; } = 60;
    /// <summary>Containers and the report over SSH cost more: once in this many rounds.</summary>
    public int FullEvery { get; set; } = 2;
    /// <summary>What's sent to the phone: "warning" and up, or only "critical", or "notice" for everything.</summary>
    public Level NotifyFrom { get; set; } = Level.Warning;
    /// <summary>The same incident coming and going is told once in this time (getting critical is always told).</summary>
    public int CooldownMinutes { get; set; } = 60;
    /// <summary>A critical one that's still there is told again after this long. 0: never.</summary>
    public int RemindHours { get; set; } = 6;
    /// <summary>Good for this long before it counts as over.</summary>
    public double ClearMinutes { get; set; } = 2;
    /// <summary>"23:00" and "08:00": in between only critical ones are sent, the rest waits for the morning.</summary>
    public string QuietFrom { get; set; } = "";
    public string QuietTo { get; set; } = "";
    public Dictionary<string, Limit> Limits { get; set; } = [];
    /// <summary>Other limits for one machine, by its id.</summary>
    public Dictionary<string, Dictionary<string, Limit>> DeviceLimits { get; set; } = [];
    public List<KnownChange> Known { get; set; } = [];

    /// <summary>What's normal for home servers: only what lasts counts, short peaks are what a computer is for.</summary>
    public static readonly IReadOnlyDictionary<string, Limit> Defaults = new Dictionary<string, Limit>
    {
        [Kinds.Cpu] = new() { Warn = 90, Minutes = 10 },
        [Kinds.Temperature] = new() { Warn = 85, Critical = 95, Minutes = 3 },
        [Kinds.Gpu] = new() { Warn = 97, Minutes = 60 },
        [Kinds.GpuTemperature] = new() { Warn = 84, Critical = 92, Minutes = 3 },
        [Kinds.Vram] = new() { Warn = 97, Minutes = 15 },
        [Kinds.Memory] = new() { Warn = 92, Critical = 97, Minutes = 5 },
        [Kinds.Pressure] = new() { Warn = 10, Critical = 40, Minutes = 3 },
        [Kinds.Swap] = new() { Warn = 80, Minutes = 10 },
        [Kinds.Disk] = new() { Warn = 90, Critical = 96, Minutes = 2 },
        [Kinds.Service] = new() { Critical = 1, Minutes = 2 },
        [Kinds.Container] = new() { Warn = 1, Minutes = 3 },
        [Kinds.Unit] = new() { Warn = 1, Minutes = 2 },
        [Kinds.Unreachable] = new() { Critical = 1, Minutes = 3 },
        [Kinds.Alarm] = new() { Warn = 1, Minutes = 5 },
        [Kinds.Security] = new() { Warn = 1, Minutes = 3 },
    };

    public Limit For(string device, string kind) =>
        DeviceLimits.GetValueOrDefault(device)?.GetValueOrDefault(kind) ?? Limits.GetValueOrDefault(kind) ?? Defaults.GetValueOrDefault(kind) ?? new();

    public KnownChange? KnownFor(string device, string kind, DateTime now) =>
        Known.FirstOrDefault(k => k.Device == device && k.Kinds.Contains(kind) && (k.Until is not { } until || now < until));

    public bool Quiet(DateTime now) => TimeOnly.TryParse(QuietFrom, out var from) && TimeOnly.TryParse(QuietTo, out var to) && TimeOnly.FromDateTime(now).IsBetween(from, to);

    public string? Problem()
    {
        if (EverySeconds is < 15 or > 3600) return "every_seconds must be 15 to 3600";
        if (FullEvery is < 1 or > 60) return "full_every must be 1 to 60";
        if (CooldownMinutes < 0 || RemindHours < 0 || ClearMinutes < 0) return "times can't be negative";
        if (Limits.Keys.Concat(DeviceLimits.Values.SelectMany(d => d.Keys)).FirstOrDefault(k => !Defaults.ContainsKey(k)) is { } odd) return $"there's no limit called \"{odd}\" (there are: {string.Join(", ", Defaults.Keys)})";
        if (Known.Any(k => k.Device.Length == 0 || k.What.Length == 0)) return "a known change needs a device and a what";
        if ((QuietFrom.Length > 0 || QuietTo.Length > 0) && !(TimeOnly.TryParse(QuietFrom, out _) && TimeOnly.TryParse(QuietTo, out _))) return "quiet_from and quiet_to must both be times like \"23:00\"";
        return null;
    }

    public static WatchSettings Load(string file, out string? problem)
    {
        problem = null;
        if (!File.Exists(file)) return new();
        try
        {
            var read = JsonSerializer.Deserialize<WatchSettings>(File.ReadAllText(file), Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? new();
            return (problem = read.Problem()) is null ? read : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return new();
        }
    }
}

/// <summary>The kinds of incident: names in the settings and the history. A camera or a smart device brings its own beside these.</summary>
public static class Kinds
{
    public const string Cpu = "cpu", Temperature = "temperature", Gpu = "gpu", GpuTemperature = "gpu_temperature", Vram = "vram", Memory = "memory", Pressure = "pressure", Swap = "swap", Disk = "disk",
        Service = "service", Container = "container", Unit = "unit", Unreachable = "unreachable", Restart = "restart", Hardware = "hardware", Alarm = "alarm", Security = "security";
}
