using System.Net.Sockets;
using System.Text;
using Jarvis.Core.Control;
using Jarvis.Core.Devices;

namespace Jarvis.Server;

/// <summary>
/// Reaches the helper on each machine: this one through its socket, another over SSH with a key that can only talk to that helper.
/// A new kind of machine (the Windows PC) is one more way here; what may be done there stays that machine's own list.
/// </summary>
internal sealed class RemoteHands(string keyFolder) : IRemoteHands
{
    public async Task<string?> AskAsync(Jarvis.Core.Devices.Device device, string line, TimeSpan limit, CancellationToken ct)
    {
        if (device.Control is not { } c) return null;
        var (text, problem) = c.Via == "local" ? await LocalAsync(c.Socket, line, limit, ct).ConfigureAwait(false)
            : await Ssh.RunAsync(c.Host, c.Port, c.User, c.HostKey, Path.Combine(keyFolder, "key"), line, limit, ct).ConfigureAwait(false);
        if (text is null) Log.Write($"Control: no answer from {device.Id} ({problem}).");
        // Never the logs themselves, nor the one-time confirmation.
        var words = line.Split(' ');
        if (words is ["1", "do", _, ..]) Log.Write($"Control: {device.Id}: {string.Join(' ', words.Skip(3))}: {text?.Split('\n')[0] ?? "no answer"}");
        return text;
    }

    private static async Task<(string?, string)> LocalAsync(string path, string line, TimeSpan limit, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(limit);
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), within.Token).ConfigureAwait(false);
            await using var stream = new NetworkStream(socket);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\n"), within.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = await reader.ReadToEndAsync(within.Token).ConfigureAwait(false);
            return (text.Length > 0 ? text : null, "it closed without an answer");
        }
        catch (Exception ex) when (ex is SocketException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, ex is OperationCanceledException ? "it took too long" : ex.Message);
        }
    }
}
