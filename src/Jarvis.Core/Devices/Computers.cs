using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Devices;

/// <summary>A computer JARVIS works on through its agent. This server itself isn't in the book; it's always there.</summary>
/// <param name="Id">"server1", "pc", "laptop": in the API, on the TV's inputs and in file names.</param>
public sealed record Computer(string Id, string Name, string Platform = "")
{
    /// <summary>What else he may call it: how the watched machine it turned out to be is named ("Server One", "production server").</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];
    /// <summary>Ids it had before. Whoever still uses one means this computer.</summary>
    public IReadOnlyList<string> Was { get; init; } = [];
    /// <summary>Websites or other work runs on it that mustn't stop: more is asked first, and some things are refused (<see cref="AgentGuard"/>).</summary>
    public bool Production { get; init; }
    /// <summary>The pairing of the agent on its desktop, and of the one that runs before anybody signs in (Windows).</summary>
    public string Desk { get; init; } = "";
    public string System { get; init; } = "";
    /// <summary>To wake it: its network card and its home network's broadcast address, as the agent reported them.</summary>
    public string Mac { get; init; } = "";
    public string Broadcast { get; init; } = "";
    /// <summary>Where its agent called from last: how a machine found on Tailscale is known to be this one.</summary>
    public string At { get; init; } = "";
    public DateTime Added { get; init; }
    public DateTime? Seen { get; init; }
}

/// <summary>data/computers.json: added by pairing, taken out by removing. No code knows them by name, except how he calls the first three.</summary>
public sealed class ComputerBook(string? file)
{
    public const string Home = "server2", Pc = "pc";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Lock _lock = new();
    private readonly List<Computer> _all = Load(file);

    private static List<Computer> Load(string? file)
    {
        try { return file is not null && File.Exists(file) ? JsonSerializer.Deserialize<List<Computer>>(File.ReadAllText(file), Options) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    public IReadOnlyList<Computer> All { get { lock (_lock) return [.. _all]; } }
    public Computer? Find(string id) { lock (_lock) return _all.FirstOrDefault(c => c.Id == id) ?? _all.FirstOrDefault(c => c.Was.Contains(id)); }
    /// <summary>The id it has now, for one it may have had before.</summary>
    public string Now(string id) => Find(id)?.Id ?? id;
    public Computer? Of(string device) { lock (_lock) return device.Length == 0 ? null : _all.FirstOrDefault(c => c.Desk == device || c.System == device); }

    public void Put(Computer c)
    {
        lock (_lock)
        {
            var i = _all.FindIndex(x => x.Id == c.Id);
            if (i < 0) _all.Add(c); else if (_all[i] == c) return; else _all[i] = c;
            Save();
        }
    }

    /// <summary>
    /// A computer is the machine it is, not the name typed at pairing: "Main Server", calling from where the watched "server1" is, is that one. Its pairing, name and rights
    /// stay; the watched machine's id and names are added. False: another pairing has that id already.
    /// </summary>
    public bool Identify(string id, string machine, IEnumerable<string> names)
    {
        lock (_lock)
        {
            var i = _all.FindIndex(x => x.Id == id);
            if (i < 0 || id != machine && _all.Exists(x => x.Id == machine)) return false;
            var c = _all[i];
            string[] also = [.. c.Aliases.Concat(names).Where(n => !n.Equals(c.Name, StringComparison.OrdinalIgnoreCase) && !_all.Exists(o => o.Id != id && ComputerTalk.Called(n, [o]) is not null)).Distinct(StringComparer.OrdinalIgnoreCase)];
            if (id == machine && also.SequenceEqual(c.Aliases)) return true;
            _all[i] = c with { Id = machine, Aliases = also, Was = id == machine ? c.Was : [.. c.Was.Append(id).Where(w => w != machine).Distinct()] };
            Save();
            return true;
        }
    }

    public bool Remove(string id) { lock (_lock) { var gone = _all.RemoveAll(c => c.Id == id) > 0; if (gone) Save(); return gone; } }

    /// <summary>What he may call it: letters, digits and spaces, and not what something else is called.</summary>
    public string? Refuse(string id, string name)
    {
        if (!Regex.IsMatch(name, @"^[\p{L}\p{N}][\p{L}\p{N} '-]{1,29}$")) return "Give it a name of 2 to 30 letters, digits and spaces.";
        if (ComputerTalk.Called(name, All.Where(c => c.Id != id)) is { } other) return $"{other.Name} is called that already.";
        return ComputerTalk.IsHome(name) ? "That's what this server is called." : null;
    }

    /// <summary>"Living room laptop" → "living-room-laptop". Server 1 and the main PC keep the ids the TV and the app know them by.</summary>
    public static string IdFor(string name) =>
        Regex.IsMatch(name, @"^server ?(?:one|1)$", RegexOptions.IgnoreCase) ? "server1" : Regex.IsMatch(name, @"^(?:my |the )?(?:main |gaming |windows )*pc$", RegexOptions.IgnoreCase) ? Pc
        : Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } s && s != Home ? s[..Math.Min(24, s.Length)] : "computer";

    private void Save()
    {
        if (file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_all, Options));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}

public enum PowerVerb { Wake, Restart, ShutDown, Sleep }

/// <summary>Which computer he names, and what's left of the order without its name.</summary>
public static partial class ComputerTalk
{
    private const string HomeNames = @"server (?:two|2|to|too)|jarvis(?:'s)?(?: (?:server|computer|desktop|screen))?|your (?:own )?(?:server|computer|desktop|screen)|this server";
    private static readonly string[] Numbers = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    private static string Pattern(Computer c)
    {
        var name = string.Join("|", c.Aliases.Prepend(c.Name).Select(Spoken));
        return c.Id switch
        {
            "server1" => $"{name}|server (?:one|1|won)", ComputerBook.Pc => $"{name}|(?:(?:main|gaming|windows|desktop) )*pc|(?:main|gaming|windows) (?:computer|machine|desktop)", _ => name,
        };
    }

    private static string Spoken(string called) => string.Join(" ", called.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
            w.Length == 1 && char.IsDigit(w[0]) ? $"(?:{w}|{Numbers[w[0] - '0']})" : Array.IndexOf(Numbers, w) is >= 0 and var n ? $"(?:{w}|{n})" : Regex.Escape(w)));

    /// <summary>The same words with the computer called as the watching knows it: "how full is Main Server's disk" → "… Server One's disk". Null: he names none of these.</summary>
    public static string? CalledAs(string request, Computer c, string watched)
    {
        var said = Regex.Replace(request, $@"\b{Any(c)}\b", watched, RegexOptions.IgnoreCase);
        return said == request ? null : said;
    }

    private static string Any(Computer c) => $"(?:(?:the|my) )?(?:{Pattern(c)})";
    private const string HomeAny = $"(?:{HomeNames})";
    private static string Plain(string s) => Regex.Replace(s.Trim().Replace('’', '\''), @"\s+", " ").TrimEnd('.', '!', '?').Trim();

    public static bool IsHome(string name) => Regex.IsMatch(Plain(name), $"^{HomeAny}$", RegexOptions.IgnoreCase);
    public static Computer? Called(string name, IEnumerable<Computer> all) => all.FirstOrDefault(c => Regex.IsMatch(Plain(name), $"^{Any(c)}$", RegexOptions.IgnoreCase));

    /// <summary>"Open YouTube on Server 1" → server1, "Open YouTube". Null: he names none. An id of a computer that isn't in the book means he named one that isn't connected yet.</summary>
    public static (string Id, string Order)? Named(string request, IReadOnlyList<Computer> all)
    {
        var s = Plain(request);
        IEnumerable<(string Id, string Name)> names = all.Select(c => (c.Id, Any(c))).Append((ComputerBook.Home, HomeAny));
        foreach (var known in new[] { new Computer("server1", "Server 1"), new Computer(ComputerBook.Pc, "main PC") })
            if (all.All(c => c.Id != known.Id)) names = names.Append((known.Id, Any(known)));
        foreach (var (id, name) in names)
        {
            // "What's on Server 1's screen?" is about the screen, not about something called "what's".
            if (Regex.Match(s, $@"^(?<x>(?:(?:please|can you|could you|tell me|describe|read|analy[sz]e|look at|explain)[ ,]+)*(?:what(?:'s| is| do you see| can you see| am i doing| do i have open)?(?: (?:open|there|showing|shown|happening))?)?) ?(?:on )?{name}(?:'?s)? (?:screen|desktop)(?: (?:right )?now)?$", RegexOptions.IgnoreCase) is { Success: true } look && look.Groups["x"].Length > 0)
                return (id, look.Groups["x"].Value.Contains("open", StringComparison.OrdinalIgnoreCase) ? "what's open" : "what's on my screen");
            // "On Server 1, open …"; "open … on Server 1"; "open the terminal on Server 1 on the right".
            if (Regex.Match(s, $@"^(?:(?:please|now|then|and|ok|okay),? )*(?:on|over on|using) {name}(?:'s (?:desktop|screen))?,? (?<x>.{{3,}})$", RegexOptions.IgnoreCase) is { Success: true } first) return (id, first.Groups["x"].Value);
            if (Regex.Match(s, $@"^(?<x>.{{3,}}?),? (?:(?:over )?(?:on|onto)) {name}(?:'s (?:desktop|screen))?(?:,? (?<y>.+))?$", RegexOptions.IgnoreCase) is { Success: true } last)
                return Regex.IsMatch(last.Groups["y"].Value, "^(?:please|now|too|as well|again|instead|for me)$", RegexOptions.IgnoreCase) ? (id, last.Groups["x"].Value) : (id, $"{last.Groups["x"].Value} {last.Groups["y"].Value}".Trim());
        }
        return null;
    }

    /// <summary>"Restart Server 1", "turn on my main PC", "put the laptop to sleep". Containers, services and the TV are something else.</summary>
    public static (string Id, PowerVerb Verb)? Power(string request, IReadOnlyList<Computer> all)
    {
        var s = Regex.Replace(Plain(request), @"^(?:(?:hey|please|jarvis|can you|could you|would you|will you|now|ok|okay)[, ]+)+|,? (?:please|now|for me|again)$", "", RegexOptions.IgnoreCase);
        foreach (var c in all)
        {
            var n = Any(c);
            bool Is(string pattern) => Regex.IsMatch(s, $"^(?:{pattern})$", RegexOptions.IgnoreCase);
            if (Is($"(?:turn|switch|power) on {n}|(?:turn|switch|power|wake) {n} (?:on|up)|(?:wake|start|boot)(?: up)? {n}")) return (c.Id, PowerVerb.Wake);
            if (Is($"(?:restart|reboot) {n}")) return (c.Id, PowerVerb.Restart);
            if (Is($"(?:shut down|turn off|switch off|power off|shutdown) {n}|(?:shut|turn|switch|power) {n} (?:down|off)")) return (c.Id, PowerVerb.ShutDown);
            if (Is($"(?:put|send) {n} to sleep|suspend {n}")) return (c.Id, PowerVerb.Sleep);
        }
        return null;
    }

    /// <summary>"Update the agent on Server 1", "update my laptop's agent".</summary>
    public static string? Update(string request, IReadOnlyList<Computer> all)
    {
        var s = Regex.Replace(Plain(request), @"^(?:(?:hey|please|jarvis|can you|could you)[, ]+)+|,? (?:please|now)$", "", RegexOptions.IgnoreCase);
        return all.FirstOrDefault(c => Regex.IsMatch(s, $"^(?:update|upgrade) (?:(?:the |your )?(?:jarvis )?agent (?:on|of) {Any(c)}|{Any(c)}(?:'?s)? (?:jarvis )?agent)$", RegexOptions.IgnoreCase))?.Id;
    }

    /// <summary>"How is my PC doing?", "is the laptop on?".</summary>
    public static string? Health(string request, IEnumerable<Computer> all)
    {
        var s = Regex.Replace(Plain(request), @"^(?:(?:hey|please|jarvis|can you tell me)[, ]+)+", "", RegexOptions.IgnoreCase);
        foreach (var c in all)
            if (Any(c) is var n && Regex.IsMatch(s, $"^(?:how(?:'s| is) {n}(?: (?:doing|running))?|(?:check|status of) {n}|{n}(?:'s)? (?:status|health)|is {n} (?:on|up|online|running|connected|off|awake)|what(?:'s| is) (?:using|eating) .* on {n})$", RegexOptions.IgnoreCase)) return c.Id;
        return null;
    }

    /// <summary>"Show me Server 1's screen", "stream my PC's desktop": live, in his app. "" is the computer he's on ("show me the desktop live").</summary>
    public static string? Screen(string request, IReadOnlyList<Computer> all)
    {
        var s = Regex.Replace(Plain(request), @"^(?:(?:hey|please|jarvis|can you|could you|let me|i want to|now|ok|okay)[, ]+)+|,? (?:please|now|for me|on my (?:i?phone|app)|in the app)$", "", RegexOptions.IgnoreCase);
        const string show = "(?:show(?: me)?|stream|see|watch|view|open|give me)", what = "(?:live )?(?:screen|desktop|display)", live = "(?: live(?: stream| view| feed)?| stream)";
        foreach (var (id, n) in all.Select(c => (c.Id, Any(c))).Append((ComputerBook.Home, HomeAny)))
            if (Regex.IsMatch(s, $"^{show} (?:the )?(?:{n}'?s? {what}|(?:live )?{what} (?:of|on|from) {n}){live}?$", RegexOptions.IgnoreCase)) return id;
        if (Regex.IsMatch(s, $"^{show} your (?:live )?(?:screen|desktop|display){live}?$", RegexOptions.IgnoreCase)) return ComputerBook.Home;
        return Regex.IsMatch(s, $"^{show} (?:me )?(?:the |my |its )?(?:live (?:screen|desktop)|(?:screen|desktop){live})$", RegexOptions.IgnoreCase) ? "" : null;
    }
}

/// <summary>
/// The computer that's meant when he names none: the one he named in the last minutes ("open YouTube on Server 1" … "move it to the left"), else the one he chose.
/// Choosing another one ends it.
/// </summary>
public sealed class ComputerFocus
{
    public static readonly TimeSpan Lasts = TimeSpan.FromMinutes(10);
    private (string Id, string Chosen, DateTime At)? _named;

    public void Name(string id, string chosen, DateTime now) => _named = (id, chosen, now);
    public string For(string chosen, DateTime now) => _named is { } n && n.Chosen == chosen && now - n.At < Lasts ? n.Id : chosen;
    public void Clear() => _named = null;
    /// <summary>He went on with it: it stays the one meant.</summary>
    public void Used(string id, DateTime now) { if (_named is { } n && n.Id == id) _named = n with { At = now }; }
}
