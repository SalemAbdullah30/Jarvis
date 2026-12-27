using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Jarvis.Core.Server;

namespace Jarvis.Core.Home;

/// <summary>Google Cast: Nest and Chromecast speakers and screens. Volume, and pause, play and next for what's playing on it.</summary>
public sealed class CastBrand : Brand
{
    private const int Port = 8009;
    private const string Receiver = "urn:x-cast:com.google.cast.receiver", Media = "urn:x-cast:com.google.cast.media", Connection = "urn:x-cast:com.google.cast.tp.connection", Beat = "urn:x-cast:com.google.cast.tp.heartbeat";
    public override string Name => "cast";
    public override string Title => "Google Cast";
    public override string Category => "speaker";
    public override string Detail => "Nest, Google Home and Chromecast speakers";
    public override IReadOnlyList<string> Services => ["_googlecast._tcp"];
    /// <summary>One that only plays sound; a TV that casts is found as a TV. "ca" is what it can do, its first bit is a picture.</summary>
    public override Found? Recognize(Sighting s) => s.Service == "_googlecast._tcp" ? new(Name, HomeTalk.Clean(s["fn"] is { Length: > 0 } n ? n : "Cast speaker"), Category, HomeTalk.Clean(s["md"]) + (Loose.Num(JsonValue.Create(s["ca"])) is { } ca && ((int)ca & 1) != 0 ? ", with a screen" : ""), s.Address, s["id"].ToLowerInvariant()) : null;

    /// <summary>One message as Google's cast_channel.proto has it: version, from, to, about, "text", the text.</summary>
    public static byte[] Pack(string from, string to, string about, string text)
    {
        var o = new List<byte> { 0x08, 0 };
        void Put(byte tag, string s) { var b = Encoding.UTF8.GetBytes(s); o.Add(tag); for (var n = b.Length; ; n >>= 7) { if (n < 128) { o.Add((byte)n); break; } o.Add((byte)(n & 127 | 128)); } o.AddRange(b); }
        Put(0x12, from); Put(0x1A, to); Put(0x22, about); o.AddRange([0x28, 0]); Put(0x32, text);
        var packet = new byte[4 + o.Count];
        BinaryPrimitives.WriteInt32BigEndian(packet, o.Count);
        o.CopyTo(packet, 4);
        return packet;
    }

    public static (string From, string About, string Text) Unpack(ReadOnlySpan<byte> d)
    {
        var (from, about, text, i) = ("", "", "", 0);
        int Var(ReadOnlySpan<byte> s) { var (v, shift) = (0, 0); byte b; do { b = s[i++]; v |= (b & 127) << shift; shift += 7; } while (b >= 128 && shift < 35); return v; }
        while (i < d.Length)
        {
            var tag = Var(d);
            if ((tag & 7) == 0) { Var(d); continue; }
            if ((tag & 7) != 2) break;
            var n = Var(d);
            if (n < 0 || i + n > d.Length) break;
            var s = Encoding.UTF8.GetString(d.Slice(i, n));
            i += n;
            switch (tag >> 3) { case 2: from = s; break; case 4: about = s; break; case 6: text = s; break; }
        }
        return (from, about, text);
    }

    private sealed class Line(TcpClient tcp, SslStream ssl, string print) : IDisposable
    {
        private int _n;
        public string Print => print;
        public Task SendAsync(string to, string about, JsonObject what, CancellationToken ct) => ssl.WriteAsync(Pack("sender-0", to, about, what.ToJsonString()), ct).AsTask();
        public async Task<JsonNode?> AskAsync(string to, string about, JsonObject what, CancellationToken ct)
        {
            var n = ++_n;
            what["requestId"] = n;
            await SendAsync(to, about, what, ct).ConfigureAwait(false);
            while (true)
            {
                var head = new byte[4];
                await ssl.ReadExactlyAsync(head, ct).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadInt32BigEndian(head);
                if (length is < 1 or > 1_000_000) throw new IOException("not a Cast answer");
                var body = new byte[length];
                await ssl.ReadExactlyAsync(body, ct).ConfigureAwait(false);
                var (from, over, text) = Unpack(body);
                if (over == Beat && text.Contains("PING", StringComparison.Ordinal)) { await SendAsync(from, Beat, new() { ["type"] = "PONG" }, ct).ConfigureAwait(false); continue; }
                if (over == about && JsonNode.Parse(text) is { } said && said["requestId"].Num() == n) return said;
            }
        }
        public void Dispose() { ssl.Dispose(); tcp.Dispose(); }
    }

    private static async Task<Line> OpenAsync(string at, string print, CancellationToken ct)
    {
        if (!IPAddress.TryParse(at, out var ip) || !HomeAddress.Allowed(ip)) throw new IOException("not on the home network");
        var (tcp, shown) = (new TcpClient(AddressFamily.InterNetwork) { NoDelay = true }, "");
        SslStream? ssl = null;
        try
        {
            await tcp.ConnectAsync(ip, Port, ct).ConfigureAwait(false);
            // Its certificate is new every few days, so there's nothing to remember; no key of his goes over this either.
            ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) => { shown = cert is null ? "" : Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())); return cert is not null; });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = at }, ct).ConfigureAwait(false);
            var line = new Line(tcp, ssl, shown);
            await line.SendAsync("receiver-0", Connection, new() { ["type"] = "CONNECT" }, ct).ConfigureAwait(false);
            return line;
        }
        catch (Exception ex) { ssl?.Dispose(); tcp.Dispose(); if (ex is System.Security.Authentication.AuthenticationException) throw new IOException("not a Cast device"); throw; }
    }

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        using var line = await OpenAsync(fields["address"], "", ct).ConfigureAwait(false);
        var s = await line.AskAsync("receiver-0", Receiver, new() { ["type"] = "GET_STATUS" }, ct).ConfigureAwait(false);
        return s?["status"]?["volume"] is null ? PairStep.No("that isn't a Cast device") : PairStep.Done("", New(found?.Name ?? "Cast speaker", "speaker", Name, fields["address"], found?.Serial ?? "", "", "volume", "media"));
    }

    private static async Task<(JsonNode? Status, string App, JsonNode? Playing)> LookAsync(Line line, CancellationToken ct)
    {
        var s = (await line.AskAsync("receiver-0", Receiver, new() { ["type"] = "GET_STATUS" }, ct).ConfigureAwait(false))?["status"];
        var app = (s?["applications"] as JsonArray)?.FirstOrDefault(a => a?["isIdleScreen"].Bool() != true && (a?["namespaces"] as JsonArray)?.Any(n => n?["name"].Str() == Media) == true)?["transportId"].Str() ?? "";
        if (app.Length == 0) return (s, "", null);
        await line.SendAsync(app, Connection, new() { ["type"] = "CONNECT" }, ct).ConfigureAwait(false);
        return (s, app, (await line.AskAsync(app, Media, new() { ["type"] = "GET_STATUS" }, ct).ConfigureAwait(false))?["status"]?[0]);
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        using var line = await OpenAsync(d.Address, d.Print, ct).ConfigureAwait(false);
        var (s, _, playing) = await LookAsync(line, ct).ConfigureAwait(false);
        return new(playing?["playerState"].Str() is "PLAYING" or "BUFFERING") { Volume = s?["volume"]?["level"].Num() is { } v ? Percent(v, 1) : null, Muted = s?["volume"]?["muted"].Bool() };
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        using var line = await OpenAsync(d.Address, d.Print, ct).ConfigureAwait(false);
        if (o.Verb is "volume" or "mute" or "unmute")
        {
            await line.AskAsync("receiver-0", Receiver, new() { ["type"] = "SET_VOLUME", ["volume"] = o.Verb == "volume" ? new JsonObject { ["level"] = o.Level / 100.0 } : new() { ["muted"] = o.Verb == "mute" } }, ct).ConfigureAwait(false);
            return null;
        }
        if (o.Verb is not ("play" or "pause" or "next")) return "it can't do that";
        var (_, app, playing) = await LookAsync(line, ct).ConfigureAwait(false);
        if (playing?["mediaSessionId"].Num() is not { } session) return "nothing is playing on it";
        var order = new JsonObject { ["type"] = o.Verb switch { "play" => "PLAY", "pause" => "PAUSE", _ => "QUEUE_UPDATE" }, ["mediaSessionId"] = (int)session };
        if (o.Verb == "next") order["jump"] = 1;
        var said = (await line.AskAsync(app, Media, order, ct).ConfigureAwait(false))?["type"].Str() ?? "";
        return said is "INVALID_REQUEST" or "INVALID_PLAYER_STATE" ? "what's playing there can't do that" : null;
    }
}

/// <summary>Sonos speakers, on the home network. A grouped one is paused through the one that leads its group.</summary>
public sealed class SonosBrand : Brand
{
    private const string Player = "urn:schemas-upnp-org:device:ZonePlayer:1";
    public override string Name => "sonos";
    public override string Title => "Sonos";
    public override string Category => "speaker";
    public override string Detail => "Volume, pause, play and next";
    public override IReadOnlyList<string> Services => ["_sonos._tcp"];
    public override IReadOnlyList<string> Searches => [Player];
    public override Found? Recognize(Sighting s) => s.Service == Player ? new(Name, "Sonos speaker", Category, "", s.Address, Rincon(s["usn"])) : s.Service == "_sonos._tcp" ? new(Name, HomeTalk.Clean(s.Name.Split('@')[^1]), Category, "", s.Address, Rincon(s.Name)) : null;
    /// <summary>"RINCON_7828CA0A1B2C01400": the same in both ways it's found.</summary>
    private static string Rincon(string s) => System.Text.RegularExpressions.Regex.Match(s.Replace("Sonos-", "RINCON_", StringComparison.Ordinal), "RINCON_([0-9A-F]{12})").Groups[1].Value.ToLowerInvariant();

    public static XDocument Xml(byte[] data)
    {
        using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 });
        try { return XDocument.Load(reader); } catch (XmlException) { throw new IOException("not an answer that can be read"); }
    }
    public static string Value(XContainer x, string name) => x.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var (status, data, _) = await HomeHttp.SendAsync(HttpMethod.Get, $"http://{fields["address"]}:1400/xml/device_description.xml", null, ct).ConfigureAwait(false);
        if (status != 200 || Xml(data) is not { } x || Rincon(Value(x, "UDN")) is not { Length: > 0 } serial) return PairStep.No("that isn't a Sonos speaker");
        var name = Value(x, "roomName");
        return PairStep.Done("", New(name.Length > 0 ? $"{name} speaker" : "Sonos speaker", "speaker", Name, fields["address"], serial, "", "volume", "media") with { Room = HomeTalk.Clean(name, " ").Trim() });
    }

    private static async Task<XDocument> TellAsync(string at, string service, string action, string args, CancellationToken ct)
    {
        var envelope = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"urn:schemas-upnp-org:service:{service}:1\"><InstanceID>0</InstanceID>{args}</u:{action}></s:Body></s:Envelope>";
        var body = new StringContent(envelope, Encoding.UTF8, "text/xml");
        body.Headers.TryAddWithoutValidation("SOAPACTION", $"\"urn:schemas-upnp-org:service:{service}:1#{action}\"");
        var (status, data, _) = await HomeHttp.SendAsync(HttpMethod.Post, $"http://{at}:1400/MediaRenderer/{service}/Control", body, ct).ConfigureAwait(false);
        return status == 200 ? Xml(data) : throw new InvalidOperationException(Value(Xml(data), "errorCode"));
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        const string master = "<Channel>Master</Channel>";
        var (volume, mute, play) = (TellAsync(d.Address, "RenderingControl", "GetVolume", master, ct), TellAsync(d.Address, "RenderingControl", "GetMute", master, ct), TellAsync(d.Address, "AVTransport", "GetTransportInfo", "", ct));
        await Task.WhenAll(volume, mute, play).ConfigureAwait(false);
        return new(Value(await play, "CurrentTransportState") is "PLAYING" or "TRANSITIONING") { Volume = int.TryParse(Value(await volume, "CurrentVolume"), out var v) ? v : null, Muted = Value(await mute, "CurrentMute") == "1" };
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        if (o.Verb is "volume" or "mute" or "unmute")
        {
            await TellAsync(d.Address, "RenderingControl", o.Verb == "volume" ? "SetVolume" : "SetMute", "<Channel>Master</Channel>" + (o.Verb == "volume" ? $"<DesiredVolume>{o.Level}</DesiredVolume>" : $"<DesiredMute>{(o.Verb == "mute" ? 1 : 0)}</DesiredMute>"), ct).ConfigureAwait(false);
            return null;
        }
        if (o.Verb is not ("play" or "pause" or "next")) return "it can't do that";
        try { await TellAsync(d.Address, "AVTransport", o.Verb switch { "play" => "Play", "pause" => "Pause", _ => "Next" }, o.Verb == "play" ? "<Speed>1</Speed>" : "", ct).ConfigureAwait(false); return null; }
        catch (InvalidOperationException ex) { return ex.Message is "701" or "711" ? "nothing is playing on it that can do that" : ex.Message == "800" ? "it's in a group; tell the speaker that leads the group" : "it refused"; }
    }
}
