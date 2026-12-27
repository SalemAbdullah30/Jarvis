using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Home;

/// <summary>Something he fills in when he adds a device. <paramref name="Kind"/>: text, number or secret.</summary>
public sealed record HomeField(string Key, string Label, string Kind = "text", bool Required = false, string Hint = "", IReadOnlyList<string>? Options = null);

/// <summary>One answer to the search on his own network. Everything in it was said by a stranger: it's only ever compared and shown.</summary>
/// <param name="Way">mdns, ssdp, udp or tailscale.</param>
/// <param name="Service">"_hue._tcp", the search target, or the port that was asked.</param>
public sealed record Sighting(string Way, string Service, string Name, string Address, IReadOnlyDictionary<string, string> Text, byte[] Raw)
{
    public string this[string key] => Text.TryGetValue(key, out var v) ? v : "";
}

/// <summary>Something that could be added. Nothing is, until he does it.</summary>
public sealed record Found(string Brand, string Name, string Category, string Detail, string Address, string Serial) { public string Key { get; init; } = ""; }

/// <summary>
/// One step of adding: a reason why not, something he has to do first (a code or a button, then <see cref="Next"/>), or what was added.
/// </summary>
public sealed record PairStep
{
    public string? Problem { get; init; }
    /// <summary>code or button; empty: done.</summary>
    public string Wait { get; init; } = "";
    public string Prompt { get; init; } = "";
    public Func<string, CancellationToken, Task<PairStep>>? Next { get; init; }
    /// <summary>The first one holds the key; the others hang on it.</summary>
    public IReadOnlyList<HomeDevice> Devices { get; init; } = [];
    public string Key { get; init; } = "";
    /// <summary>For what isn't kept with the devices in the house (a TV, a computer): its id in the app, and what to say.</summary>
    public string Id { get; init; } = "";
    public string Say { get; init; } = "";

    public static PairStep No(string why) => new() { Problem = why };
    public static PairStep Button(string prompt, Func<string, CancellationToken, Task<PairStep>> next) => new() { Wait = "button", Prompt = prompt, Next = next };
    public static PairStep Code(string prompt, Func<string, CancellationToken, Task<PairStep>> next) => new() { Wait = "code", Prompt = prompt, Next = next };
    public static PairStep Done(string key, params IReadOnlyList<HomeDevice> devices) => new() { Key = key, Devices = devices };
}

/// <summary>
/// One brand or protocol: how it shows itself on the network, how it's added, and how it's told to do something. A new one is a new class in the list in
/// ServerApp; the app, the voice and the rest of JARVIS need nothing else. Only what works at home, without a cloud account.
/// </summary>
public abstract class Brand : IHomeDriver
{
    /// <summary>In the app and in data/home.json.</summary>
    public abstract string Name { get; }
    public abstract string Title { get; }
    /// <summary>light, plug, hub, camera, speaker, tv, ubuntu or windows.</summary>
    public abstract string Category { get; }
    public virtual string Detail => "";
    public virtual IReadOnlyList<string> Steps => [];
    public virtual IReadOnlyList<HomeField> Fields => [Where];
    /// <summary>Why it can't be added now.</summary>
    public virtual string? Off => null;

    /// <summary>What it calls itself in mDNS ("_hue._tcp") and SSDP, and what to ask by UDP on the whole home network.</summary>
    public virtual IReadOnlyList<string> Services => [];
    public virtual IReadOnlyList<string> Searches => [];
    public virtual IReadOnlyList<(int Port, byte[] Packet)> Probes => [];
    public virtual Found? Recognize(Sighting s) => null;
    /// <summary>For what isn't found by asking the network.</summary>
    public virtual Task<IReadOnlyList<Found>> LookAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Found>>([]);
    public virtual bool Discovers => Services.Count + Searches.Count + Probes.Count > 0;
    /// <summary>Added already, for what isn't in <see cref="HomeDevices"/>.</summary>
    public virtual bool Knows(Found f) => false;

    public abstract Task<PairStep> BeginAsync(IReadOnlyDictionary<string, string> fields, Found? found, CancellationToken ct);
    /// <summary>What hangs on it now, asked again (a lamp he added to the bridge since).</summary>
    public virtual Task<IReadOnlyList<HomeDevice>?> PartsAsync(HomeDevice root, CancellationToken ct) => Task.FromResult<IReadOnlyList<HomeDevice>?>(null);
    /// <summary>The key given back, where the brand can. True: it's worthless there too.</summary>
    public virtual Task<bool> ForgetAsync(HomeDevice root, CancellationToken ct) => Task.FromResult(false);

    public virtual Task<HomeState> StateAsync(HomeDevice device, CancellationToken ct) => Task.FromResult(new HomeState(null, Problem: "it doesn't say"));
    /// <summary>Null: it was told. "Brighter" and the like have become a number before.</summary>
    protected virtual Task<string?> SetAsync(HomeDevice device, HomeOrder order, CancellationToken ct) => Task.FromResult<string?>("I can't switch it");

    protected static readonly HomeField Where = new("address", "Address", Required: true, Hint: "On your home network, for example 192.168.1.50. Its own app or your router shows it.");
    /// <summary>How long it needs before it tells of the change.</summary>
    protected virtual int Settle => 350;

    /// <summary>Told, and then asked how it is: what he hears is what the device said, not what was hoped.</summary>
    public async Task<(bool Ok, string Say)> DoAsync(HomeDevice d, HomeOrder order, CancellationToken ct)
    {
        try
        {
            if (order.Verb is "brighter" or "dimmer" or "louder" or "quieter" or "warmer" or "cooler")
            {
                var now = await StateAsync(d, ct).ConfigureAwait(false);
                if (now.Problem is { } off) return (false, $"{d.Name}: {off}.");
                order = order.Verb switch
                {
                    "brighter" => order with { Verb = "level", Level = Math.Min(100, (now.On == false ? 0 : now.Level ?? 50) + 20) }, "dimmer" => order with { Verb = "level", Level = Math.Max(5, (now.Level ?? 50) - 20) },
                    "louder" => order with { Verb = "volume", Level = Math.Min(100, (now.Volume ?? 20) + 10) }, "quieter" => order with { Verb = "volume", Level = Math.Max(0, (now.Volume ?? 20) - 10) },
                    "warmer" => order with { Verb = "warmth", Level = Math.Max(2000, (now.Kelvin ?? 3500) - 700) }, _ => order with { Verb = "warmth", Level = Math.Min(6500, (now.Kelvin ?? 3500) + 700) },
                };
            }
            if (order is { Verb: "level", Level: 0 }) order = order with { Verb = "off" };
            if (await SetAsync(d, order, ct).ConfigureAwait(false) is { } problem) return (false, $"{d.Name}: {problem}.");
            for (var again = 0; ; again++)
            {
                await Task.Delay(Settle << again, ct).ConfigureAwait(false);
                var after = await StateAsync(d, ct).ConfigureAwait(false);
                if (Differs(order, after) is not { } still) return (true, Said(d.Name, order, after));
                if (again == 2) return (false, $"I told {d.Name}, but {still}.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException or InvalidOperationException or FormatException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (false, $"{d.Name}: it doesn't answer.");
        }
    }

    /// <summary>Null: it is as he asked, or it doesn't say.</summary>
    private static string? Differs(HomeOrder o, HomeState s) => s.Problem is { } p ? p : o.Verb switch
    {
        "on" => s.On == false ? "it says it's still off" : null, "off" => s.On == true ? "it says it's still on" : null,
        "level" => s.On == false ? "it says it's off" : s.Level is { } l && Math.Abs(l - o.Level) > 6 ? $"it says it's at {l} percent" : null,
        "volume" => s.Volume is { } v && Math.Abs(v - o.Level) > 6 ? $"it says the volume is {v} percent" : null,
        "mute" => s.Muted == false ? "it isn't muted" : null, "unmute" => s.Muted == true ? "it's still muted" : null, _ => null,
    };

    private static string Said(string name, HomeOrder o, HomeState s) => o.Verb switch
    {
        "on" => $"{name} is on.", "off" => $"{name} is off.", "level" => $"{name} is at {s.Level ?? o.Level} percent.", "color" => $"{name} has its new colour.", "warmth" => $"{name} is at {s.Kelvin ?? o.Level} kelvin.",
        "volume" => $"{name}'s volume is {s.Volume ?? o.Level} percent.", "mute" => $"{name} is muted.", "unmute" => $"{name} is unmuted.", "pause" => $"{name} is paused.", "play" => $"{name} is playing.", "next" => $"{name}: the next one.", _ => $"{name}: done.",
    };

    protected static HomeDevice New(string name, string kind, string driver, string address, string serial = "", string part = "", params string[] can) =>
        new("", HomeTalk.Clean(name, kind), kind, driver, address, "", true) { Serial = serial.ToLowerInvariant(), Part = part, Can = can };

    protected static string Mac(string s) => Regex.Replace(s, "[^0-9A-Fa-f]", "").ToLowerInvariant();
    protected static int Percent(double part, double all) => (int)Math.Clamp(Math.Round(part * 100 / all), part > 0 ? 1 : 0, 100);
    protected static string Number(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);
}

/// <summary>Which addresses he may give or that may be found: his home network and Tailscale, never this machine itself and never the internet.</summary>
public static class HomeAddress
{
    public static bool Allowed(IPAddress a) => !IPAddress.IsLoopback(a) && a.MapToIPv4().GetAddressBytes() is var b && a.MapToIPv4() is var four && (a.AddressFamily == global::System.Net.Sockets.AddressFamily.InterNetwork || a.IsIPv4MappedToIPv6)
        && !(b[0] == 169 && b[1] == 254) && HomeNetwork.IsHome(four, true);

    /// <summary>"192.168.1.20", with a port or as a web address too. Null: it isn't one of his.</summary>
    public static string? Of(string typed)
    {
        var host = Regex.Replace(typed.Trim(), "^[a-z]+://|[/?#].*$", "", RegexOptions.IgnoreCase);
        host = Regex.Replace(host, @":\d{1,5}$", "");
        return IPAddress.TryParse(host, out var ip) && Allowed(ip) && ip.ToString() == host ? host : null;
    }

    public const string No = "Give its address on your home network or Tailscale, for example 192.168.1.50.";
}

/// <summary>Keys and passwords of his devices, in a file only the service can read. Never in an answer, a log or the list of devices.</summary>
public sealed class HomeKeys(string? file, Action<string, string> write)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _all = Read(file);

    private static Dictionary<string, string> Read(string? file)
    {
        try { return file is not null && File.Exists(file) ? global::System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception ex) when (ex is global::System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    public string Of(HomeDevice d) { lock (_lock) return _all.GetValueOrDefault(d.Root, ""); }

    public void Set(string id, string key)
    {
        lock (_lock)
        {
            if (key.Length == 0 ? !_all.Remove(id) : _all.GetValueOrDefault(id) == key) return;
            if (key.Length > 0) _all[id] = key;
            if (file is not null) write(file, global::System.Text.Json.JsonSerializer.Serialize(_all));
        }
    }
}
