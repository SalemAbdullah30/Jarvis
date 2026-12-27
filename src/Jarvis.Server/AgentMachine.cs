using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;

namespace Jarvis.Server;

/// <summary>Restart, shut down and sleep, asked of systemd as the person signed in: what it allows him, it allows here, and nothing more. Never without his yes.</summary>
internal static class AgentPower
{
    public static async Task<JsonObject> DoAsync(string what, bool confirmed, CancellationToken ct)
    {
        static JsonObject No(string why) => new() { ["ok"] = false, ["say"] = why };
        var verb = what switch { "restart" => "reboot", "shutdown" => "poweroff", "sleep" => "suspend", _ => null };
        if (verb is null) return No("I can't do that.");
        if (!confirmed) return No("That needs your yes first.");
        // Asked first: "yes" means without a password. A refusal here changes nothing.
        var may = await Tool.RunAsync("busctl", ["call", "org.freedesktop.login1", "/org/freedesktop/login1", "org.freedesktop.login1.Manager", verb switch { "reboot" => "CanReboot", "poweroff" => "CanPowerOff", _ => "CanSuspend" }], TimeSpan.FromSeconds(5), ct);
        if (!may.Output.Contains("\"yes\"", StringComparison.Ordinal)) return No(may.Output.Contains("challenge", StringComparison.Ordinal) ? "Ubuntu wants a password for that there, usually because somebody else is signed in as well." : "That computer doesn't allow it.");
        Log.Write($"Power: {verb}, with his yes.");
        var r = await Tool.RunAsync("systemctl", ["--no-ask-password", verb], TimeSpan.FromSeconds(10), ct);
        return r.Exit == 0 || r.TimedOut ? new() { ["ok"] = true, ["say"] = "" } : No($"Ubuntu refused: {r.Output.Split('\n')[0]}");
    }
}

/// <summary>How this computer is doing: read from /proc and /sys, nothing installed for it.</summary>
internal static class AgentHealth
{
    public static async Task<JsonObject> ReadAsync(CancellationToken ct)
    {
        static (double Busy, double All) Cpu() { var n = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(); return (n.Sum() - n[3] - n[4], n.Sum()); }
        var a = Cpu();
        await Task.Delay(400, ct);
        var b = Cpu();
        var mem = File.ReadLines("/proc/meminfo").Select(l => l.Split(':')).ToDictionary(l => l[0], l => double.Parse(l[1].Trim().Split(' ')[0], CultureInfo.InvariantCulture) / 1024 / 1024);
        double? temp = null;
        try
        {
            foreach (var h in Directory.GetDirectories("/sys/class/hwmon").Where(h => File.ReadAllText(Path.Combine(h, "name")).Trim() is "coretemp" or "k10temp" or "zenpower"))
                if (File.Exists(Path.Combine(h, "temp1_input"))) temp = double.Parse(File.ReadAllText(Path.Combine(h, "temp1_input")), CultureInfo.InvariantCulture) / 1000;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
        var root = new DriveInfo("/");
        var top = await Tool.RunAsync("ps", ["-eo", "comm=,rss=,pcpu=", "--sort=-rss"], TimeSpan.FromSeconds(5), ct);
        return new()
        {
            ["cpu"] = Math.Round(100 * (b.Busy - a.Busy) / Math.Max(1, b.All - a.All), 1), ["cpu_temp"] = temp, ["mem_used"] = Math.Round(mem["MemTotal"] - mem["MemAvailable"], 1), ["mem_total"] = Math.Round(mem["MemTotal"], 1),
            ["disk_free"] = root.AvailableFreeSpace / 1_000_000_000, ["disk_total"] = root.TotalSize / 1_000_000_000, ["uptime"] = (long)(Environment.TickCount64 / 1000),
            ["processes"] = new JsonArray([.. top.Output.Split('\n').Take(12).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(l => l.Length >= 3)
                .Select(l => (JsonNode)new JsonObject { ["name"] = string.Join(' ', l[..^2]), ["mem"] = Math.Round(double.Parse(l[^2], CultureInfo.InvariantCulture) / 1024), ["cpu"] = double.Parse(l[^1], CultureInfo.InvariantCulture) })]),
        };
    }

    /// <summary>For waking it: the card that's on the home network, that network's broadcast address, and whether the card is set to listen while the computer is off.</summary>
    public static JsonObject? Card()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 && Directory.Exists($"/sys/class/net/{n.Name}/device")))
        {
            if (n.GetIPProperties() is not { GatewayAddresses.Count: > 0 } ip || ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) is not { } at) continue;
            var (address, mask) = (at.Address.GetAddressBytes(), at.IPv4Mask.GetAddressBytes());
            string? wakes = null;
            try { wakes = File.ReadAllText($"/sys/class/net/{n.Name}/device/power/wakeup").Trim(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new() { ["mac"] = n.GetPhysicalAddress().ToString(), ["broadcast"] = string.Join('.', address.Select((x, i) => (byte)(x | ~mask[i]))), ["wakes"] = wakes is null ? null : wakes == "enabled", ["wireless"] = Directory.Exists($"/sys/class/net/{n.Name}/wireless") };
        }
        return null;
    }
}
