using System.Diagnostics;
using System.Globalization;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>Reads the server's processor, memory, disk, temperatures and uptime from Linux (and nvidia-smi when there's a GPU).</summary>
internal static class HealthReader
{
    public static async Task<ServerSnapshot> ReadAsync(CancellationToken ct = default)
    {
        var before = ServerHealth.CpuTimes(TryRead("/proc/stat"));
        await Task.Delay(300, ct).ConfigureAwait(false);
        var after = ServerHealth.CpuTimes(TryRead("/proc/stat"));
        var cpu = before is { } b && after is { } a ? ServerHealth.CpuPercent(b, a) : 0;
        var (used, total) = ServerHealth.Memory(TryRead("/proc/meminfo"));
        var root = new DriveInfo("/");
        var zones = Directory.Exists("/sys/class/thermal")
            ? Directory.GetDirectories("/sys/class/thermal", "thermal_zone*").Select(z => (TryRead(Path.Combine(z, "type")), TryRead(Path.Combine(z, "temp"))))
            : [];
        const double gb = 1024d * 1024 * 1024;
        return new ServerSnapshot(cpu, used, total, root.AvailableFreeSpace / gb, root.TotalSize / gb, ServerHealth.CpuTemp(zones),
            ServerHealth.Uptime(TryRead("/proc/uptime")), await GpuTempAsync(ct).ConfigureAwait(false));
    }

    internal static string TryRead(string file)
    {
        try { return File.ReadAllText(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static async Task<double?> GpuTempAsync(CancellationToken ct)
    {
        if (!File.Exists("/usr/bin/nvidia-smi")) return null;
        try
        {
            var info = new ProcessStartInfo("/usr/bin/nvidia-smi", "--query-gpu=temperature.gpu --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var process = Process.Start(info);
            if (process is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var text = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            return double.TryParse(text.Split('\n')[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return null;
        }
    }
}
