using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>Something in the house JARVIS may switch one day: a lamp, the TV, a speaker. config/home.json, see docs/DEVICE_AGENTS.md.</summary>
/// <param name="Kind">light, tv, speaker, climate or plug.</param>
/// <param name="Driver">Which <see cref="IHomeDriver"/> knows how to talk to it.</param>
public sealed record HomeDevice(string Id, string Name, string Kind, string Driver, string Address = "", string Room = "", bool Enabled = false);

/// <param name="Verb">on, off, level (0-100), brighter, dimmer, color (<paramref name="Value"/>: rrggbb), warmth (Level: kelvin), warmer, cooler, or state.</param>
public sealed record HomeOrder(string Kind, string Said, string Verb, int Level = 0, string Value = "");

/// <summary>What a lamp says about itself; null: it doesn't say.</summary>
public sealed record HomeState(bool? On, int? Level = null, string? Color = null, int? Kelvin = null, string? Problem = null);

/// <summary>One brand or protocol. It answers with what the device itself reported, never with what it hopes.</summary>
public interface IHomeDriver
{
    string Name { get; }
    Task<(bool Ok, string Say)> DoAsync(HomeDevice device, HomeOrder order, CancellationToken ct);
    Task<HomeState> StateAsync(HomeDevice device, CancellationToken ct) => Task.FromResult(new HomeState(null, Problem: "it doesn't say"));
    /// <summary>What answers on his own network and could be added: never added by itself.</summary>
    Task<IReadOnlyList<HomeDevice>> FindAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<HomeDevice>>([]);
}

/// <summary>Finds the thing he means and hands the order to its driver. Without one he says so, instead of the model pretending.</summary>
public sealed partial class HomeDevices(IReadOnlyList<HomeDevice> devices, IReadOnlyList<IHomeDriver> drivers)
{
    public static IReadOnlyList<HomeDevice> Load(string file, out string? problem)
    {
        problem = null;
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<HomeDevice>>(File.ReadAllText(file), Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { problem = ex.Message; return []; }
    }

    public IReadOnlyList<HomeDevice> All => devices;
    public IReadOnlyList<IHomeDriver> Drivers => drivers;

    private static readonly Dictionary<string, string> Colors = new() { ["red"] = "ff0000", ["green"] = "00ff00", ["blue"] = "0000ff", ["yellow"] = "ffd000", ["orange"] = "ff7000", ["purple"] = "8000ff", ["violet"] = "8000ff", ["pink"] = "ff40a0", ["cyan"] = "00ffff", ["turquoise"] = "00e0c0", ["magenta"] = "ff00ff" };
    private static readonly Dictionary<string, int> Whites = new() { ["warm white"] = 2700, ["soft white"] = 2700, ["white"] = 4000, ["neutral white"] = 4000, ["cool white"] = 5500, ["cold white"] = 6000, ["daylight"] = 6000, ["candlelight"] = 2000 };

    /// <summary>Lamps: colours, warm and cold, a bit more or less, and how they are. On, off and a percentage are the same for everything, further down.</summary>
    private static HomeOrder? Light(string s)
    {
        s = Regex.Replace(Regex.Replace(s, "^(?:(?:please|can you|could you|would you) )+|(?: (?:please|now))+$", ""), @"\s+", " ");
        const string lamp = @"(?<thing>(?:all )?(?:of )?(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?))";
        var tints = string.Join("|", Colors.Keys.Concat(Whites.Keys).OrderByDescending(k => k.Length));
        if (Regex.Match(s, $"^(?:make|turn|set|change|switch) {lamp} (?:to )?(?<c>{tints})$") is { Success: true } tint)
            return Colors.TryGetValue(tint.Groups["c"].Value, out var hex) ? new("light", tint.Groups["thing"].Value, "color", Value: hex) : new("light", tint.Groups["thing"].Value, "warmth", Whites[tint.Groups["c"].Value]);
        if (Regex.Match(s, $"^(?:make|set|change) {lamp} (?:to )?(?<k>\\d{{4}}) ?(?:k|kelvin)$") is { Success: true } kelvin) return new("light", kelvin.Groups["thing"].Value, "warmth", Math.Clamp(int.Parse(kelvin.Groups["k"].Value), 1500, 6500));
        if (Regex.Match(s, $"^(?:make|turn) {lamp} (?:a (?:bit|little) )?(?<how>brighter|dimmer|darker|warmer|cooler|colder|up|down)$|^(?<do>dim|brighten) {lamp}(?: a (?:bit|little))?$") is { Success: true } bit)
            return new("light", bit.Groups["thing"].Value, (bit.Groups["how"].Value + bit.Groups["do"].Value) switch { "brighter" or "up" or "brighten" => "brighter", "warmer" => "warmer", "cooler" or "colder" => "cooler", _ => "dimmer" });
        if (Regex.Match(s, $"^(?:is|are) {lamp} (?:on|off)$|^(?:how|what) (?:is|are) {lamp}(?: set to| like)?$") is { Success: true } state) return new("light", state.Groups["thing"].Value, "state");
        return Regex.Match(s, $"^(?:make|turn|set|put|dim|brighten) {lamp} (?:down |up )?(?:to |at )?(?<l>\\d{{1,3}}) ?(?:%|percent)$") is { Success: true } level ? new("light", level.Groups["thing"].Value, "level", Math.Min(100, int.Parse(level.Groups["l"].Value))) : null;
    }

    public static HomeOrder? Parse(string request)
    {
        if (Light(Regex.Replace(ListenGate.StripName(request).ToLowerInvariant(), @"[^\w\s%]", " ").Trim()) is { } light) return light;
        if (Order().Match(Regex.Replace(ListenGate.StripName(request).ToLowerInvariant(), @"[^\w\s%]", " ").Trim()) is not { Success: true } m) return null;
        var said = m.Groups["thing"].Value.Trim();
        var kind = Regex.IsMatch(said, @"light|lamp") ? "light" : Regex.IsMatch(said, @"\btv|television") ? "tv" : Regex.IsMatch(said, "speaker") ? "speaker" : Regex.IsMatch(said, @"\bac\b|a c|air con|heat") ? "climate" : "plug";
        return m.Groups["level"].Success ? new(kind, said, "level", Math.Min(100, int.Parse(m.Groups["level"].Value))) : new(kind, said, m.Groups["off"].Success ? "off" : "on");
    }

    public async Task<(bool Ok, string Say)?> HandleAsync(string request, bool his, CancellationToken ct)
    {
        if (Parse(request) is not { } order) return null;
        var of = devices.Where(d => d.Enabled && d.Kind == order.Kind).ToList();
        var named = of.Where(d => order.Said.Contains(d.Name, StringComparison.OrdinalIgnoreCase) || d.Room.Length > 0 && order.Said.Contains(d.Room, StringComparison.OrdinalIgnoreCase)).ToList();
        if (of.Count == 0) return (false, $"No {order.Kind switch { "light" => "lights are", "tv" => "TV is", "speaker" => "speakers are", "climate" => "air conditioning is", _ => "plugs are" }} connected to me yet, so I can't switch {(order.Kind is "light" or "speaker" or "plug" ? "them" : "it")}.");
        // "The kitchen lights" with none there: not all the others instead.
        if (named.Count == 0 && Regex.Replace(order.Said, @"\b(?:all|of|the|my|house|lights?|lamps?|tv|television|speakers?|plug)\b", "").Trim() is { Length: > 0 } which) return (false, $"I don't know {which} {(order.Kind == "light" ? "lights" : order.Kind)}. I have: {string.Join(", ", of.Select(d => d.Name))}.");
        if (!his) return (false, "Only the owner can switch things in the house.");
        return await DoAsync(named.Count > 0 ? named : of, order, ct).ConfigureAwait(false);
    }

    /// <summary>The same order for each of them, in words and from the app alike.</summary>
    public async Task<(bool Ok, string Say)> DoAsync(IReadOnlyList<HomeDevice> which, HomeOrder order, CancellationToken ct)
    {
        var say = new List<string>();
        var ok = true;
        foreach (var d in which)
        {
            if (order.Verb == "state")
            {
                var s = drivers.FirstOrDefault(x => x.Name == d.Driver) is { } asked ? await asked.StateAsync(d, ct).ConfigureAwait(false) : new(null, Problem: "I don't know how to talk to it yet");
                ok &= s.Problem is null;
                say.Add(s.Problem is { } p ? $"{d.Name}: {p}." : $"{d.Name} is {(s.On == true ? $"on{(s.Level is { } l ? $" at {l} percent" : "")}" : s.On == false ? "off" : "not telling me")}.");
                continue;
            }
            var (done, words) = drivers.FirstOrDefault(x => x.Name == d.Driver) is { } driver ? await driver.DoAsync(d, order, ct).ConfigureAwait(false) : (false, $"I don't know how to talk to {d.Name} yet.");
            ok &= done;
            say.Add(words);
        }
        return (ok, string.Join(" ", say));
    }

    public async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct) =>
        !d.Enabled ? new(null, Problem: "it's turned off in home.json") : drivers.FirstOrDefault(x => x.Name == d.Driver) is { } driver ? await driver.StateAsync(d, ct).ConfigureAwait(false) : new(null, Problem: "I don't know how to talk to it yet");

    [GeneratedRegex(@"^(?:please |can you |could you )*(?:(?:turn|switch) (?:(?<on>on)|(?<off>off)) (?<thing>(?:all )?(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?|tv|television|speakers?|a ?c|air condition(?:er|ing)|heat(?:er|ing)|plug))|(?:turn|switch) (?<thing>(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?|tv|television|speakers?|a ?c|air condition(?:er|ing)|heat(?:er|ing)|plug)) (?:(?<on>on)|(?<off>off))|(?:dim|set|brighten) (?<thing>(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?)) to (?<level>\d{1,3})\s*(?:%|percent)?)(?: please)?$")]
    private static partial Regex Order();
}
