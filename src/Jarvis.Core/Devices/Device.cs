using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Devices;

/// <summary>A production service that's checked by asking it for a page: name, address, and what else he may call it.</summary>
public sealed class DeviceService
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public List<string> Aka { get; set; } = [];
}

/// <summary>The second, optional source on a Linux machine: a fixed report over SSH (scripts/linux/monitor). The key can do nothing else.</summary>
public sealed class DeviceReportSettings
{
    public string Host { get; set; } = "";
    public string User { get; set; } = "jarvis-monitor";
    public int Port { get; set; } = 22;
    /// <summary>The machine's own SSH key ("ssh-ed25519 AAAA…"): anything else answering there is refused.</summary>
    public string HostKey { get; set; } = "";
}

/// <summary>The way to a machine's list of approved actions (scripts/linux/control). Without it, JARVIS can only look at the machine.</summary>
public sealed class DeviceControlSettings
{
    /// <summary>"ssh" (another Linux machine), or "local" (this one, through its own socket). A PC gets a kind of its own when it's there.</summary>
    public string Via { get; set; } = "ssh";
    public string Host { get; set; } = "";
    public string User { get; set; } = "jarvis-control";
    public int Port { get; set; } = 22;
    /// <summary>The machine's own SSH key ("ssh-ed25519 AAAA…"): anything else answering there is refused.</summary>
    public string HostKey { get; set; } = "";
    public string Socket { get; set; } = "/run/jarvis-control.sock";
}

/// <summary>One machine JARVIS knows. A new one is a new entry in config/devices.json, not new code.</summary>
public sealed class Device
{
    /// <summary>Short and permanent: "server1".</summary>
    public string Id { get; set; } = "";
    /// <summary>How he says it: "Server One".</summary>
    public string Name { get; set; } = "";
    /// <summary>Other things he may call it: "production server".</summary>
    public List<string> Aka { get; set; } = [];
    /// <summary>"server" or "pc".</summary>
    public string Kind { get; set; } = "server";
    /// <summary>Not answering is an incident. Left out: true for a server, false for a PC, which may just be off.</summary>
    public bool? AlwaysOn { get; set; }
    public string Role { get; set; } = "";
    /// <summary>Where the measurements come from: "local" (this machine) or "netdata".</summary>
    public string Source { get; set; } = "netdata";
    public string Url { get; set; } = "";
    /// <summary>Netdata's own id for the machine. An answer with another id isn't this machine, so it isn't used.</summary>
    public string MachineId { get; set; } = "";
    public DeviceReportSettings? Report { get; set; }
    public DeviceControlSettings? Control { get; set; }
    public List<DeviceService> Services { get; set; } = [];
    /// <summary>Alarms of its monitoring that he knows about and doesn't want to hear ("Memory inventory loss" while a stick is lent out).</summary>
    public List<string> IgnoreAlarms { get; set; } = [];

    public bool ExpectedUp => AlwaysOn ?? Kind == "server";
    public bool IsSelf => Source == "local";
}

/// <summary>The machines JARVIS knows, from config/devices.json. Without the file: only the one he runs on.</summary>
public sealed partial class DeviceRegistry(IReadOnlyList<Device> devices)
{
    private sealed class Shape { public List<Device> Devices { get; set; } = []; }

    public IReadOnlyList<Device> All { get; } = devices;
    public Device? Self => All.FirstOrDefault(d => d.IsSelf);
    public IReadOnlyList<Device> Servers => All.Where(d => d.Kind == "server").ToList();
    public Device? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    public static DeviceRegistry OnlySelf => new([new Device { Id = "self", Name = "my server", Source = "local", Role = "this machine" }]);

    public static DeviceRegistry Load(string file, out string? problem)
    {
        problem = null;
        if (!File.Exists(file)) return OnlySelf;
        try
        {
            var read = JsonSerializer.Deserialize<Shape>(File.ReadAllText(file), Jarvis.Core.Config.JarvisConfig.JsonOptions)?.Devices ?? [];
            problem = Problem(read);
            return problem is null ? new(read) : OnlySelf;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return OnlySelf;
        }
    }

    /// <summary>What's wrong with the list, or null. Addresses are held to HTTPS, because a reading must come from the machine it's said to.</summary>
    public static string? Problem(IReadOnlyList<Device> all)
    {
        if (all.Count(d => d.IsSelf) != 1) return "exactly one device must have source \"local\"";
        if (all.Select(d => d.Id).Distinct().Count() != all.Count) return "two devices have the same id";
        foreach (var d in all)
        {
            if (d.Id.Length == 0 || d.Name.Length == 0) return "every device needs an id and a name";
            if (d.Kind is not ("server" or "pc")) return $"{d.Id}: kind must be server or pc";
            if (d.Source is not ("local" or "netdata")) return $"{d.Id}: source must be local or netdata";
            if (d.Source == "netdata" && !Https(d.Url)) return $"{d.Id}: url must be an https address";
            if (d.Source == "netdata" && d.MachineId.Length == 0) return $"{d.Id}: machine_id is missing";
            if (d.Services.FirstOrDefault(s => s.Name.Length == 0 || !Uri.TryCreate(s.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) is { } bad)
                return $"{d.Id}: service \"{bad.Name}\" needs a name and a web address";
            // These end up in ssh's arguments: nothing that could be read as an option or a command.
            if (d.Report is { } r && (!HostName().IsMatch(r.Host) || !UserName().IsMatch(r.User) || !HostKey().IsMatch(r.HostKey)))
                return $"{d.Id}: report needs a plain host, user and host_key (ssh-ed25519 …)";
            if (d.Control is { } c && (c.Via is not ("ssh" or "local") || c.Via == "local" != d.IsSelf || c.Via == "ssh" && (!HostName().IsMatch(c.Host) || !UserName().IsMatch(c.User) || !HostKey().IsMatch(c.HostKey))))
                return $"{d.Id}: control needs via \"local\" on this machine, or \"ssh\" with a plain host, user and host_key on another";
        }
        return null;
    }

    private static bool Https(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https";

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,200}$")]
    private static partial Regex HostName();
    [GeneratedRegex(@"^[a-z_][a-z0-9_-]{0,31}$")]
    private static partial Regex UserName();
    [GeneratedRegex(@"^ssh-ed25519 [A-Za-z0-9+/=]+$")]
    private static partial Regex HostKey();
}

public sealed record GpuReading(string Name, double? Percent, double? TempC, double? VramUsedGb, double? VramTotalGb);
public sealed record DiskReading(string Name, double UsedGb, double TotalGb, double FreeGb);
/// <param name="State">"running", "exited", … or "" when only its use is known.</param>
/// <param name="Health">"healthy", "unhealthy", "starting" or "" (it has no health check, or it isn't known).</param>
/// <param name="Status">Docker's own words: "Exited (137) 2 minutes ago".</param>
public sealed record ContainerReading(string Id, string Name, double? CpuPercent, double? MemMb, string State = "", string Health = "", string Status = "");
public sealed record ProcessReading(string Name, double MemMb, double SwapMb = 0, double CpuPercent = 0);
public sealed record ServiceReading(string Name, bool Ok, string Detail);

/// <summary>One machine at one moment. Null means "not measured", and is said as that; it's never filled in.</summary>
public sealed record DeviceReading
{
    public double? CpuPercent { get; init; }
    public double? CpuTempC { get; init; }
    public GpuReading? Gpu { get; init; }
    public double? MemUsedGb { get; init; }
    public double? MemTotalGb { get; init; }
    public double? SwapUsedGb { get; init; }
    public double? SwapTotalGb { get; init; }
    public IReadOnlyList<DiskReading>? Disks { get; init; }
    public double? NetInMbps { get; init; }
    public double? NetOutMbps { get; init; }
    public TimeSpan? Uptime { get; init; }
    public IReadOnlyList<ContainerReading>? Containers { get; init; }
    public IReadOnlyList<ProcessReading>? Processes { get; init; }
    public IReadOnlyList<ServiceReading>? Services { get; init; }
    public IReadOnlyList<string>? FailedUnits { get; init; }
    /// <summary>The share of the last minute in which programs stood waiting for memory: what "short of RAM" really means.</summary>
    public double? MemPressure { get; init; }
    /// <summary>Moving between RAM and swap now, both ways. Swap that's full but still costs nothing.</summary>
    public double? SwapKbps { get; init; }
    /// <summary>Alarms the machine's own monitoring is raising now.</summary>
    public IReadOnlyList<string>? Alarms { get; init; }

    /// <summary>The disk the system is on: "/" on Linux, C: on Windows.</summary>
    public DiskReading? MainDisk => Disks?.FirstOrDefault(d => d.Name is "/" or "C:") ?? Disks?.FirstOrDefault();

    public double? MemPercent => MemUsedGb is { } u && MemTotalGb is > 0 and { } t ? 100 * u / t : null;

    /// <summary>This, with what the report over SSH adds. Its containers bring names and health; how much they use stays from here.</summary>
    public DeviceReading With(MonitorReport more) => this with
    {
        Gpu = more.Gpu ?? Gpu,
        Disks = more.Disks.Count > 0 ? more.Disks : Disks,
        FailedUnits = more.FailedUnits,
        Containers = more.Containers is not { } named ? Containers : named.Select(c => (Containers ?? []).FirstOrDefault(m => Same(m.Id, c.Id)) is { } used
            ? c with { CpuPercent = used.CpuPercent, MemMb = used.MemMb } : c).ToList(),
    };

    private static bool Same(string a, string b) => a.Length >= 12 && b.Length >= 12 && a[..12] == b[..12];
}

/// <summary>Reading a machine, or the plain reason it couldn't be read.</summary>
/// <param name="Services">Asked separately, so they're known even when the machine's measurements aren't.</param>
public sealed record DeviceAnswer(Device Device, DeviceReading? Reading, string? Problem = null, IReadOnlyList<ServiceReading>? Services = null);

/// <summary>Reads a machine now. Nothing is cached: each question gets its own measurements.</summary>
public interface IDeviceMonitor
{
    Task<DeviceAnswer> ReadAsync(Device device, CancellationToken ct);
    /// <summary>The same without the dearer parts (containers and the report over SSH), for watching every minute.</summary>
    Task<DeviceAnswer> ReadLightAsync(Device device, CancellationToken ct) => ReadAsync(device, ct);
}
