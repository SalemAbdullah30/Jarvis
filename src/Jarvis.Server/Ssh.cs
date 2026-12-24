using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Jarvis.Server;

/// <summary>SSH to a machine's restricted account: this key only, that machine's own key only, no forwarding, no shell to ask for.</summary>
internal static class Ssh
{
    /// <summary>What it printed, and what went wrong if it printed nothing. Text is null when there was no contact, or it took too long.</summary>
    public static async Task<(string? Text, string Problem)> RunAsync(string host, int port, string user, string hostKey, string key, string line, TimeSpan limit, CancellationToken ct)
    {
        try
        {
            var hosts = Path.Combine(Path.GetDirectoryName(key)!, "known_hosts." + host);
            var known = $"{(port == 22 ? host : $"[{host}]:{port}")} {hostKey}\n";
            if (!File.Exists(hosts) || await File.ReadAllTextAsync(hosts, ct).ConfigureAwait(false) != known) await File.WriteAllTextAsync(hosts, known, ct).ConfigureAwait(false);
            var info = new ProcessStartInfo("/usr/bin/ssh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
            foreach (var a in new[]
                     {
                         "-4", "-F", "/dev/null", "-T", "-p", port.ToString(CultureInfo.InvariantCulture), "-i", key, "-l", user, "-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "StrictHostKeyChecking=yes", "-o", $"UserKnownHostsFile={hosts}",
                         "-o", "GlobalKnownHostsFile=/dev/null", "-o", "HostKeyAlgorithms=ssh-ed25519", "-o", "ConnectTimeout=4", "-o", "ServerAliveInterval=10", "-o", "ClearAllForwardings=yes", "-o", "LogLevel=ERROR", "--", host,
                     })
                info.ArgumentList.Add(a);
            if (line.Length > 0) info.ArgumentList.Add(line);
            using var p = Process.Start(info)!;
            p.StandardInput.Close();
            using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
            within.CancelAfter(limit);
            try
            {
                var error = p.StandardError.ReadToEndAsync(within.Token);
                var text = await p.StandardOutput.ReadToEndAsync(within.Token).ConfigureAwait(false);
                await p.WaitForExitAsync(within.Token).ConfigureAwait(false);
                return (text.Length > 0 ? text : null, (await error.ConfigureAwait(false)).Trim().Split('\n')[^1]);
            }
            catch (OperationCanceledException)
            {
                p.Kill(entireProcessTree: true);
                ct.ThrowIfCancellationRequested();
                return (null, "it took too long");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }
}
