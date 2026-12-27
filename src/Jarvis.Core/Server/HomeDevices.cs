using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>Something in the house JARVIS may switch one day: a lamp, the TV, a speaker. config/home.json, see docs/DEVICE_AGENTS.md.</summary>
/// <param name="Kind">light, plug, speaker, hub, camera, tv or climate.</param>
/// <param name="Driver">Which <see cref="IHomeDriver"/> knows how to talk to it.</param>
public sealed record HomeDevice(string Id, string Name, string Kind, string Driver, string Address = "", string Room = "", bool Enabled = false)
{
    /// <summary>The device it hangs on (a lamp on a bridge); its key is that one's. Empty: it's one of its own.</summary>
    public string Hub { get; init; } = "";
    /// <summary>What the hub, or a device with several sockets, calls it.</summary>
    public string Part { get; init; } = "";
    /// <summary>What it says it is, whatever address the router gives it: how it's found again.</summary>
    public string Serial { get; init; } = "";
    /// <summary>SHA-256 of the certificate it showed when it was added; another one gets no key.</summary>
    public string Print { get; init; } = "";
    /// <summary>on, level, color, warmth, volume, media, watts. Empty: not known.</summary>
    public IReadOnlyList<string> Can { get; init; } = [];
    public IReadOnlyList<string> Aliases { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public string Root => Hub.Length > 0 ? Hub : Id;
}

/// <param name="Verb">on, off, level (0-100), brighter, dimmer, color (<paramref name="Value"/>: rrggbb), warmth (Level: kelvin), warmer, cooler, volume (0-100), louder, quieter, mute, unmute, play, pause, next, or state.</param>
public sealed record HomeOrder(string Kind, string Said, string Verb, int Level = 0, string Value = "");

/// <summary>What a device says about itself; null: it doesn't say. A speaker is on while it plays.</summary>
public sealed record HomeState(bool? On, int? Level = null, string? Color = null, int? Kelvin = null, string? Problem = null)
{
    public double? Watts { get; init; }
    public int? Volume { get; init; }
    public bool? Muted { get; init; }
}

/// <summary>One brand or protocol. It answers with what the device itself reported, never with what it hopes.</summary>
public interface IHomeDriver
{
    string Name { get; }
    Task<(bool Ok, string Say)> DoAsync(HomeDevice device, HomeOrder order, CancellationToken ct);
    Task<HomeState> StateAsync(HomeDevice device, CancellationToken ct) => Task.FromResult(new HomeState(null, Problem: "it doesn't say"));
}

/// <summary>
/// Every device in the house (data/home.json, added and removed while he runs), and the one place an order for them goes through: his own switch for a device is
/// looked at here, whoever asks. Without a driver he says so, instead of the model pretending.
/// </summary>
public sealed partial class HomeDevices(IReadOnlyList<HomeDevice> devices, IReadOnlyList<IHomeDriver> drivers, string? file = null)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Lock _lock = new();
    private IReadOnlyList<HomeDevice> _all = [.. devices];

    public static IReadOnlyList<HomeDevice> Load(string file, out string? problem)
    {
        problem = null;
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<HomeDevice>>(File.ReadAllText(file), Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { problem = ex.Message; return []; }
    }

    public IReadOnlyList<HomeDevice> All { get { lock (_lock) return _all; } }
    public IReadOnlyList<IHomeDriver> Drivers => drivers;
    /// <summary>Why this one may not be switched: he turned that off in the app.</summary>
    public Func<HomeDevice, string?> Refused { get; set; } = _ => null;
    public HomeDevice? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    /// <summary>New ones get an id and a name nothing else has; one that's known already keeps its id, name and room. Gives them back as they're kept.</summary>
    public IReadOnlyList<HomeDevice> Add(IReadOnlyList<HomeDevice> some)
    {
        lock (_lock)
        {
            var (all, kept) = (_all.ToList(), new List<HomeDevice>());
            foreach (var d in some)
            {
                var root = kept.Count > 0 && (kept[0].Driver, kept[0].Serial) == (d.Driver, d.Serial) ? kept[0].Root : "";
                var at = all.FindIndex(o => o.Driver == d.Driver && o.Part == d.Part && (d.Serial.Length > 0 ? o.Serial == d.Serial : o.Address == d.Address));
                HomeDevice one;
                if (at >= 0) all[at] = one = d with { Id = all[at].Id, Name = all[at].Name, Room = all[at].Room, Aliases = all[at].Aliases, Hub = root == all[at].Id ? "" : root };
                else
                {
                    string Free(string wanted, Func<string, bool> taken, string gap) { var s = wanted; for (var n = 2; taken(s); n++) s = $"{wanted}{gap}{n}"; return s; }
                    var name = Free(d.Name, n => all.Exists(o => o.Name.Equals(n, StringComparison.OrdinalIgnoreCase)), " ");
                    var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } g ? g : d.Kind;
                    all.Add(one = d with { Name = name, Id = Free(slug, i => all.Exists(o => o.Id == i), "-"), Hub = root });
                }
                kept.Add(one);
            }
            Keep(all);
            return kept;
        }
    }

    public void Change(Func<HomeDevice, HomeDevice?> each) { lock (_lock) Keep([.. _all.Select(each).OfType<HomeDevice>()]); }

    private void Keep(List<HomeDevice> all)
    {
        _all = all;
        if (file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(all, Options));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    public static IReadOnlyList<HomeDevice> Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<HomeDevice>>(File.ReadAllText(file), Options) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    private static readonly Dictionary<string, string> Colors = new() { ["red"] = "ff0000", ["green"] = "00ff00", ["blue"] = "0000ff", ["yellow"] = "ffd000", ["orange"] = "ff7000", ["purple"] = "8000ff", ["violet"] = "8000ff", ["pink"] = "ff40a0", ["cyan"] = "00ffff", ["turquoise"] = "00e0c0", ["magenta"] = "ff00ff" };
    private static readonly Dictionary<string, int> Whites = new() { ["warm white"] = 2700, ["soft white"] = 2700, ["white"] = 4000, ["neutral white"] = 4000, ["cool white"] = 5500, ["cold white"] = 6000, ["daylight"] = 6000, ["candlelight"] = 2000 };

    public static string Tints { get; } = string.Join("|", Colors.Keys.Concat(Whites.Keys).OrderByDescending(k => k.Length));
    public static (string Verb, int Level, string Value) Tint(string word) => Colors.TryGetValue(word, out var hex) ? ("color", 0, hex) : ("warmth", Whites[word], "");

    /// <summary>Lamps: colours, warm and cold, a bit more or less, and how they are. On, off and a percentage are the same for everything, further down.</summary>
    private static HomeOrder? Light(string s)
    {
        s = Regex.Replace(Regex.Replace(s, "^(?:(?:please|can you|could you|would you) )+|(?: (?:please|now))+$", ""), @"\s+", " ");
        const string lamp = @"(?<thing>(?:all )?(?:of )?(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?))";
        if (Regex.Match(s, $"^(?:make|turn|set|change|switch) {lamp} (?:to )?(?<c>{Tints})$") is { Success: true } tint)
            return Tint(tint.Groups["c"].Value) is var (verb, warmth, hex) ? new("light", tint.Groups["thing"].Value, verb, warmth, hex) : null;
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

    public static IReadOnlyList<string> Actions { get; } = ["on", "off", "level", "brighter", "dimmer", "color", "volume", "louder", "quieter", "mute", "unmute", "play", "pause", "next", "state"];
    public bool Switchable => Meant.Any(d => d.Kind != "hub");

    /// <summary>What the model is told: which there are, and where. How each one is changes all the time; it asks for that.</summary>
    public string Note() => Meant.Where(d => d.Kind != "hub").ToList() is { Count: > 0 } all
        ? $" In his house, for your house tool: {string.Join("; ", all.Take(40).GroupBy(d => d.Room).Select(g => $"{(g.Key.Length > 0 ? $"in the {g.Key}" : "no room")}: {string.Join(", ", g.Select(d => $"{d.Name} ({d.Kind})"))}"))}." : "";

    /// <summary>One call of the model's tool, for the model. The names in it are looked up, never carried out.</summary>
    public async Task<string> ToolAsync(string device, string action, string value, bool his, CancellationToken ct)
    {
        if (!his) return "Failed: only the owner can switch things in the house.";
        var all = Meant.Where(d => d.Kind != "hub").ToList();
        var said = Jarvis.Core.Home.HomeTalk.Clean(device);
        var which = all.Where(d => d.Name.Equals(said, StringComparison.OrdinalIgnoreCase) || d.Aliases.Contains(said, StringComparer.OrdinalIgnoreCase)).ToList();
        if (which.Count == 0) which = [.. all.Where(d => d.Room.Length > 0 && d.Room.Equals(said, StringComparison.OrdinalIgnoreCase) && Able(d, action))];
        if (which.Count == 0) return $"There's no \"{said}\". There is: {string.Join(", ", all.Take(40).Select(d => d.Name))}.";
        var n = int.TryParse(Regex.Match(value, @"^\d{1,3}").Value, out var l) ? Math.Min(100, l) : -1;
        HomeOrder? order = action switch
        {
            "level" or "volume" => n < 0 ? null : new("", said, action, n), "color" => Regex.IsMatch(value.ToLowerInvariant(), $"^(?:{Tints})$") && Tint(value.ToLowerInvariant()) is var (verb, warmth, hex) ? new("", said, verb, warmth, hex) : null,
            _ => Actions.Contains(action) ? new("", said, action) : null,
        };
        if (order is null) return $"That action or value isn't possible. Actions: {string.Join(", ", Actions)}; level and volume need 0-100.";
        var (ok, say) = await DoAsync(which, order, ct).ConfigureAwait(false);
        return $"{(ok ? "Done" : "Failed")}: {say}";
    }

    private IReadOnlyList<HomeDevice> Meant => [.. All.Where(d => d.Enabled && d.Kind is not "camera")];
    /// <summary>Something he registered, by its name or room, or lights and the like in general.</summary>
    public bool Knows(string request) => Parse(request) is not null || Jarvis.Core.Home.HomeTalk.Parse(request, Meant) is not null;

    /// <summary>An order that names something registered. Before the desktop's own words, so "pause the kitchen speaker" is about the speaker.</summary>
    public async Task<(bool Ok, string Say)?> NamedAsync(string request, bool his, CancellationToken ct)
    {
        if (Jarvis.Core.Home.HomeTalk.Asks(request, Meant) is { } room && his && Meant.Where(d => room.Length == 0 || d.Room == room).ToList() is { Count: > 0 } here)
            return (true, $"{(room.Length > 0 ? $"In the {room}" : "You have")}: {string.Join(", ", here.Take(20).Select(d => d.Name + (room.Length == 0 && d.Room.Length > 0 ? $" in the {d.Room}" : "")))}{(here.Count > 20 ? $" and {here.Count - 20} more" : "")}.");
        if (Jarvis.Core.Home.HomeTalk.Parse(request, Meant) is not var (which, order)) return null;
        return his ? await DoAsync(which, order, ct).ConfigureAwait(false) : (false, "Only the owner can switch things in the house.");
    }

    public async Task<(bool Ok, string Say)?> HandleAsync(string request, bool his, CancellationToken ct)
    {
        if (await NamedAsync(request, his, ct).ConfigureAwait(false) is { } done) return done;
        if (Parse(request) is not { } order) return null;
        var of = All.Where(d => d.Enabled && d.Kind == order.Kind).ToList();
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
        // Of several, those that can: "everything in the office off" leaves out what has no switch.
        var able = which.Where(d => Able(d, order.Verb)).ToList();
        if (able.Count == 0) return (false, which.Count == 1 ? $"{which[0].Name} can't do that." : "None of them can do that.");
        var done = await Task.WhenAll(able.Select(d => OneAsync(d, order, ct))).ConfigureAwait(false);
        // Ten lamps that did it are one sentence; what went wrong is always said.
        return done.Length > 4 && done.All(d => d.Ok) && order.Verb is not "state" ? (true, $"Done: all {done.Length} of them.") : (done.All(d => d.Ok), string.Join(" ", (done.Length > 4 ? done.Where(d => !d.Ok || order.Verb == "state") : done).Select(d => d.Say).Where(w => w.Length > 0)));
    }

    /// <summary>What it needs to be able to do for this.</summary>
    public static bool Able(HomeDevice d, string verb) => d.Can.Count == 0 && d.Kind != "hub" || verb switch
    {
        "state" => true, "level" or "brighter" or "dimmer" => d.Can.Contains("level"), "color" => d.Can.Contains("color"), "warmth" or "warmer" or "cooler" => d.Can.Contains("warmth"),
        "volume" or "louder" or "quieter" or "mute" or "unmute" => d.Can.Contains("volume"), "play" or "pause" or "next" => d.Can.Contains("media"), "on" or "off" => d.Can.Contains("on") || d.Can.Contains("media"), _ => false,
    };

    private async Task<(bool Ok, string Say)> OneAsync(HomeDevice d, HomeOrder order, CancellationToken ct)
    {
        if (order.Verb == "state")
        {
            var s = await StateAsync(d, ct).ConfigureAwait(false);
            if (s.Problem is { } p) return (false, $"{d.Name}: {p}.");
            var is_ = d.Kind == "hub" ? "connected" : s.On == true ? d.Kind == "speaker" ? "playing" : $"on{(s.Level is { } l ? $" at {l} percent" : "")}" : s.On == false ? d.Kind == "speaker" ? "not playing" : "off" : "not telling me";
            return (true, $"{d.Name} is {is_}{(s.Volume is { } v ? $", volume {v} percent" : "")}{(s.Watts is { } w ? $", using {w:0.#} watts" : "")}.");
        }
        if (Refused(d) is { } no) return (false, no);
        // A speaker has no switch: "off" ends the music, "on" goes on with it.
        if (d.Can.Count > 0 && !d.Can.Contains("on") && order.Verb is "on" or "off") order = order with { Verb = order.Verb == "on" ? "play" : "pause" };
        return drivers.FirstOrDefault(x => x.Name == d.Driver) is { } driver ? await driver.DoAsync(d, order, ct).ConfigureAwait(false) : (false, $"I don't know how to talk to {d.Name} yet.");
    }

    /// <summary>Asked now, for six seconds at most.</summary>
    public async Task<HomeState> StateAsync(HomeDevice d, CancellationToken ct)
    {
        if (!d.Enabled) return new(null, Problem: "it's turned off in home.json");
        if (drivers.FirstOrDefault(x => x.Name == d.Driver) is not { } driver) return new(null, Problem: "I don't know how to talk to it yet");
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(TimeSpan.FromSeconds(6));
        try { return await driver.StateAsync(d, within.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException or JsonException or InvalidOperationException or FormatException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return new(null, Problem: "it doesn't answer"); }
    }

    [GeneratedRegex(@"^(?:please |can you |could you )*(?:(?:turn|switch) (?:(?<on>on)|(?<off>off)) (?<thing>(?:all )?(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?|tv|television|speakers?|a ?c|air condition(?:er|ing)|heat(?:er|ing)|plug))|(?:turn|switch) (?<thing>(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?|tv|television|speakers?|a ?c|air condition(?:er|ing)|heat(?:er|ing)|plug)) (?:(?<on>on)|(?<off>off))|(?:dim|set|brighten) (?<thing>(?:the |my )?(?:\w+ ){0,2}(?:lights?|lamps?)) to (?<level>\d{1,3})\s*(?:%|percent)?)(?: please)?$")]
    private static partial Regex Order();
}
