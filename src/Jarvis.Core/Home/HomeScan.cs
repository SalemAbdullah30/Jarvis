using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Jarvis.Core.Home;

/// <summary>
/// Looks for devices, only when he asks for it and only on his own home network: mDNS, SSDP and the questions some brands answer by UDP. It asks who's there; it
/// signs in nowhere and changes nothing.
/// </summary>
public static class HomeScan
{
    public sealed record Net(IPAddress Address, IPAddress Mask)
    {
        public bool Has(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes().Zip(Address.GetAddressBytes(), Mask.GetAddressBytes()).All(x => (x.First & x.Third) == (x.Second & x.Third));
        public IPAddress Everyone => new([.. Address.GetAddressBytes().Zip(Mask.GetAddressBytes(), (a, m) => (byte)(a | ~m))]);
    }

    /// <summary>His home network: a real network card, with a way out and a private address. Not Docker's networks, a VPN's or Tailscale's.</summary>
    public static IReadOnlyList<Net> Networks() =>
    [
        .. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                && !global::System.Text.RegularExpressions.Regex.IsMatch(n.Name, "^(?:docker|br-|veth|virbr|lxc|tailscale|tun|tap|wg|zt)") && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && Server.HomeNetwork.IsHome(a.Address, false) && a.Address.GetAddressBytes()[0] != 169)
            .Select(a => new Net(a.Address, a.IPv4Mask)),
    ];

    public static async Task<IReadOnlyList<Sighting>> RunAsync(IReadOnlyList<Brand> brands, TimeSpan patience, CancellationToken ct)
    {
        var all = await Task.WhenAll(Networks().SelectMany(net => new[]
        {
            MulticastDnsAsync(net, [.. brands.SelectMany(b => b.Services).Distinct()], patience, ct), SearchAsync(net, [.. brands.SelectMany(b => b.Searches).Distinct()], patience, ct),
            AskAsync(net, [.. brands.SelectMany(b => b.Probes)], patience, ct),
        })).ConfigureAwait(false);
        return [.. all.SelectMany(s => s)];
    }

    private static async Task ListenAsync(Socket socket, Net net, TimeSpan patience, Action<IPEndPoint, byte[]> take, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(patience);
        var buffer = new byte[9000];
        for (var many = 0; many < 4000; many++)
            try
            {
                var got = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), within.Token).ConfigureAwait(false);
                // Only from his own network, and never this machine's own voice.
                if (got.RemoteEndPoint is IPEndPoint from && net.Has(from.Address) && !from.Address.Equals(net.Address)) take(from, buffer[..got.ReceivedBytes]);
            }
            catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); return; }
            catch (SocketException) { }
    }

    private static Socket Open(IPAddress at, int port = 0)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (port > 0) s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        s.Bind(new IPEndPoint(at, port));
        return s;
    }

    /// <summary>
    /// Devices answer a search to the port it was asked from, which a firewall can't know beforehand. So it's always asked from one of these: only they are
    /// open to the home network (scripts/linux/harden), and nothing listens there except during a search.
    /// </summary>
    public const int FirstPort = 47840, LastPort = 47847;

    private static Socket OpenForAnswers(IPAddress at)
    {
        for (var port = FirstPort; port <= LastPort; port++)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try { s.Bind(new IPEndPoint(at, port)); return s; } catch (SocketException) { s.Dispose(); }
        }
        return Open(at);
    }

    private static async Task SendAsync(Socket socket, IEnumerable<(EndPoint To, byte[] Packet)> what, CancellationToken ct)
    {
        for (var again = 0; again < 2; again++)
        {
            foreach (var (to, packet) in what)
            {
                try { await socket.SendToAsync(packet, SocketFlags.None, to, ct).ConfigureAwait(false); } catch (SocketException) { }
                await Task.Delay(15, ct).ConfigureAwait(false);
            }
            await Task.Delay(900, ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ mDNS

    private static async Task<List<Sighting>> MulticastDnsAsync(Net net, IReadOnlyList<string> services, TimeSpan patience, CancellationToken ct)
    {
        var records = new List<(IPAddress From, DnsRecord Record)>();
        var group = IPAddress.Parse("224.0.0.251");
        try
        {
            using var socket = Open(IPAddress.Any, 5353);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(group, net.Address));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, net.Address.GetAddressBytes());
            var listening = ListenAsync(socket, net, patience, (from, data) => { foreach (var r in DnsRecord.Read(data)) records.Add((from.Address, r)); }, ct);
            await SendAsync(socket, services.Chunk(8).Select(some => ((EndPoint)new IPEndPoint(group, 5353), DnsRecord.Question(some))), ct).ConfigureAwait(false);
            await listening.ConfigureAwait(false);
        }
        catch (SocketException) { }
        return Together(records, services, net);
    }

    /// <summary>The records of all answers put together: who offers which service, where, and what it says about itself.</summary>
    public static List<Sighting> Together(IReadOnlyList<(IPAddress From, DnsRecord Record)> records, IReadOnlyList<string> services, Net net)
    {
        var found = new List<Sighting>();
        foreach (var (from, p) in records.Where(r => r.Record.Type == 12))
        {
            if (services.FirstOrDefault(s => p.Name.Equals(s + ".local", StringComparison.OrdinalIgnoreCase)) is not { } service || p.Target.Length <= service.Length + 7) continue;
            DnsRecord? Of(int type, string name) => records.Select(r => r.Record).LastOrDefault(r => r.Type == type && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var at = Of(33, p.Target) is { } srv && Of(1, srv.Target)?.Address is { } a && net.Has(a) ? a : from;
            if (found.Exists(f => f.Service == service && f.Name == p.Target[..^(service.Length + 7)])) continue;
            found.Add(new("mdns", service, p.Target[..^(service.Length + 7)], at.ToString(), Of(16, p.Target)?.Text ?? new Dictionary<string, string>(), []));
        }
        return found;
    }

    // ------------------------------------------------------------ SSDP

    private static async Task<List<Sighting>> SearchAsync(Net net, IReadOnlyList<string> targets, TimeSpan patience, CancellationToken ct)
    {
        var found = new List<Sighting>();
        if (targets.Count == 0) return found;
        try
        {
            using var socket = OpenForAnswers(net.Address);
            var listening = ListenAsync(socket, net, patience, (from, data) =>
            {
                var head = Headers(Encoding.UTF8.GetString(data));
                if (!found.Exists(f => f.Address == from.Address.ToString() && f["st"] == head.GetValueOrDefault("st", ""))) found.Add(new("ssdp", head.GetValueOrDefault("st", ""), "", from.Address.ToString(), head, []));
            }, ct);
            await SendAsync(socket, targets.Select(t => ((EndPoint)new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {t}\r\n\r\n"))), ct).ConfigureAwait(false);
            await listening.ConfigureAwait(false);
        }
        catch (SocketException) { }
        return found;
    }

    public static Dictionary<string, string> Headers(string text)
    {
        var o = new Dictionary<string, string>();
        foreach (var line in text.Split('\n').Skip(1)) if (line.IndexOf(':') is > 0 and var i) o[line[..i].Trim().ToLowerInvariant()] = line[(i + 1)..].Trim();
        return o;
    }

    // ------------------------------------------------------------ what a brand asks by UDP

    private static async Task<List<Sighting>> AskAsync(Net net, IReadOnlyList<(int Port, byte[] Packet)> probes, TimeSpan patience, CancellationToken ct)
    {
        var found = new List<Sighting>();
        if (probes.Count == 0) return found;
        try
        {
            using var socket = OpenForAnswers(net.Address);
            socket.EnableBroadcast = true;
            var listening = ListenAsync(socket, net, patience, (from, data) =>
            {
                if (!found.Exists(f => f.Address == from.Address.ToString() && f.Service == $"{from.Port}")) found.Add(new("udp", $"{from.Port}", "", from.Address.ToString(), new Dictionary<string, string>(), data));
            }, ct);
            await SendAsync(socket, probes.Select(p => ((EndPoint)new IPEndPoint(p.Port == 3702 ? IPAddress.Parse("239.255.255.250") : net.Everyone, p.Port), p.Packet)), ct).ConfigureAwait(false);
            await listening.ConfigureAwait(false);
        }
        catch (SocketException) { }
        return found;
    }
}

/// <summary>As much of DNS as mDNS needs: PTR (12), SRV (33), TXT (16) and A (1). Anything odd in a packet ends its reading.</summary>
public sealed record DnsRecord(string Name, int Type)
{
    public string Target { get; init; } = "";
    public IPAddress? Address { get; init; }
    public IReadOnlyDictionary<string, string> Text { get; init; } = new Dictionary<string, string>();

    public static byte[] Question(IReadOnlyList<string> services)
    {
        var o = new List<byte> { 0, 0, 0, 0, 0, (byte)services.Count, 0, 0, 0, 0, 0, 0 };
        foreach (var s in services)
        {
            foreach (var label in $"{s}.local".Split('.')) { o.Add((byte)label.Length); o.AddRange(Encoding.ASCII.GetBytes(label)); }
            o.AddRange([0, 0, 12, 0, 1]);
        }
        return [.. o];
    }

    public static IReadOnlyList<DnsRecord> Read(byte[] d)
    {
        var all = new List<DnsRecord>();
        try
        {
            int U16(int i) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(i));
            if ((d[2] & 0x80) == 0) return all; // a question, not an answer
            var at = 12;
            for (var q = U16(4); q > 0; q--) { NameAt(d, ref at); at += 4; }
            for (var n = Math.Min(300, U16(6) + U16(8) + U16(10)); n > 0; n--)
            {
                var name = NameAt(d, ref at);
                var (type, length, start) = (U16(at), U16(at + 8), at + 10);
                if (start + length > d.Length) return all;
                var inside = type == 33 ? start + 6 : start;
                if (type is 12 or 33) all.Add(new(name, type) { Target = NameAt(d, ref inside) });
                else if (type == 1 && length == 4) all.Add(new(name, type) { Address = new(d.AsSpan(start, 4)) });
                else if (type == 16)
                {
                    var text = new Dictionary<string, string>();
                    for (var i = start; i < start + length && i + 1 + d[i] <= start + length; i += 1 + d[i])
                        if (Encoding.UTF8.GetString(d, i + 1, d[i]) is var pair && pair.IndexOf('=') is > 0 and var eq) text.TryAdd(pair[..eq].ToLowerInvariant(), pair[(eq + 1)..]);
                    all.Add(new(name, type) { Text = text });
                }
                at = start + length;
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException) { }
        return all;
    }

    private static string NameAt(byte[] d, ref int at)
    {
        var (parts, i, jumped) = (new List<string>(), at, false);
        for (var hops = 0; hops < 60; hops++)
        {
            var n = d[i];
            if (n == 0) { if (!jumped) at = i + 1; break; }
            if (n >= 0xC0) { if (!jumped) at = i + 2; jumped = true; i = (n & 0x3F) << 8 | d[i + 1]; continue; }
            parts.Add(Encoding.UTF8.GetString(d, i + 1, n));
            i += 1 + n;
        }
        return string.Join('.', parts);
    }
}
