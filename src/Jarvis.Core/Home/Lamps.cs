using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;

namespace Jarvis.Core.Home;

/// <summary>Philips Hue, through its bridge: he presses the button on it once, and the lamps, plugs and rooms' names come from the bridge.</summary>
public sealed class HueBrand(HomeKeys keys) : Brand
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, Task<JsonNode?> Lights)> _once = new();
    public override string Name => "hue";
    public override string Title => "Philips Hue";
    public override string Category => "hub";
    public override string Detail => "Lights and plugs on a Hue Bridge";
    public override IReadOnlyList<string> Steps => ["Plug the bridge into the router and switch the lamps on.", "Have the round button on the bridge within reach."];
    public override IReadOnlyList<HomeField> Fields => [Where with { Required = false, Hint = "Empty: the bridge is looked for." }];
    public override IReadOnlyList<string> Services => ["_hue._tcp"];
    public override Found? Recognize(Sighting s) => s.Service == "_hue._tcp" ? new(Name, "Hue Bridge", Category, s["modelid"], s.Address, s["bridgeid"].ToLowerInvariant()) : null;

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var print = "";
        var at = fields["address"];
        var about = await HomeHttp.JsonAsync(HttpMethod.Get, $"https://{at}/api/config", null, ct, shown: p => print = p).ConfigureAwait(false);
        if (about?["bridgeid"].Str() is not { Length: > 0 } serial) return PairStep.No("that isn't a Hue Bridge");
        return PairStep.Button("Press the round button on the Hue Bridge, then come back here within half a minute.", async (_, stop) =>
        {
            var said = await HomeHttp.JsonAsync(HttpMethod.Post, $"https://{at}/api", new JsonObject { ["devicetype"] = "jarvis#server" }, stop, print).ConfigureAwait(false);
            if (said?[0]?["success"]?["username"].Str() is not { Length: > 0 } key) return PairStep.No(said?[0]?["error"]?["type"].Num() == 101 ? "The button hasn't been pressed yet. Press it, then try again within half a minute." : "The bridge refused");
            var bridge = New(about["name"].Str() is { Length: > 0 } n ? n : "Hue Bridge", "hub", Name, at, serial) with { Print = print };
            return PairStep.Done(key, [bridge, .. Lamps(await HomeHttp.JsonAsync(HttpMethod.Get, $"https://{at}/api/{key}/lights", null, stop, print).ConfigureAwait(false), bridge)]);
        });
    }

    private IEnumerable<HomeDevice> Lamps(JsonNode? lights, HomeDevice bridge) => (lights as JsonObject ?? []).Select(l =>
    {
        var s = l.Value?["state"];
        var can = new List<string> { "on" };
        if (s?["bri"] is not null) can.Add("level");
        if (s?["xy"] is not null) can.Add("color");
        if (s?["ct"] is not null) can.Add("warmth");
        return New(l.Value?["name"].Str() ?? "", l.Value?["type"].Str().Contains("plug", StringComparison.OrdinalIgnoreCase) == true ? "plug" : "light", Name, bridge.Address, bridge.Serial, l.Key, [.. can]) with { Print = bridge.Print };
    });

    private async Task<JsonNode?> LightsAsync(HomeDevice d, CancellationToken ct)
    {
        // All lamps are one question to the bridge: the app asks for every lamp at the same moment.
        var now = DateTime.UtcNow;
        var one = _once.AddOrUpdate(d.Address, _ => Ask(), (_, old) => now - old.At < TimeSpan.FromMilliseconds(300) ? old : Ask());
        return await one.Lights.WaitAsync(ct).ConfigureAwait(false);
        (DateTime, Task<JsonNode?>) Ask() => (now, HomeHttp.JsonAsync(HttpMethod.Get, $"https://{d.Address}/api/{keys.Of(d)}/lights", null, CancellationToken.None, d.Print));
    }

    private static bool Refused(JsonNode? n) => (n as JsonArray)?.FirstOrDefault()?["error"] is not null;

    public override async Task<IReadOnlyList<HomeDevice>?> PartsAsync(HomeDevice root, CancellationToken ct) => await LightsAsync(root, ct).ConfigureAwait(false) is JsonObject all ? [root, .. Lamps(all, root)] : null;

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        var all = await LightsAsync(d, ct).ConfigureAwait(false);
        if (Refused(all)) return new(null, Problem: "the bridge doesn't know me any more; add it again");
        if (d.Part.Length == 0) return new(null);
        if (all?[d.Part]?["state"] is not { } s) return new(null, Problem: "the bridge doesn't have it any more");
        if (s["reachable"].Bool() == false) return new(null, Problem: "the bridge can't reach it; it may be switched off at the wall");
        var mode = s["colormode"].Str();
        return new(s["on"].Bool(), s["bri"].Num() is { } b ? Percent(b, 254) : null, s["xy"] is JsonArray { Count: 2 } xy ? mode is "xy" or "hs" ? HexOf(xy[0].Num() ?? 0.3, xy[1].Num() ?? 0.3) : "ffffff" : null, s["ct"].Num() is > 0 and var m ? (int)(1_000_000 / m) : null);
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        var body = o.Verb switch
        {
            "on" or "off" => new JsonObject { ["on"] = o.Verb == "on" }, "level" => new() { ["on"] = true, ["bri"] = Math.Max(1, o.Level * 254 / 100) }, "warmth" => new() { ["on"] = true, ["ct"] = Math.Clamp(1_000_000 / o.Level, 153, 500) },
            "color" => new() { ["on"] = true, ["xy"] = new JsonArray(Xy(o.Value).X, Xy(o.Value).Y) }, _ => null,
        };
        if (body is null) return "it can't do that";
        return Refused(await HomeHttp.JsonAsync(HttpMethod.Put, $"https://{d.Address}/api/{keys.Of(d)}/lights/{Uri.EscapeDataString(d.Part)}/state", body, ct, d.Print).ConfigureAwait(false)) ? "the bridge refused" : null;
    }

    public override async Task<bool> ForgetAsync(HomeDevice root, CancellationToken ct) =>
        (await HomeHttp.JsonAsync(HttpMethod.Delete, $"https://{root.Address}/api/{keys.Of(root)}/config/whitelist/{keys.Of(root)}", null, ct, root.Print).ConfigureAwait(false))?[0]?["success"] is not null;

    /// <summary>Philips's own numbers for its lamps, from its developer pages.</summary>
    public static (double X, double Y) Xy(string hex)
    {
        static double G(int v) { var c = v / 255.0; return c > 0.04045 ? Math.Pow((c + 0.055) / 1.055, 2.4) : c / 12.92; }
        var (r, g, b) = Loose.Rgb(hex) is var (x, y, z) ? (G(x), G(y), G(z)) : default;
        var (cx, cy, cz) = (r * 0.4124 + g * 0.3576 + b * 0.1805, r * 0.2126 + g * 0.7152 + b * 0.0722, r * 0.0193 + g * 0.1192 + b * 0.9505);
        var all = cx + cy + cz;
        return all == 0 ? (0.3227, 0.329) : (Math.Round(cx / all, 4), Math.Round(cy / all, 4));
    }

    public static string HexOf(double x, double y)
    {
        if (y <= 0) return "ffffff";
        var (cx, cz) = (x / y, (1 - x - y) / y);
        double[] c = [cx * 3.2406 - 1.5372 - cz * 0.4986, -cx * 0.9689 + 1.8758 + cz * 0.0415, cx * 0.0557 - 0.2040 + cz * 1.0570];
        var most = Math.Max(c.Max(), 1e-6);
        return string.Concat(c.Select(v => Math.Max(0, v / most)).Select(v => v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055).Select(v => ((int)Math.Round(Math.Clamp(v, 0, 1) * 255)).ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    }
}

/// <summary>Shelly relays, plugs and dimmers, old (HTTP) and new (RPC), without Shelly's cloud.</summary>
public sealed class ShellyBrand(HomeKeys keys) : Brand
{
    public override string Name => "shelly";
    public override string Title => "Shelly";
    public override string Category => "plug";
    public override string Detail => "Plugs, relays and dimmers, without the cloud";
    public override IReadOnlyList<string> Steps => ["Connect the Shelly to your Wi-Fi with its own app first."];
    public override IReadOnlyList<HomeField> Fields => [Where, new("password", "Password", "secret", Hint: "Only if you set one on the device itself.")];
    public override IReadOnlyList<string> Services => ["_shelly._tcp", "_http._tcp"];
    public override Found? Recognize(Sighting s) => s.Way == "mdns" && s.Name.StartsWith("shelly", StringComparison.OrdinalIgnoreCase) ? new(Name, HomeTalk.Clean(s.Name.Split('-')[0]), Category, s["app"], s.Address, Mac(s.Name.Split('-')[^1])) : null;

    private (string, string)? Who(string password) => password.Length > 0 ? ("admin", password) : null;

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var (at, password) = (fields["address"], fields.GetValueOrDefault("password", ""));
        var about = await HomeHttp.JsonAsync(HttpMethod.Get, $"http://{at}/shelly", null, ct).ConfigureAwait(false);
        if (about?["mac"].Str() is not { Length: > 0 } mac) return PairStep.No("that isn't a Shelly");
        if (password.Length == 0 && (about["auth"].Bool() == true || about["auth_en"].Bool() == true)) return PairStep.No("It asks for a password. Fill in the one you set on the device");
        var modern = about["gen"].Num() >= 2;
        JsonNode? now, names = null;
        try
        {
            now = await StatusAsync(at, modern, password, ct).ConfigureAwait(false);
            if (!modern) names = await HomeHttp.JsonAsync(HttpMethod.Get, $"http://{at}/settings", null, ct, who: Who(password)).ConfigureAwait(false);
        }
        catch (NotAllowedException) { return PairStep.No("That password isn't right"); }
        var name = (modern ? about["name"] : names?["name"]).Str() is { Length: > 0 } n ? n : $"Shelly {about[modern ? "app" : "type"].Str()}";
        var parts = Parts(now, modern).ToList();
        return parts.Count == 0 ? PairStep.No("It has nothing I can switch") : PairStep.Done(password, [.. parts.Select((p, i) => New(parts.Count > 1 ? $"{name} {i + 1}" : name, p.Kind, Name, at, mac, (modern ? "" : "old ") + p.Part, [.. p.Can]))]);
    }

    private Task<JsonNode?> StatusAsync(string at, bool modern, string password, CancellationToken ct) => HomeHttp.JsonAsync(HttpMethod.Get, $"http://{at}/{(modern ? "rpc/Shelly.GetStatus" : "status")}", null, ct, who: Who(password));

    public static IEnumerable<(string Part, string Kind, List<string> Can)> Parts(JsonNode? s, bool modern)
    {
        if (modern)
            foreach (var (key, v) in s as JsonObject ?? [])
            {
                if (key.StartsWith("switch:", StringComparison.Ordinal)) yield return (key, "plug", v?["apower"] is null ? ["on"] : ["on", "watts"]);
                else if (key.StartsWith("light:", StringComparison.Ordinal)) yield return (key, "light", ["on", "level"]);
            }
        else
        {
            for (var i = 0; i < ((s?["relays"] as JsonArray)?.Count ?? 0); i++) yield return ($"relay:{i}", "plug", (s!["meters"] as JsonArray)?.Count > i ? ["on", "watts"] : ["on"]);
            for (var i = 0; i < ((s?["lights"] as JsonArray)?.Count ?? 0); i++) yield return ($"light:{i}", "light", ["on", "level"]);
        }
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        var modern = !d.Part.StartsWith("old ", StringComparison.Ordinal);
        var s = await StatusAsync(d.Address, modern, keys.Of(d), ct).ConfigureAwait(false);
        return Of(s, d.Part) ?? new(null, Problem: "it doesn't have that part any more");
    }

    public static HomeState? Of(JsonNode? s, string part)
    {
        if (!part.StartsWith("old ", StringComparison.Ordinal)) return s?[part] is not { } v ? null : new(v["output"].Bool(), v["brightness"].Num() is { } b ? (int)b : null) { Watts = v["apower"].Num() };
        var (kind, i) = part[4..].Split(':') is [var k, var n] ? (k, int.Parse(n, System.Globalization.CultureInfo.InvariantCulture)) : ("", 0);
        if ((s?[kind + "s"] as JsonArray)?.ElementAtOrDefault(i) is not { } x) return null;
        return new(x["ison"].Bool(), x["brightness"].Num() is { } l ? (int)l : null) { Watts = (s["meters"] as JsonArray)?.ElementAtOrDefault(i)?["power"].Num() };
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        var modern = !d.Part.StartsWith("old ", StringComparison.Ordinal);
        if ((modern ? d.Part : d.Part[4..]).Split(':') is not [var kind, var id] || o.Verb is not ("on" or "off" or "level")) return "it can't do that";
        var url = modern ? $"rpc/{(kind == "light" ? "Light" : "Switch")}.Set?id={id}&on={(o.Verb == "off" ? "false" : "true")}{(o.Verb == "level" ? $"&brightness={o.Level}" : "")}" : $"{kind}/{id}?turn={(o.Verb == "off" ? "off" : "on")}{(o.Verb == "level" ? $"&brightness={o.Level}" : "")}";
        await HomeHttp.JsonAsync(HttpMethod.Get, $"http://{d.Address}/{url}", null, ct, who: Who(keys.Of(d))).ConfigureAwait(false);
        return null;
    }
}

/// <summary>LED strips and lamps with the WLED firmware.</summary>
public sealed class WledBrand : Brand
{
    public override string Name => "wled";
    public override string Title => "WLED";
    public override string Category => "light";
    public override string Detail => "LED strips with the WLED firmware";
    public override IReadOnlyList<string> Services => ["_wled._tcp"];
    public override Found? Recognize(Sighting s) => s.Service == "_wled._tcp" ? new(Name, HomeTalk.Clean(s.Name), Category, "", s.Address, Mac(s["mac"])) : null;

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var about = await HomeHttp.JsonAsync(HttpMethod.Get, $"http://{fields["address"]}/json/info", null, ct).ConfigureAwait(false);
        return about?["mac"].Str() is not { Length: > 0 } mac || about["leds"] is null ? PairStep.No("that isn't a WLED") : PairStep.Done("", New(about["name"].Str(), "light", Name, fields["address"], mac, "", "on", "level", "color"));
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        var s = await HomeHttp.JsonAsync(HttpMethod.Get, $"http://{d.Address}/json/state", null, ct).ConfigureAwait(false);
        var c = s?["seg"]?[0]?["col"]?[0] as JsonArray;
        return new(s?["on"].Bool(), s?["bri"].Num() is { } b ? Percent(b, 255) : null, c is { Count: >= 3 } ? $"{(int)(c[0].Num() ?? 0):x2}{(int)(c[1].Num() ?? 0):x2}{(int)(c[2].Num() ?? 0):x2}" : null);
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        var body = o.Verb switch
        {
            "on" or "off" => new JsonObject { ["on"] = o.Verb == "on" }, "level" => new() { ["on"] = true, ["bri"] = Math.Max(1, o.Level * 255 / 100) },
            "color" => new() { ["on"] = true, ["seg"] = new JsonArray(new JsonObject { ["fx"] = 0, ["col"] = new JsonArray(Loose.Rgb(o.Value) is var (r, g, b) ? new JsonArray(r, g, b) : null) }) }, _ => null,
        };
        if (body is null) return "it can't do that";
        await HomeHttp.JsonAsync(HttpMethod.Post, $"http://{d.Address}/json/state", body, ct).ConfigureAwait(false);
        return null;
    }
}

/// <summary>What the UDP brands share: one question to one address, asked up to three times.</summary>
internal static class Udp
{
    public static async Task<byte[]> AskAsync(string address, int port, byte[] packet, Func<byte[], bool> mine, CancellationToken ct)
    {
        if (!IPAddress.TryParse(address, out var ip) || !HomeAddress.Allowed(ip)) throw new IOException("not on the home network");
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Connect(ip, port);
        for (var again = 0; again < 3; again++)
        {
            await udp.SendAsync(packet, ct).ConfigureAwait(false);
            using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
            within.CancelAfter(1200);
            try { while (true) if ((await udp.ReceiveAsync(within.Token).ConfigureAwait(false)).Buffer is var got && mine(got)) return got; }
            catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
        }
        throw new IOException("no answer");
    }
}

/// <summary>WiZ lamps and plugs (also sold by Philips), over their local UDP port.</summary>
public sealed class WizBrand : Brand
{
    private const int Port = 38899;
    public override string Name => "wiz";
    public override string Title => "WiZ";
    public override string Category => "light";
    public override string Detail => "Lights and plugs, also Philips Smart LED";
    public override IReadOnlyList<string> Steps => ["Connect it to your Wi-Fi with the WiZ app first.", "In that app: Settings, Security, Allow local communication."];
    public override IReadOnlyList<(int Port, byte[] Packet)> Probes => [(Port, Encoding.ASCII.GetBytes("{\"method\":\"getSystemConfig\",\"params\":{}}"))];
    public override Found? Recognize(Sighting s) => s.Way == "udp" && s.Service == $"{Port}" && Result(s.Raw) is { } r && r["mac"] is not null ? new(Name, Plug(r) ? "WiZ plug" : "WiZ light", Plug(r) ? "plug" : "light", r["moduleName"].Str(), s.Address, Mac(r["mac"].Str())) : null;
    private static bool Plug(JsonNode r) => r["moduleName"].Str().Contains("SOCKET", StringComparison.OrdinalIgnoreCase);

    private static JsonNode? Result(byte[] raw) { try { return JsonNode.Parse(raw)?["result"]; } catch (JsonException) { return null; } }
    private static async Task<JsonNode?> AskAsync(string at, string method, JsonObject args, CancellationToken ct) => Result(await Udp.AskAsync(at, Port, Encoding.UTF8.GetBytes(new JsonObject { ["method"] = method, ["params"] = args }.ToJsonString()), b => Encoding.UTF8.GetString(b).Contains($"\"{method}\"", StringComparison.Ordinal), ct).ConfigureAwait(false));

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var at = fields["address"];
        if (await AskAsync(at, "getSystemConfig", [], ct).ConfigureAwait(false) is not { } r || r["mac"] is null) return PairStep.No("that isn't a WiZ device");
        var module = r["moduleName"].Str();
        return PairStep.Done("", Plug(r) ? New("WiZ plug", "plug", Name, at, r["mac"].Str(), "", "on") : New("WiZ light", "light", Name, at, r["mac"].Str(), "", module.Contains("RGB", StringComparison.Ordinal) ? ["on", "level", "warmth", "color"] : module.Contains("TW", StringComparison.Ordinal) ? ["on", "level", "warmth"] : ["on", "level"]));
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        var s = await AskAsync(d.Address, "getPilot", [], ct).ConfigureAwait(false);
        return new(s?["state"].Bool(), d.Can.Contains("level") && s?["dimming"].Num() is { } l ? (int)l : null, !d.Can.Contains("color") ? null : s?["r"].Num() is { } r ? $"{(int)r:x2}{(int)(s["g"].Num() ?? 0):x2}{(int)(s["b"].Num() ?? 0):x2}" : "ffffff", d.Can.Contains("warmth") ? (int?)s?["temp"].Num() ?? 4000 : null);
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        var args = o.Verb switch
        {
            "on" or "off" => new JsonObject { ["state"] = o.Verb == "on" }, "level" => new() { ["state"] = true, ["dimming"] = Math.Max(10, o.Level) }, "warmth" => new() { ["state"] = true, ["temp"] = Math.Clamp(o.Level, 2200, 6500) },
            "color" when Loose.Rgb(o.Value) is var (r, g, b) => new() { ["state"] = true, ["r"] = r, ["g"] = g, ["b"] = b }, _ => null,
        };
        return args is null ? "it can't do that" : (await AskAsync(d.Address, "setPilot", args, ct).ConfigureAwait(false))?["success"].Bool() == true ? null : "it refused";
    }
}

/// <summary>TP-Link Kasa plugs, switches and lamps that still speak their open local protocol. Newer firmware and Tapo need TP-Link's account; those say nothing here.</summary>
public sealed class KasaBrand : Brand
{
    private const int Port = 9999;
    private const string About = "{\"system\":{\"get_sysinfo\":{}}}";
    public override string Name => "kasa";
    public override string Title => "TP-Link Kasa";
    public override string Category => "plug";
    public override string Detail => "Plugs, switches and lights with local control";
    public override IReadOnlyList<string> Steps => ["Connect it to your Wi-Fi with the Kasa app first."];
    public override IReadOnlyList<(int Port, byte[] Packet)> Probes => [(Port, Hide(About))];

    /// <summary>TP-Link's scrambling: each byte with the one before. It keeps nothing secret.</summary>
    public static byte[] Hide(string text) { byte k = 171; return [.. Encoding.UTF8.GetBytes(text).Select(b => k = (byte)(b ^ k))]; }
    public static string Show(ReadOnlySpan<byte> data) { byte k = 171; var o = new byte[data.Length]; for (var i = 0; i < data.Length; i++) { o[i] = (byte)(data[i] ^ k); k = data[i]; } return Encoding.UTF8.GetString(o); }

    private static JsonNode? Info(JsonNode? n) => n?["system"]?["get_sysinfo"];
    private static string Serial(JsonNode i) => Mac((i["mac"] ?? i["mic_mac"]).Str());
    private static bool Lamp(JsonNode i) => (i["type"] ?? i["mic_type"]).Str().Contains("BULB", StringComparison.OrdinalIgnoreCase);

    public override Found? Recognize(Sighting s)
    {
        if (s.Way != "udp" || s.Service != $"{Port}") return null;
        try { return Info(JsonNode.Parse(Show(s.Raw))) is { } i && Serial(i).Length == 12 ? new(Name, HomeTalk.Clean(i["alias"].Str(), "plug"), Lamp(i) ? "light" : "plug", i["model"].Str(), s.Address, Serial(i)) : null; }
        catch (JsonException) { return null; }
    }

    private static async Task<JsonNode?> AskAsync(string at, string text, CancellationToken ct)
    {
        if (!IPAddress.TryParse(at, out var ip) || !HomeAddress.Allowed(ip)) throw new IOException("not on the home network");
        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await tcp.ConnectAsync(ip, Port, ct).ConfigureAwait(false);
        var (stream, body) = (tcp.GetStream(), Hide(text));
        var packet = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(packet, body.Length);
        body.CopyTo(packet, 4);
        await stream.WriteAsync(packet, ct).ConfigureAwait(false);
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(head);
        if (length is < 2 or > 200_000) throw new IOException("not a Kasa answer");
        var answer = new byte[length];
        await stream.ReadExactlyAsync(answer, ct).ConfigureAwait(false);
        return JsonNode.Parse(Show(answer));
    }

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var at = fields["address"];
        if (Info(await AskAsync(at, About, ct).ConfigureAwait(false)) is not { } i || Serial(i).Length == 0) return PairStep.No("that isn't a Kasa device with local control");
        var name = i["alias"].Str();
        if (i["children"] is JsonArray { Count: > 0 } kids) return PairStep.Done("", [.. kids.Select(k => New(k!["alias"].Str(), "plug", Name, at, Serial(i), k["id"].Str(), "on"))]);
        if (!Lamp(i)) return PairStep.Done("", New(name, i["brightness"] is not null ? "light" : "plug", Name, at, Serial(i), "", i["brightness"] is not null ? ["on", "level"] : i["feature"].Str().Contains("ENE", StringComparison.Ordinal) ? ["on", "watts"] : ["on"]));
        List<string> can = ["on"];
        if (i["is_dimmable"].Bool() == true) can.Add("level");
        if (i["is_variable_color_temp"].Bool() == true) can.Add("warmth");
        if (i["is_color"].Bool() == true) can.Add("color");
        return PairStep.Done("", New(name, "light", Name, at, Serial(i), "", [.. can]));
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        var watts = d.Can.Contains("watts");
        var all = await AskAsync(d.Address, watts ? "{\"system\":{\"get_sysinfo\":{}},\"emeter\":{\"get_realtime\":{}}}" : About, ct).ConfigureAwait(false);
        return Of(all, d.Part);
    }

    public static HomeState Of(JsonNode? all, string part)
    {
        if (Info(all) is not { } i) return new(null, Problem: "it doesn't say");
        if (part.Length > 0) return (i["children"] as JsonArray)?.FirstOrDefault(k => k?["id"].Str() == part) is { } k ? new(k["state"].Bool()) : new(null, Problem: "it doesn't have that socket any more");
        var use = all!["emeter"]?["get_realtime"];
        if (i["light_state"] is not { } s) return new(i["relay_state"].Bool(), (int?)i["brightness"].Num()) { Watts = use?["power"].Num() ?? use?["power_mw"].Num() / 1000 };
        var v = s["on_off"].Bool() == true ? s : s["dft_on_state"] ?? s;
        return new(s["on_off"].Bool(), i["is_dimmable"].Bool() == true ? (int?)v["brightness"].Num() : null, i["is_color"].Bool() == true ? Loose.Hex(v["hue"].Num() ?? 0, (v["saturation"].Num() ?? 0) / 100) : null, i["is_variable_color_temp"].Bool() == true ? v["color_temp"].Num() is > 0 and var t ? (int)t : 4000 : null);
    }

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        JsonObject Switch(bool on) => new() { ["system"] = new JsonObject { ["set_relay_state"] = new JsonObject { ["state"] = on ? 1 : 0 } } };
        if (d.Can.Contains("warmth") || d.Can.Contains("color") || await IsLampAsync().ConfigureAwait(false))
        {
            var s = new JsonObject { ["on_off"] = o.Verb == "off" ? 0 : 1, ["ignore_default"] = o.Verb is "on" or "off" ? 0 : 1 };
            if (o.Verb == "level") s["brightness"] = o.Level;
            if (o.Verb == "warmth") s["color_temp"] = Math.Clamp(o.Level, 2500, 6500);
            if (o.Verb == "color" && Loose.HueOf(o.Value) is var (h, sat)) (s["hue"], s["saturation"], s["color_temp"]) = ((int)h, (int)(sat * 100), 0);
            await AskAsync(d.Address, new JsonObject { ["smartlife.iot.smartbulb.lightingservice"] = new JsonObject { ["transition_light_state"] = s } }.ToJsonString(), ct).ConfigureAwait(false);
            return null;
        }
        if (o.Verb is not ("on" or "off" or "level")) return "it can't do that";
        var order = Switch(o.Verb != "off");
        if (d.Part.Length > 0) order["context"] = new JsonObject { ["child_ids"] = new JsonArray(d.Part) };
        await AskAsync(d.Address, order.ToJsonString(), ct).ConfigureAwait(false);
        if (o.Verb == "level") await AskAsync(d.Address, new JsonObject { ["smartlife.iot.dimmer"] = new JsonObject { ["set_brightness"] = new JsonObject { ["brightness"] = o.Level } } }.ToJsonString(), ct).ConfigureAwait(false);
        return null;
        async Task<bool> IsLampAsync() => d.Kind == "light" && Info(await AskAsync(d.Address, About, ct).ConfigureAwait(false)) is { } i && Lamp(i);
    }
}

/// <summary>LIFX lamps, over their open local protocol.</summary>
public sealed class LifxBrand : Brand
{
    private const int Port = 56700;
    public override string Name => "lifx";
    public override string Title => "LIFX";
    public override string Category => "light";
    public override string Detail => "Lights, over your own network";
    public override IReadOnlyList<string> Steps => ["Connect it to your Wi-Fi with the LIFX app first."];
    public override IReadOnlyList<(int Port, byte[] Packet)> Probes => [(Port, Packet(2, [], all: true))];
    public override Found? Recognize(Sighting s) => s.Way == "udp" && s.Service == $"{Port}" && s.Raw.Length >= 36 && Type(s.Raw) == 3 ? new(Name, "LIFX light", Category, "", s.Address, Convert.ToHexString(s.Raw, 8, 6).ToLowerInvariant()) : null;

    private static int Type(byte[] p) => p.Length < 36 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(32));

    /// <summary>The head of 36 bytes from LIFX's own description, then what's sent.</summary>
    public static byte[] Packet(int type, byte[] body, bool all = false)
    {
        var p = new byte[36 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(p, (ushort)p.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2), (ushort)(1024 | 0x1000 | (all ? 0x2000 : 0)));
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), 0x4A525653);
        p[22] = (byte)(type is 2 or 101 ? 1 : 2); // an answer, or that it arrived
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(32), (ushort)type);
        body.CopyTo(p, 36);
        return p;
    }

    private static Task<byte[]> LampAsync(string at, CancellationToken ct) => Udp.AskAsync(at, Port, Packet(101, []), b => Type(b) == 107 && b.Length >= 88, ct);

    public override async Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct)
    {
        var p = await LampAsync(fields["address"], ct).ConfigureAwait(false);
        return PairStep.Done("", New(Encoding.UTF8.GetString(p, 48, 32).TrimEnd('\0') is { Length: > 0 } n ? n : "LIFX light", "light", Name, fields["address"], Convert.ToHexString(p, 8, 6), "", "on", "level", "color", "warmth"));
    }

    public static HomeState Of(byte[] p)
    {
        double U(int i) => BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(36 + i));
        return new(U(10) > 0, Percent(U(4), 65535), Loose.Hex(U(0) * 360 / 65536, U(2) / 65535), (int)U(6));
    }

    public override async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct) => Of(await LampAsync(d.Address, ct).ConfigureAwait(false));

    protected override async Task<string?> SetAsync(HomeDevice d, HomeOrder o, CancellationToken ct)
    {
        if (o.Verb is "level" or "color" or "warmth")
        {
            var now = await LampAsync(d.Address, ct).ConfigureAwait(false);
            var body = new byte[13];
            now.AsSpan(36, 8).CopyTo(body.AsSpan(1));
            void U(int i, double v) => BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1 + i), (ushort)Math.Clamp(v, 0, 65535));
            if (o.Verb == "level") U(4, o.Level * 655.35);
            if (o.Verb == "warmth") { U(2, 0); U(6, o.Level); }
            if (o.Verb == "color" && Loose.HueOf(o.Value) is var (h, s)) { U(0, h * 65536 / 360); U(2, s * 65535); }
            await Udp.AskAsync(d.Address, Port, Packet(102, body), b => Type(b) == 45, ct).ConfigureAwait(false);
        }
        var power = new byte[6];
        if (o.Verb != "off") (power[0], power[1]) = (0xFF, 0xFF);
        await Udp.AskAsync(d.Address, Port, Packet(117, power), b => Type(b) == 45, ct).ConfigureAwait(false);
        return null;
    }
}
