using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>RAM, CPU, GPU and processes. Read-only except kill, which honours the protected list.</summary>
internal sealed class SystemTools(ProtectedProcesses protectedProcesses)
{
    public string Status() => StatusAndSay().Text;

    /// <summary>The full numbers (for the HUD, the log and the model), and a short line to say (SystemSay).</summary>
    public (string Text, string Say) StatusAndSay()
    {
        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref memory);
        var usedGb = (memory.ullTotalPhys - memory.ullAvailPhys) / 1073741824.0;
        var totalGb = memory.ullTotalPhys / 1073741824.0;
        var cpu = CpuPercent(TimeSpan.FromMilliseconds(500));
        var top = TopByMemory(8);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"RAM: {usedGb:0.0} of {totalGb:0} GB used ({memory.dwMemoryLoad}%).");
        sb.AppendLine(CultureInfo.InvariantCulture, $"CPU: {cpu:0}% over the last half second.");
        sb.AppendLine("Most memory: " + string.Join(", ", top.Take(5).Select(p => $"{p.Name} {p.Mb:0} MB")));
        var gpu = Gpu();
        if (gpu is not null) sb.AppendLine(gpu);
        return (sb.ToString().TrimEnd(), SystemSay.Status(usedGb, totalGb, memory.dwMemoryLoad, cpu, top));
    }

    public string TopProcesses(string by) => TopProcessesAndSay(by).Text;

    public (string Text, string Say) TopProcessesAndSay(string by)
    {
        if (by.StartsWith("cpu", StringComparison.OrdinalIgnoreCase))
        {
            var top = TopByCpu(TimeSpan.FromSeconds(1), 8);
            var busy = top.Where(p => p.Percent >= 1).Take(2).Select(p => $"{AppNames.Display(p.Name)} at {p.Percent:0} percent").ToList();
            return ("Most CPU over the last second: " + string.Join(", ", top.Select(p => $"{p.Name} {p.Percent:0}%")),
                busy.Count == 0 ? "Nothing's working the processor hard right now." : $"The processor's busiest with {string.Join(", then ", busy)}.");
        }
        var memoryTop = TopByMemory(8);
        return ("Most memory (working set): " + string.Join(", ", memoryTop.Select(p => $"{p.Name} {p.Mb:0} MB")), SystemSay.Top(memoryTop));
    }

    public sealed record GpuReading(string Name, double Load, double VramUsedGb, double VramTotalGb, double TempC);

    public static (double UsedGb, double TotalGb, uint Load) Memory()
    {
        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref memory);
        return ((memory.ullTotalPhys - memory.ullAvailPhys) / 1073741824.0, memory.ullTotalPhys / 1073741824.0, memory.dwMemoryLoad);
    }

    public static List<(string Name, double Mb)> TopMemory(int count) => TopByMemory(count);

    public GpuReading? GpuNow()
    {
        try
        {
            var info = new ProcessStartInfo("nvidia-smi.exe",
                "--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(info);
            if (p is null) return null;
            var line = p.StandardOutput.ReadLine();
            p.WaitForExit(3000);
            var parts = line?.Split(',').Select(x => x.Trim()).ToArray();
            if (parts is not { Length: 5 }) return null;
            double D(string x) => double.Parse(x, CultureInfo.InvariantCulture);
            return new GpuReading(parts[0], D(parts[1]), D(parts[2]) / 1024, D(parts[3]) / 1024, D(parts[4]));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>One fixed, read-only nvidia-smi query. Null when there's no NVIDIA tool.</summary>
    public string? Gpu()
    {
        try
        {
            var info = new ProcessStartInfo("nvidia-smi.exe",
                "--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(info);
            if (p is null) return null;
            var line = p.StandardOutput.ReadLine();
            p.WaitForExit(3000);
            var parts = line?.Split(',').Select(s => s.Trim()).ToArray();
            if (parts is not { Length: 5 }) return null;
            return $"GPU: {parts[0]}, {parts[1]}% busy, {double.Parse(parts[2], CultureInfo.InvariantCulture) / 1024:0.0} of " +
                   $"{double.Parse(parts[3], CultureInfo.InvariantCulture) / 1024:0} GB video memory, {parts[4]} °C.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public (bool Ok, string Message) Kill(string spoken)
    {
        var name = ProtectedProcesses.Clean(spoken);
        var matches = Process.GetProcesses()
            .Where(p => string.Equals(p.ProcessName, name, StringComparison.OrdinalIgnoreCase)
                        || AppNames.Key(p.ProcessName) == AppNames.Key(name)
                        || AppNames.Key(AppNames.Friendly(p.ProcessName, "")) == AppNames.Key(name))
            .ToList();
        try
        {
            if (matches.Count == 0) return (false, $"Nothing called {name} is running.");
            var processName = matches[0].ProcessName;
            if (protectedProcesses.IsProtected(processName))
                return (false, $"{processName} is protected, so I won't close it. Closing it could crash Windows or JARVIS.");
            if (matches.Any(p => p.Id == Environment.ProcessId))
                return (false, "That's me. Use Quit JARVIS in the tray menu instead.");
            if (matches.Any(p => SafeSession(p) == 0))
                return (false, $"{processName} is a Windows service, so I won't close it.");

            var closed = 0;
            var failed = new List<string>();
            foreach (var p in matches)
            {
                try
                {
                    p.Kill();
                    if (p.WaitForExit(3000)) closed++;
                    else failed.Add($"pid {p.Id} didn't exit");
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    failed.Add($"pid {p.Id}: {ex.Message}");
                }
            }
            if (closed == 0) return (false, $"Couldn't close {processName}: {string.Join("; ", failed)}. It may be running as administrator.");
            var rest = failed.Count > 0 ? $" {failed.Count} couldn't be closed ({string.Join("; ", failed)})." : "";
            return (true, $"Closed {processName} ({closed} process{(closed == 1 ? "" : "es")}).{rest}");
        }
        finally
        {
            foreach (var p in matches) p.Dispose();
        }
    }

    private static int SafeSession(Process p)
    {
        try
        {
            return p.SessionId;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static double CpuPercent(TimeSpan window)
    {
        GetSystemTimes(out var idle1, out var kernel1, out var user1);
        Thread.Sleep(window);
        GetSystemTimes(out var idle2, out var kernel2, out var user2);
        var total = (kernel2 - kernel1) + (user2 - user1); // kernel time includes idle
        return total <= 0 ? 0 : 100.0 * (total - (idle2 - idle1)) / total;
    }

    private static List<(string Name, double Mb)> TopByMemory(int count)
    {
        var processes = Process.GetProcesses();
        try
        {
            return processes.GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: AppNames.Friendly(g.Key, g.Key), Mb: g.Sum(SafeWorkingSet) / 1048576.0))
                .Where(x => x.Name is not "Memory Compression" and not "Idle")
                .OrderByDescending(x => x.Mb).Take(count).ToList();
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    private static List<(string Name, double Percent)> TopByCpu(TimeSpan window, int count)
    {
        var first = Process.GetProcesses();
        var before = first.ToDictionary(p => p.Id, SafeCpu);
        Thread.Sleep(window);
        try
        {
            var cores = Environment.ProcessorCount;
            return first.Where(p => p.Id != 0)
                .Select(p => (p.ProcessName, Delta: SafeCpu(p) - before[p.Id]))
                .GroupBy(x => x.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: AppNames.Friendly(g.Key, g.Key), Percent: g.Sum(x => x.Delta.TotalMilliseconds) / window.TotalMilliseconds * 100 / cores))
                .OrderByDescending(x => x.Percent).Take(count).ToList();
        }
        finally
        {
            foreach (var p in first) p.Dispose();
        }
    }

    private static long SafeWorkingSet(Process p)
    {
        try
        {
            return p.WorkingSet64;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static TimeSpan SafeCpu(Process p)
    {
        try
        {
            p.Refresh();
            return p.TotalProcessorTime;
        }
        catch (Exception)
        {
            return TimeSpan.Zero;
        }
    }
}
