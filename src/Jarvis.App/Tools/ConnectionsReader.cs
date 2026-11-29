using System.Diagnostics;
using Jarvis.Core.Hud;

namespace Jarvis.App.Tools;

/// <summary>
/// Wi-Fi and Bluetooth for the notch's Connections page: the Wi-Fi network (netsh), whether Bluetooth is on
/// (Windows' radio list, through QuickSettings), and the Bluetooth devices connected right now. Runs in the
/// background; the page shows the last answer.
/// </summary>
internal static class ConnectionsReader
{
    public static async Task<LinkStatus> ReadAsync(CancellationToken ct)
    {
        var wifi = ParseWifiOrUnknown(await NetshAsync(ct).ConfigureAwait(false));
        var radio = await Task.Run(() => QuickSettings.Radio(3, null), ct).ConfigureAwait(false);
        var bluetoothOn = radio.Ok ? LinkStatus.ParseRadio(radio.Message) : null;
        var devices = await BluetoothDevices.ConnectedAsync(ct).ConfigureAwait(false);
        return new LinkStatus(wifi.On, wifi.Name, bluetoothOn, devices);
    }

    private static (bool? On, string? Name) ParseWifiOrUnknown(string? text) =>
        text is null ? (null, null) : LinkStatus.ParseWifi(text);

    /// <summary>`netsh wlan show interfaces`, or null when netsh can't run or doesn't answer in 5 seconds.</summary>
    private static async Task<string?> NetshAsync(CancellationToken ct)
    {
        try
        {
            var start = new ProcessStartInfo("netsh.exe", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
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
}
