using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Home;

/// <summary>
/// Home Assistant, if he runs one: whatever it has (Matter, Zigbee, Z-Wave, Thread and hundreds of brands) becomes his by its names. Locks, doors and alarms are left out.
/// </summary>
public sealed class HomeAssistantBrand(HomeKeys keys) : Brand
{
    public override string Name => "homeassistant";
    public override string Title => "Home Assistant";
    public override string Category => "hub";
    public override string Detail => "And through it Matter, Zigbee, Z-Wave and other brands";
    public override IReadOnlyList<string> Steps => ["In Home Assistant open your profile, Security, Long-lived access tokens, and create one for Jarvis."];
    public override IReadOnlyList<HomeField> Fields => [Where with { Hint = "With http:// or https:// and the port if they aren't the usual ones, for example http://192.168.1.30:8123." }, new("token", "Access token", "secret", true, "Kept on Server 2 only.")];
    public override IReadOnlyList<string> Services => ["_home-assistant._tcp"];
    public override Found? Recognize(Sighting s) => s.Service == "_home-assistant._tcp" ? new(Name, HomeTalk.Clean(s["location_name"] is { Length: > 0 } n ? n : "Home Assistant"), Category, s["version"], s.Address, Mac(s["uuid"])) : null;

    /// <summary>What he typed as a base address: http and 8123 unless he says otherwise.</summary>
    public static string Base(string typed)
    {
        var m = Regex.Match(typed.Trim(), @"^(?:(?<s>https?)://)?(?<h>[0-9.]+)(?::(?<p>\d{1,5}))?", RegexOptions.IgnoreCase);
        return $"{(m.Groups["s"].Success ? m.Groups["s"].Value.ToLowerInvariant() : "http")}://{m.Groups["h"].Value}:{(m.Groups["p"].Success ? m.Groups["p"].Value : "8123")}";
    }

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var (at, token, print) = (Base(fields.GetValueOrDefault("typed", fields["address"])), fields["token"], "");
        JsonNode? about, all;
        try
        {
            about = await HomeHttp.JsonAsync(HttpMethod.Get, at + "/api/config", null, ct, shown: p => print = p, bearer: token).ConfigureAwait(false);
            all = await HomeHttp.JsonAsync(HttpMethod.Get, at + "/api/states", null, ct, print, bearer: token).ConfigureAwait(false);
        }
        catch (NotAllowedException) { return PairStep.No("Home Assistant refuses that token"); }
        if (about?["version"] is null || all is not JsonArray states) return PairStep.No("that isn't Home Assistant");
        // Its own number, if it was found; else where it is.
        var hub = New(about["location_name"].Str() is { Length: > 0 } n ? $"{n} hub" : "Home Assistant", "hub", Name, at, found?.Serial ?? "") with { Print = print };
        if (hub.Serial.Length == 0) hub = hub with { Serial = at };
        return PairStep.Done(token, [hub, .. Things(states, hub)]);
    }

    public static IEnumerable<HomeDevice> Things(JsonArray states, HomeDevice hub) => states.Select(e =>
    {
        var (id, about) = (e?["entity_id"].Str() ?? "", e?["attributes"]);
        var modes = (about?["supported_color_modes"] as JsonArray ?? []).Select(m => m.Str()).ToList();
        var features = (int)(about?["supported_features"].Num() ?? 0);
        (string Kind, List<string> Can)? what = id.Split('.')[0] switch
        {
            "light" => ("light", ["on"]), "switch" => ("plug", ["on"]), "camera" => ("camera", ["live"]), "media_player" when about?["device_class"].Str() is not "tv" => ("speaker", []), _ => null,
        };
        if (what is not var (kind, can) || about?["entity_category"] is not null || about?["hidden"].Bool() == true) return null;
        if (modes.Any(m => m is not ("onoff" or "unknown"))) can.Add("level");
        if (modes.Contains("color_temp")) can.Add("warmth");
        if (modes.Any(m => m is "hs" or "xy" or "rgb" or "rgbw" or "rgbww")) can.Add("color");
        if (kind == "speaker") { if ((features & 4) != 0) can.Add("volume"); if ((features & 16384 | features & 1) != 0) can.Add("media"); }
        return New(about?["friendly_name"].Str() is { Length: > 0 } n ? n : id.Split('.')[^1].Replace('_', ' '), kind, hub.Driver, hub.Address, hub.Serial, id, [.. can]) with { Print = hub.Print };
    }).OfType<HomeDevice>().Take(200);

    private Task<JsonNode?> AskAsync(HomeDevice d, HttpMethod method, string path, JsonObject? body, CancellationToken ct) => HomeHttp.JsonAsync(method, d.Address + path, body, ct, d.Print, bearer: keys.Of(d));

    public override async Task<IReadOnlyList<HomeDevice>?> PartsAsync(HomeDevice root, CancellationToken ct) => await AskAsync(root, HttpMethod.Get, "/api/states", null, ct).ConfigureAwait(false) is JsonArray all ? [root, .. Things(all, root)] : null;

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        try
        {
            if (d.Part.Length == 0) return await AskAsync(d, HttpMethod.Get, "/api/", null, ct).ConfigureAwait(false) is not null ? new(null) : new(null, Problem: "it doesn't answer");
            return Of(await AskAsync(d, HttpMethod.Get, "/api/states/" + d.Part, null, ct).ConfigureAwait(false), d);
        }
        catch (NotAllowedException) { return new(null, Problem: "Home Assistant doesn't accept my token any more; add it again"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return new(null, Problem: "Home Assistant doesn't have it any more"); }
    }

    public static HomeState Of(JsonNode? e, HomeDevice d)
    {
        var (s, a) = (e?["state"].Str() ?? "", e?["attributes"]);
        if (s is "" or "unavailable") return new(null, Problem: "Home Assistant can't reach it");
        if (d.Kind == "speaker") return new(s == "playing") { Volume = a?["volume_level"].Num() is { } v ? Percent(v, 1) : null, Muted = a?["is_volume_muted"].Bool() };
        if (d.Kind == "camera") return new(null);
        var rgb = a?["rgb_color"] as JsonArray;
        return new(s == "on" ? true : s == "off" ? false : null, d.Can.Contains("level") ? a?["brightness"].Num() is { } b ? Percent(b, 255) : 0 : null, !d.Can.Contains("color") ? null : rgb is { Count: 3 } ? string.Concat(rgb.Select(c => ((int)(c.Num() ?? 0)).ToString("x2", System.Globalization.CultureInfo.InvariantCulture))) : "ffffff", d.Can.Contains("warmth") ? (int?)a?["color_temp_kelvin"].Num() ?? 4000 : null);
    }

    protected override int Settle => 500;

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        var body = new JsonObject { ["entity_id"] = d.Part };
        var domain = d.Part.Split('.')[0];
        string? service = o.Verb switch { "on" => "turn_on", "off" => "turn_off", "level" or "color" or "warmth" => "turn_on", "volume" => "volume_set", "mute" or "unmute" => "volume_mute", "play" => "media_play", "pause" => "media_pause", "next" => "media_next_track", _ => null };
        if (service is null || domain is not ("light" or "switch" or "media_player")) return "it can't do that";
        switch (o.Verb)
        {
            case "level": body["brightness_pct"] = o.Level; break;
            case "warmth": body["color_temp_kelvin"] = o.Level; break;
            case "color" when Loose.Rgb(o.Value) is var (r, g, b): body["rgb_color"] = new JsonArray(r, g, b); break;
            case "volume": body["volume_level"] = o.Level / 100.0; break;
            case "mute" or "unmute": body["is_volume_muted"] = o.Verb == "mute"; break;
        }
        await AskAsync(d, HttpMethod.Post, $"/api/services/{domain}/{service}", body, ct).ConfigureAwait(false);
        return null;
    }

    public async Task<(byte[]? Jpeg, string? Problem)> PictureAsync(HomeDevice d, CancellationToken ct)
    {
        var (status, data, _) = await HomeHttp.SendAsync(HttpMethod.Get, $"{d.Address}/api/camera_proxy/{d.Part}", null, ct, d.Print, bearer: keys.Of(d)).ConfigureAwait(false);
        return status == 200 ? (data, null) : (null, "Home Assistant has no picture of it");
    }
}

/// <summary>
/// An MQTT broker with Zigbee2MQTT on it: lamps and plugs of any Zigbee brand on one USB stick. A small client of our own, as much of MQTT 3.1.1 as this needs.
/// </summary>
public sealed class MqttBrand(HomeKeys keys) : Brand
{
    public override string Name => "mqtt";
    public override string Title => "MQTT with Zigbee2MQTT";
    public override string Category => "hub";
    public override string Detail => "Zigbee lights and plugs through your own broker";
    public override IReadOnlyList<string> Steps => ["Zigbee2MQTT has to be running and connected to the broker."];
    public override IReadOnlyList<HomeField> Fields => [Where with { Label = "Broker's address" }, new("port", "Port", "number", Hint: "Empty: 1883"), new("user", "User name"), new("password", "Password", "secret"), new("topic", "Base topic", Hint: "Empty: zigbee2mqtt")];
    public override IReadOnlyList<string> Services => ["_mqtt._tcp"];
    public override Found? Recognize(Sighting s) => s.Service == "_mqtt._tcp" ? new(Name, "MQTT broker", Category, "", s.Address, "") : null;

    // Address: 192.168.1.5:1883/zigbee2mqtt; the key: user, a line's end, the password.
    private async Task<Mqtt> OpenAsync(string address, string key, CancellationToken ct)
    {
        var at = IPEndPoint.Parse(address.Split('/')[0]);
        var who = key.Split('\n') is [var u, var p] ? (u, p) : ("", "");
        return await Mqtt.ConnectAsync(at, who.Item1, who.Item2, ct).ConfigureAwait(false);
    }
    private static string Topic(HomeDevice d) => d.Address[(d.Address.IndexOf('/') + 1)..];

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var port = int.TryParse(fields.GetValueOrDefault("port", ""), out var n) && n is > 0 and < 65536 ? n : 1883;
        var topic = fields.GetValueOrDefault("topic", "") is { Length: > 0 } t ? t.Trim('/') : "zigbee2mqtt";
        if (topic.IndexOfAny(['#', '+']) >= 0) return PairStep.No("That isn't a topic");
        var key = fields.GetValueOrDefault("user", "") + "\n" + fields.GetValueOrDefault("password", "");
        var hub = New("Zigbee hub", "hub", Name, $"{fields["address"]}:{port}/{topic}", $"{fields["address"]}/{topic}");
        try { return await ThingsAsync(hub, key, ct).ConfigureAwait(false) is not { } all ? PairStep.No("The broker is there, but Zigbee2MQTT says nothing under that topic") : PairStep.Done(key == "\n" ? "" : key, [hub, .. all]); }
        catch (NotAllowedException) { return PairStep.No("The broker refuses that name and password"); }
    }

    private async Task<List<HomeDevice>?> ThingsAsync(HomeDevice hub, string key, CancellationToken ct)
    {
        using var m = await OpenAsync(hub.Address, key, ct).ConfigureAwait(false);
        await m.SubscribeAsync(Topic(hub) + "/bridge/devices", ct).ConfigureAwait(false);
        return await m.NextAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false) is { } said && JsonNode.Parse(said) is JsonArray all ? [.. Things(all, hub)] : null;
    }

    public static IEnumerable<HomeDevice> Things(JsonArray all, HomeDevice hub)
    {
        foreach (var d in all)
        {
            var exposes = d?["definition"]?["exposes"] as JsonArray ?? [];
            var name = d?["friendly_name"].Str() ?? "";
            if (name.Length == 0 || name.IndexOfAny(['#', '+']) >= 0 || exposes.FirstOrDefault(e => e?["type"].Str() is "light" or "switch") is not { } it) continue;
            var has = (it["features"] as JsonArray ?? []).Select(f => f?["name"].Str() ?? "").ToList();
            var can = new List<string> { "on" };
            if (has.Contains("brightness")) can.Add("level");
            if (has.Contains("color_temp")) can.Add("warmth");
            if (has.Exists(h => h.StartsWith("color_", StringComparison.Ordinal) && h != "color_temp")) can.Add("color");
            if (exposes.Any(e => e?["name"].Str() == "power")) can.Add("watts");
            yield return New(name, it["type"].Str() == "light" ? "light" : "plug", hub.Driver, hub.Address, hub.Serial, name, [.. can]);
        }
    }

    public override async Task<IReadOnlyList<HomeDevice>?> PartsAsync(HomeDevice root, CancellationToken ct) => await ThingsAsync(root, keys.Of(root), ct).ConfigureAwait(false) is { } all ? [root, .. all] : null;

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        using var m = await OpenAsync(d.Address, keys.Of(d), ct).ConfigureAwait(false);
        await m.SubscribeAsync(d.Part.Length == 0 ? Topic(d) + "/bridge/state" : $"{Topic(d)}/{d.Part}", ct).ConfigureAwait(false);
        if (d.Part.Length > 0) await m.PublishAsync($"{Topic(d)}/{d.Part}/get", "{\"state\":\"\"}", ct).ConfigureAwait(false);
        if (await m.NextAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false) is not { } said) return new(null, Problem: d.Part.Length == 0 ? "Zigbee2MQTT says nothing" : "it doesn't answer");
        if (d.Part.Length == 0) return said.Contains("online", StringComparison.Ordinal) ? new(null) : new(null, Problem: "Zigbee2MQTT is offline");
        return Of(JsonNode.Parse(said), d);
    }

    public static HomeState Of(JsonNode? s, HomeDevice d)
    {
        var c = s?["color"];
        return new(s?["state"].Str() switch { "ON" => true, "OFF" => false, _ => null }, d.Can.Contains("level") ? s?["brightness"].Num() is { } b ? Percent(b, 254) : null : null,
            !d.Can.Contains("color") ? null : c?["x"].Num() is { } x && c["y"].Num() is { } y ? HueBrand.HexOf(x, y) : c?["hue"].Num() is { } h ? Loose.Hex(h, (c["saturation"].Num() ?? 0) / 100) : "ffffff", d.Can.Contains("warmth") ? s?["color_temp"].Num() is > 0 and var m ? (int)(1_000_000 / m) : 4000 : null) { Watts = s?["power"].Num() };
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        var body = o.Verb switch
        {
            "on" or "off" => new JsonObject { ["state"] = o.Verb == "on" ? "ON" : "OFF" }, "level" => new() { ["state"] = "ON", ["brightness"] = Math.Max(1, o.Level * 254 / 100) }, "warmth" => new() { ["color_temp"] = 1_000_000 / o.Level },
            "color" => new() { ["color"] = new JsonObject { ["hex"] = "#" + o.Value } }, _ => null,
        };
        if (body is null || d.Part.Length == 0) return "it can't do that";
        using var m = await OpenAsync(d.Address, keys.Of(d), ct).ConfigureAwait(false);
        await m.PublishAsync($"{Topic(d)}/{d.Part}/set", body.ToJsonString(), ct).ConfigureAwait(false);
        await m.EndAsync(ct).ConfigureAwait(false);
        return null;
    }
}

/// <summary>One short visit to an MQTT broker.</summary>
public sealed class Mqtt : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly Stream _stream;
    private Mqtt(TcpClient tcp, Stream stream) => (_tcp, _stream) = (tcp, stream);

    private static byte[] Text(string s) { var b = Encoding.UTF8.GetBytes(s); return [(byte)(b.Length >> 8), (byte)b.Length, .. b]; }

    public static byte[] Packet(byte head, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        var o = new List<byte> { head };
        var n = body.Length;
        do { var b = (byte)(n % 128); n /= 128; o.Add((byte)(n > 0 ? b | 128 : b)); } while (n > 0);
        return [.. o, .. body];
    }

    public static async Task<Mqtt> ConnectAsync(IPEndPoint at, string user, string password, CancellationToken ct)
    {
        if (!HomeAddress.Allowed(at.Address)) throw new IOException("not on the home network");
        var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
            within.CancelAfter(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(at, within.Token).ConfigureAwait(false);
            return await OverAsync(tcp, tcp.GetStream(), user, password, within.Token).ConfigureAwait(false);
        }
        catch { tcp.Dispose(); throw; }
    }

    /// <summary>The greeting, over a line that's there already.</summary>
    public static async Task<Mqtt> OverAsync(TcpClient tcp, Stream stream, string user, string password, CancellationToken ct)
    {
        var m = new Mqtt(tcp, stream);
        var flags = (byte)(2 | (user.Length > 0 ? 0x80 : 0) | (user.Length > 0 && password.Length > 0 ? 0x40 : 0));
        await stream.WriteAsync(Packet(0x10, Text("MQTT"), [4, flags, 0, 30], Text("jarvis-" + Guid.NewGuid().ToString("N")[..12]), user.Length > 0 ? Text(user) : [], (flags & 0x40) != 0 ? Text(password) : []), ct).ConfigureAwait(false);
        var (head, body) = await m.ReadAsync(ct).ConfigureAwait(false);
        if (head >> 4 != 2 || body.Length < 2) throw new IOException("not an MQTT broker");
        if (body[1] is 4 or 5) throw new NotAllowedException();
        return body[1] == 0 ? m : throw new IOException("the broker refused");
    }

    private async Task<(byte Head, byte[] Body)> ReadAsync(CancellationToken ct)
    {
        var one = new byte[1];
        await _stream.ReadExactlyAsync(one, ct).ConfigureAwait(false);
        var (head, length, shift) = (one[0], 0, 0);
        do { await _stream.ReadExactlyAsync(one, ct).ConfigureAwait(false); length |= (one[0] & 127) << shift; shift += 7; } while ((one[0] & 128) != 0 && shift < 28);
        if (length > 8 * 1024 * 1024) throw new IOException("too long");
        var body = new byte[length];
        await _stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return (head, body);
    }

    public Task SubscribeAsync(string topic, CancellationToken ct) => _stream.WriteAsync(Packet(0x82, [0, 1], Text(topic), [0]), ct).AsTask();
    public Task PublishAsync(string topic, string text, CancellationToken ct) => _stream.WriteAsync(Packet(0x30, Text(topic), Encoding.UTF8.GetBytes(text)), ct).AsTask();

    /// <summary>The next message on what was subscribed to; null when none comes.</summary>
    public async Task<string?> NextAsync(TimeSpan patience, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(patience);
        try
        {
            while (true)
            {
                var (head, body) = await ReadAsync(within.Token).ConfigureAwait(false);
                if (head >> 4 != 3 || body.Length < 2) continue;
                var start = 2 + BinaryPrimitives.ReadUInt16BigEndian(body) + ((head & 6) != 0 ? 2 : 0);
                if (start <= body.Length) return Encoding.UTF8.GetString(body, start, body.Length - start);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Said goodbye after a ping came back: what was sent before has arrived.</summary>
    public async Task EndAsync(CancellationToken ct)
    {
        await _stream.WriteAsync(Packet(0xC0), ct).ConfigureAwait(false);
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(TimeSpan.FromSeconds(3));
        while ((await ReadAsync(within.Token).ConfigureAwait(false)).Head >> 4 != 13) { }
        await _stream.WriteAsync(Packet(0xE0), ct).ConfigureAwait(false);
    }

    public void Dispose() { _stream.Dispose(); _tcp.Dispose(); }
}
