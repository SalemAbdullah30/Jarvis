using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// Measures his machines, when asked and for the watch (Watcher). This one from /proc and /sys; the others from their Netdata over Tailscale (HTTPS,
/// reads only), with an optional fixed report over SSH for what Netdata doesn't have there. Adding a kind of source: one more method here.
/// </summary>
internal sealed class DeviceMonitor(string keyFolder) : IDeviceMonitor, IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
    }) { Timeout = TimeSpan.FromSeconds(8), DefaultRequestVersion = HttpVersion.Version20 };

    public void Dispose() => _http.Dispose();

    public Task<DeviceAnswer> ReadAsync(Jarvis.Core.Devices.Device device, CancellationToken ct) => ReadAsync(device, light: false, ct);
    public Task<DeviceAnswer> ReadLightAsync(Jarvis.Core.Devices.Device device, CancellationToken ct) => ReadAsync(device, light: true, ct);

    private async Task<DeviceAnswer> ReadAsync(Jarvis.Core.Devices.Device device, bool light, CancellationToken outer)
    {
        // One limit for the whole reading, so no answer waits longer than this for a machine that hangs.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(outer);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var ct = limit.Token;
        var services = ServicesAsync(device, outer);
        async Task<IReadOnlyList<ServiceReading>?> Up() { try { return await services.ConfigureAwait(false); } catch (OperationCanceledException) { return null; } }
        try
        {
            var report = light ? Task.FromResult<MonitorReport?>(null) : ReportAsync(device, ct);
            var (reading, problem) = device.IsSelf ? (await LocalAsync(ct).ConfigureAwait(false), null) : await NetdataAsync(device, light, ct).ConfigureAwait(false);
            var up = await Up().ConfigureAwait(false);
            var more = await report.ConfigureAwait(false);
            if (reading is null) return new(device, null, problem, up);
            reading = reading with { Services = up };
            return new(device, more is null ? reading : reading.With(more), null, up);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !outer.IsCancellationRequested)
        {
            if (!light) Log.Write($"Devices: {device.Id}: {ex.Message}");
            return new(device, null, ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                ? "it didn't prove who it is, so I don't trust its answer" : "it doesn't answer over Tailscale", await Up().ConfigureAwait(false));
        }
    }

    // ------------------------------------------------------------ Netdata

    private async Task<(DeviceReading?, string?)> NetdataAsync(Jarvis.Core.Devices.Device d, bool light, CancellationToken ct)
    {
        var root = d.Url.TrimEnd('/') + "/api/v1/";
        async Task<string> Get(string path)
        {
            using var r = await _http.GetAsync(root + path, ct).ConfigureAwait(false);
            return r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : "";
        }
        // Who it is comes first: the certificate proved the name, this proves it's the same machine as when it was added.
        var info = await Get("info").ConfigureAwait(false);
        if (Netdata.MachineId(info) is not { } id) return (null, "it's there, but its monitoring isn't answering");
        if (id != d.MachineId)
        {
            Log.Write($"Devices: {d.Id} answered with machine id {id}, not the one in devices.json. Not used.");
            return (null, "the machine that answers isn't the one I know");
        }
        string Average(string chart) => $"data?chart={chart}&after=-5&points=1&group=average&format=json";
        var cpu = Get(Average("system.cpu"));
        var net = Get(Average("system.net"));
        var containers = light ? Task.FromResult("") : Get("function?function=containers-vms");
        var alarms = Get("alarms?active");
        var all = Get("allmetrics?format=json&filter=" + Uri.EscapeDataString($"system.ram mem.available mem.swap system.uptime disk_space.* sensors.temperature_*_input app.*{Netdata.ProcessMemory} app.*{Netdata.ProcessSwap} app.*{Netdata.ProcessCpu} mem.swapio system.memory_some_pressure"));
        await Task.WhenAll(cpu, net, containers, alarms, all).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charts = Netdata.Charts(await all.ConfigureAwait(false), now);
        var busy = Netdata.Values(await cpu.ConfigureAwait(false), now);
        if (busy is null && charts.Count == 0) return (null, "its monitoring has no fresh measurements");
        double? V(string chart, string name) => charts.TryGetValue(chart, out var c) && c.TryGetValue(name, out var v) ? v : null;
        var (used, total) = Netdata.Memory(charts);
        var traffic = Netdata.Values(await net.ConfigureAwait(false), now);
        return (new DeviceReading
        {
            CpuPercent = busy?.Where(x => x.Key is not ("idle" or "iowait")).Sum(x => x.Value),
            CpuTempC = Netdata.CpuTemp(charts),
            MemTotalGb = total, MemUsedGb = used,
            SwapUsedGb = V("mem.swap", "used") / 1024, SwapTotalGb = (V("mem.swap", "used") + V("mem.swap", "free")) / 1024,
            Disks = Netdata.Disks(charts),
            NetInMbps = traffic is not null && traffic.TryGetValue("received", out var rx) ? Math.Abs(rx) / 1000 : null,
            NetOutMbps = traffic is not null && traffic.TryGetValue("sent", out var tx) ? Math.Abs(tx) / 1000 : null,
            Uptime = V("system.uptime", "uptime") is { } s ? TimeSpan.FromSeconds(s) : null,
            Containers = Netdata.Containers(await containers.ConfigureAwait(false), Netdata.Cores(info)),
            Processes = Netdata.Processes(charts, Netdata.Cores(info)),
            MemPressure = V("system.memory_some_pressure", "some 60"),
            SwapKbps = V("mem.swapio", "in") is { } swapIn ? Math.Abs(swapIn) + Math.Abs(V("mem.swapio", "out") ?? 0) : null,
            Alarms = Netdata.Alarms(await alarms.ConfigureAwait(false), d.IgnoreAlarms),
        }, null);
    }

    // ------------------------------------------------------------ services: does the page answer?

    private async Task<IReadOnlyList<ServiceReading>?> ServicesAsync(Jarvis.Core.Devices.Device d, CancellationToken ct) => d.Services.Count == 0 ? null
        : await Task.WhenAll(d.Services.Select(async s =>
        {
            try
            {
                using var r = await _http.GetAsync(s.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                return new ServiceReading(s.Name, (int)r.StatusCode < 500, (int)r.StatusCode < 500 ? "answers" : $"answers with error {(int)r.StatusCode}");
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return new ServiceReading(s.Name, false, "doesn't answer");
            }
        })).ConfigureAwait(false);

    // ------------------------------------------------------------ the fixed report over SSH

    private readonly Dictionary<string, DateTime> _notBefore = [];

    /// <summary>The key, made by the installer. The other machine runs its one report whatever is asked, so nothing is asked.</summary>
    private async Task<MonitorReport?> ReportAsync(Jarvis.Core.Devices.Device d, CancellationToken ct)
    {
        var key = Path.Combine(keyFolder, "key");
        if (d.Report is not { } r || !File.Exists(key)) return null;
        lock (_notBefore) if (_notBefore.TryGetValue(d.Id, out var wait) && DateTime.UtcNow < wait) return null;
        try
        {
            var hosts = Path.Combine(keyFolder, "known_hosts." + r.Host);
            await File.WriteAllTextAsync(hosts, $"{(r.Port == 22 ? r.Host : $"[{r.Host}]:{r.Port}")} {r.HostKey}\n", ct).ConfigureAwait(false);
            var info = new ProcessStartInfo("/usr/bin/ssh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
            foreach (var a in new[]
                     {
                         "-4", "-F", "/dev/null", "-T", "-p", r.Port.ToString(CultureInfo.InvariantCulture), "-i", key, "-l", r.User, "-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "StrictHostKeyChecking=yes", "-o", $"UserKnownHostsFile={hosts}",
                         "-o", "GlobalKnownHostsFile=/dev/null", "-o", "HostKeyAlgorithms=ssh-ed25519", "-o", "ConnectTimeout=4", "-o", "ClearAllForwardings=yes", "-o", "LogLevel=ERROR", r.Host,
                     })
                info.ArgumentList.Add(a);
            using var p = Process.Start(info)!;
            p.StandardInput.Close();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var error = p.StandardError.ReadToEndAsync(limit.Token);
                var text = await p.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
                await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                if (MonitorReport.Parse(text) is { } report) return report;
                // Not set up there yet, or refused: don't knock again for a while, so its SSH guard doesn't take JARVIS for an attacker.
                Log.Write($"Devices: {d.Id} gave no report over SSH ({(await error.ConfigureAwait(false)).Trim().Split('\n')[^1]}). Trying again in 10 minutes.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                p.Kill(entireProcessTree: true);
                Log.Write($"Devices: {d.Id}'s report over SSH took too long.");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Devices: {d.Id}'s report: {ex.Message}");
        }
        lock (_notBefore) _notBefore[d.Id] = DateTime.UtcNow.AddMinutes(10);
        return null;
    }

    // ------------------------------------------------------------ this machine

    private static async Task<DeviceReading> LocalAsync(CancellationToken ct)
    {
        var traffic = LocalReading.Traffic(HealthReader.TryRead("/proc/net/dev"), Physical);
        var clock = Stopwatch.StartNew();
        var moved = LocalReading.SwapMoved(HealthReader.TryRead("/proc/vmstat"));
        var ticks = Programs().ToDictionary(p => p, p => LocalReading.Ticks(HealthReader.TryRead(Path.Combine(p, "stat"))));
        var health = await HealthReader.ReadAsync(ct).ConfigureAwait(false);
        var gpu = await GpuAsync(ct).ConfigureAwait(false);
        if (clock.Elapsed < TimeSpan.FromSeconds(1)) await Task.Delay(TimeSpan.FromSeconds(1) - clock.Elapsed, ct).ConfigureAwait(false);
        var later = LocalReading.Traffic(HealthReader.TryRead("/proc/net/dev"), Physical);
        var perSecond = clock.Elapsed.TotalSeconds * 1_000_000 / 8;
        var swap = LocalReading.Swap(HealthReader.TryRead("/proc/meminfo"));
        var seconds = clock.Elapsed.TotalSeconds;
        // Linux counts processor time in hundredths of a second, for each core.
        var programs = Programs().Select(p => LocalReading.Process(HealthReader.TryRead(Path.Combine(p, "status"))) is { } one ? one with
        {
            CpuPercent = ticks.TryGetValue(p, out var before) ? Math.Max(0, LocalReading.Ticks(HealthReader.TryRead(Path.Combine(p, "stat"))) - before) / seconds / Environment.ProcessorCount : 0,
        } : null).OfType<ProcessReading>().ToList();
        return new DeviceReading
        {
            CpuPercent = health.CpuPercent, CpuTempC = health.CpuTempC, Gpu = gpu, MemUsedGb = health.MemUsedGb, MemTotalGb = health.MemTotalGb, SwapUsedGb = swap.Used, SwapTotalGb = swap.Total,
            Disks = [new("/", health.DiskTotalGb - health.DiskFreeGb, health.DiskTotalGb, health.DiskFreeGb)], Uptime = health.Uptime,
            NetInMbps = Math.Max(0, later.In - traffic.In) / perSecond, NetOutMbps = Math.Max(0, later.Out - traffic.Out) / perSecond,
            Processes = Netdata.Biggest(programs.GroupBy(p => p.Name).Select(g => new ProcessReading(g.Key, g.Sum(p => p.MemMb), g.Sum(p => p.SwapMb), g.Sum(p => p.CpuPercent))).ToList()),
            MemPressure = LocalReading.Pressure(HealthReader.TryRead("/proc/pressure/memory")),
            SwapKbps = Math.Max(0, LocalReading.SwapMoved(HealthReader.TryRead("/proc/vmstat")) - moved) / seconds,
            Containers = OwnContainers(),
        };
    }

    private static IEnumerable<string> Programs() => Directory.GetDirectories("/proc").Where(p => char.IsAsciiDigit(Path.GetFileName(p)[0]));
    private static bool Physical(string name) => Directory.Exists($"/sys/class/net/{name}/device");

    /// <summary>Running containers from their cgroups, which anyone may read: no Docker access needed. Names aren't in there.</summary>
    private static List<ContainerReading> OwnContainers()
    {
        const string slice = "/sys/fs/cgroup/system.slice";
        return !Directory.Exists(slice) ? [] : Directory.GetDirectories(slice, "docker-*.scope").Select(c => new ContainerReading(Path.GetFileName(c)["docker-".Length..^".scope".Length], "", null,
            double.TryParse(HealthReader.TryRead(Path.Combine(c, "memory.current")), out var bytes) ? bytes / 1024 / 1024 : null)).ToList();
    }

    /// <summary>NVIDIA's own tool when its driver is there; otherwise what the open driver shows: the name and the temperature.</summary>
    private static async Task<GpuReading?> GpuAsync(CancellationToken ct)
    {
        if (File.Exists("/usr/bin/nvidia-smi"))
        {
            var (exit, output, _) = await Tool.RunAsync("nvidia-smi", ["--query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total", "--format=csv,noheader,nounits"], TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            if (exit == 0 && MonitorReport.Parse("jarvis-monitor|1\ngpu|" + output.Split('\n')[0].Replace(", ", "|"))?.Gpu is { } full) return full;
        }
        foreach (var chip in Directory.Exists("/sys/class/hwmon") ? Directory.GetDirectories("/sys/class/hwmon") : [])
            if (HealthReader.TryRead(Path.Combine(chip, "name")).Trim() is "nouveau" or "amdgpu" && double.TryParse(HealthReader.TryRead(Path.Combine(chip, "temp1_input")), NumberStyles.Float, CultureInfo.InvariantCulture, out var milli))
                return new GpuReading("graphics card", null, milli / 1000, null, null);
        return null;
    }
}
