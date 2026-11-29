using System.Diagnostics;
using System.Net.NetworkInformation;
using Jarvis.Core.Hud;

namespace Jarvis.App.Tools;

/// <summary>
/// Network and Bluetooth for the pill and the Connections page. The adapters come from .NET's network list
/// (so a wired PC shows "Ethernet"), the Wi-Fi name from netsh, the radios from Windows' radio list, and the
/// connected Bluetooth devices from Windows' device list. Each part answers on its own: one failing never
/// blanks the others.
/// </summary>
internal static class ConnectionsReader
{
    private static readonly string[] Virtual = ["virtual", "hyper-v", "vmware", "virtualbox", "vpn", "tap-", "tunnel", "loopback", "wan miniport", "bluetooth", "npcap", "zerotier", "tailscale", "wireguard"];

    public static async Task<LinkStatus> ReadAsync(CancellationToken ct, Action<string>? log = null)
    {
        var (wired, wirelessUp) = Adapters(log);
        var wifiText = wirelessUp || wired is null ? await NetshAsync(ct).ConfigureAwait(false) : null;
        var (wifiOn, wifiName) = wifiText is null ? ((bool?)null, (string?)null) : LinkStatus.ParseWifi(wifiText);
        var wifiRadio = await Try(() => QuickSettings.Radio(1, null), log, "Wi-Fi radio").ConfigureAwait(false);
        if (wifiRadio is { Ok: true } w) wifiOn ??= LinkStatus.ParseRadio(w.Message);
        var btRadio = await Try(() => QuickSettings.Radio(3, null), log, "Bluetooth radio").ConfigureAwait(false);
        var bluetoothOn = btRadio is { Ok: true } b ? LinkStatus.ParseRadio(b.Message) : null;
        IReadOnlyList<string> devices = [];
        try { devices = await BluetoothDevices.ConnectedAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log?.Write($"Connections: Bluetooth devices: {ex.Message}"); }
        if (devices.Count > 0) bluetoothOn ??= true;
        return new LinkStatus(wifiOn, wifiName, bluetoothOn, devices, wired);
    }

    /// <summary>The wired adapter's label when one is online, and whether a Wi-Fi adapter is up.</summary>
    private static (string? Wired, bool WirelessUp) Adapters(Action<string>? log)
    {
        try
        {
            string? wired = null;
            var wireless = false;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                var text = (nic.Name + " " + nic.Description).ToLowerInvariant();
                if (Virtual.Any(text.Contains)) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) wireless = true;
                else if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                         && nic.GetIPProperties().GatewayAddresses.Count > 0)
                    wired ??= "Ethernet";
            }
            return (wired, wireless);
        }
        catch (NetworkInformationException ex)
        {
            log?.Write($"Connections: adapters: {ex.Message}");
            return (null, false);
        }
    }

    private static async Task<(bool Ok, string Message)?> Try(Func<(bool Ok, string Message)> work, Action<string>? log, string what)
    {
        try { return await Task.Run(work).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.Write($"Connections: {what}: {ex.Message}");
            return null;
        }
    }

    /// <summary>`netsh wlan show interfaces`, or null when netsh can't run or doesn't answer in 5 seconds.</summary>
    private static async Task<string?> NetshAsync(CancellationToken ct)
    {
        try
        {
            var start = new ProcessStartInfo("netsh.exe", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(start);
            if (process is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var text = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return text;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return null;
        }
    }

    private static void Write(this Action<string> log, string line) => log(line);
}
