using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using Jarvis.Core.Desktop;
using Microsoft.Win32;

namespace Jarvis.App.Tools;

/// <summary>Read-only facts about the PC: disks, biggest files and folders, installed apps, network.</summary>
internal static class PcInfo
{
    public static string DiskSpace()
    {
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable).ToList();
        if (drives.Count == 0) return "I can't read any drives.";
        return string.Join("\n", drives.Select(d =>
        {
            var used = d.TotalSize - d.AvailableFreeSpace;
            var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : $" ({d.VolumeLabel})";
            return $"{d.Name.TrimEnd('\\')}{label}: {Sizes.Human(d.AvailableFreeSpace)} free of {Sizes.Human(d.TotalSize)}, {100 * used / Math.Max(1, d.TotalSize)}% used.";
        }));
    }

    public static (bool Ok, string Message) BiggestFiles(string? folder, int count)
    {
        var es = FileTools.FindEs();
        if (es is null) return (false, "Finding big files needs Everything's es.exe, and I can't find it.");
        var info = new ProcessStartInfo(es) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in Sizes.BiggestFilesArguments(folder, count)) info.ArgumentList.Add(a);
        using var p = Process.Start(info);
        if (p is null) return (false, "es.exe didn't start.");
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(path => { try { return (path, size: new FileInfo(path).Length); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (path, size: -1L); } })
            .Where(x => x.size >= 0).Take(count).ToList();
        if (lines.Count == 0) return (true, "I didn't find any files there.");
        return (true, "Biggest files:\n" + string.Join("\n", lines.Select((x, i) => $"{i + 1}. {x.path} ({Sizes.Human(x.size)})")));
    }

    /// <summary>How big each folder inside `folder` is (default: the user folder). Stops counting after 12 seconds.</summary>
    public static string BiggestFolders(string? folder)
    {
        var root = string.IsNullOrWhiteSpace(folder) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : folder;
        if (!Directory.Exists(root)) return $"There's no folder {root}.";
        var deadline = DateTime.UtcNow.AddSeconds(12);
        var subs = SafeDirs(root).ToList();
        var sizes = new System.Collections.Concurrent.ConcurrentBag<(string Path, long Size, bool Partial)>();
        Parallel.ForEach(subs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, dir =>
        {
            var (size, partial) = Measure(dir, deadline);
            sizes.Add((dir, size, partial));
        });
        var top = sizes.OrderByDescending(s => s.Size).Take(8).ToList();
        if (top.Count == 0) return $"{root} has no folders I can read.";
        var any = top.Any(t => t.Partial);
        return $"Biggest folders in {root}:\n" + string.Join("\n", top.Select((t, i) => $"{i + 1}. {t.Path} ({(t.Partial ? "at least " : "")}{Sizes.Human(t.Size)})"))
            + (any ? "\n(Some were still being counted when I stopped.)" : "");
    }

    public static string FolderSize(string folder)
    {
        if (!Directory.Exists(folder)) return $"There's no folder {folder}.";
        var (size, partial) = Measure(folder, DateTime.UtcNow.AddSeconds(15));
        return $"{folder} is {(partial ? "at least " : "")}{Sizes.Human(size)}.";
    }

    private static (long Size, bool Partial) Measure(string folder, DateTime deadline)
    {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0)
        {
            if (DateTime.UtcNow > deadline) return (total, true);
            var dir = stack.Pop();
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
                {
                    try { total += f.Length; } catch (IOException) { }
                }
                foreach (var d in SafeDirs(dir)) stack.Push(d);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }
        return (total, false);
    }

    /// <summary>Subfolders, skipping links (junctions would count things twice or loop).</summary>
    private static IEnumerable<string> SafeDirs(string dir)
    {
        IEnumerable<DirectoryInfo> list;
        try { list = new DirectoryInfo(dir).EnumerateDirectories().ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { yield break; }
        foreach (var d in list)
            if ((d.Attributes & FileAttributes.ReparsePoint) == 0) yield return d.FullName;
    }

    public static string InstalledApps(string? filter)
    {
        var apps = new Dictionary<string, (string Version, long SizeKb, string Date)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, path) in new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        })
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is not string display || app.GetValue("SystemComponent") is int and 1) continue;
                var size = app.GetValue("EstimatedSize") is int kb ? kb : 0L;
                apps[display.Trim()] = (app.GetValue("DisplayVersion") as string ?? "", size, app.GetValue("InstallDate") as string ?? "");
            }
        }
        var list = apps.Select(a => (Name: a.Key, a.Value.Version, a.Value.SizeKb, a.Value.Date));
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var words = filter.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var found = list.Where(a => words.All(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).OrderBy(a => a.Name).Take(15).ToList();
            return found.Count == 0 ? $"Nothing installed matches \"{filter}\"."
                : string.Join("\n", found.Select((a, i) => $"{i + 1}. {a.Name}{(a.Version.Length > 0 ? " " + a.Version : "")}{(a.SizeKb > 0 ? $" ({Sizes.Human(a.SizeKb * 1024)})" : "")}"));
        }
        var biggest = list.Where(a => a.SizeKb > 0).OrderByDescending(a => a.SizeKb).Take(10).ToList();
        return $"{apps.Count} apps are installed. Biggest:\n" + string.Join("\n", biggest.Select((a, i) => $"{i + 1}. {a.Name} ({Sizes.Human(a.SizeKb * 1024)})"));
    }

    public static async Task<string> NetworkAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        var up = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Where(n => n.GetIPProperties().GatewayAddresses.Count > 0).ToList();
        if (up.Count == 0) return "No network connection is up.";
        foreach (var n in up)
        {
            var ip = n.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address;
            var kind = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : n.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet" : n.NetworkInterfaceType.ToString();
            sb.AppendLine($"{kind} \"{n.Name}\": {ip}, link {(n.Speed > 0 ? n.Speed / 1_000_000 + " Mbps" : "unknown")}.");
        }
        if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)) sb.AppendLine(WifiDetails());
        using var ping = new Ping();
        var gateway = up[0].GetIPProperties().GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address;
        if (gateway is not null) sb.AppendLine(await PingLine(ping, gateway.ToString(), "Router", ct));
        sb.AppendLine(await PingLine(ping, "1.1.1.1", "Internet", ct));
        return sb.ToString().Trim();
    }

    private static async Task<string> PingLine(Ping ping, string host, string label, CancellationToken ct)
    {
        try
        {
            var reply = await ping.SendPingAsync(System.Net.IPAddress.Parse(host), TimeSpan.FromMilliseconds(1500), cancellationToken: ct);
            return reply.Status == IPStatus.Success ? $"{label}: reachable, {reply.RoundtripTime} ms." : $"{label}: not answering ({reply.Status}).";
        }
        catch (PingException)
        {
            return $"{label}: not answering.";
        }
    }

    private static string WifiDetails()
    {
        try
        {
            var info = new ProcessStartInfo("netsh", "wlan show interfaces") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(info);
            if (p is null) return "";
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            string? Field(string name) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(name, StringComparison.OrdinalIgnoreCase) && l.Contains(':'))?.Split(':', 2)[1].Trim();
            var ssid = Field("SSID");
            var signal = Field("Signal");
            var band = Field("Band");
            return ssid is null ? "" : $"Wi-Fi network \"{ssid}\", signal {signal}{(band is null ? "" : $", {band}")}.";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "";
        }
    }
}
