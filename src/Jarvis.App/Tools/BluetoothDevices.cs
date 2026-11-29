using System.Diagnostics;
using System.Text;

namespace Jarvis.App.Tools;

/// <summary>
/// The Bluetooth devices connected right now (headsets, mics, speakers), by friendly name. Asked through
/// PowerShell's PnP properties, so it needs no WinRT plumbing. Runs in the background; the notch shows the last answer.
/// </summary>
internal static class BluetoothDevices
{
    // Connected devices only: the adapter and paired-but-away devices are skipped.
    private const string Script =
        "Get-PnpDevice -Class Bluetooth -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'OK' } | ForEach-Object { " +
        "$c = Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName '{83DA6326-97A6-4088-9453-A1923F573B29} 15' -ErrorAction SilentlyContinue; " +
        "if ($c -and $c.Data -eq $true) { $_.FriendlyName } }";

    public static async Task<IReadOnlyList<string>> ConnectedAsync(CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start);
        if (process is null) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var text = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        return text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).Distinct().Take(4).ToList();
    }
}
