using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Home;

/// <summary>
/// What he says about the things in his house, by the names and rooms he gave them: whatever is registered is understood, no name is written down in here.
/// </summary>
public static partial class HomeTalk
{
    /// <summary>A device's own name can be anything a stranger typed. Letters, digits and spaces of it are kept: it's said aloud, compared, and read by the model.</summary>
    public static string Clean(string name, string kind = "")
    {
        var s = Regex.Replace(Regex.Replace(name, @"[^\p{L}\p{N} ]+", " "), @"\s+", " ").Trim();
        if (s.Length > 40) s = s[..40].Trim();
        return s.Length >= 2 ? s : kind.Length > 0 ? char.ToUpperInvariant(kind[0]) + kind[1..] : "Device";
    }

    public static bool GoodName(string name) => Regex.IsMatch(name, @"^[\p{L}\p{N}][\p{L}\p{N} '-]{1,39}$");

    public static string Plain(string s)
    {
        s = Regex.Replace(Regex.Replace(ListenGate.StripName(s).ToLowerInvariant().Replace('’', '\''), @"[^\w\s%']", " "), @"\s+", " ").Trim();
        return Regex.Replace(s, "^(?:(?:please|can you|could you|would you|will you|hey|ok|okay|now|just) )+|(?: (?:please|now|for me|right now|again))+$", "");
    }

    private static string Words(string name) => string.Join(" ", Plain(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));

    /// <summary>The names in the sentence give way to a mark, so the orders below are the same for every name.</summary>
    private static (string Said, List<HomeDevice> Which) Marked(string s, IReadOnlyList<HomeDevice> all)
    {
        var which = new List<HomeDevice>();
        void Swap(string pattern, IEnumerable<HomeDevice> these)
        {
            var some = these.ToList();
            if (some.Count == 0) return;
            s = Regex.Replace(s, $@"(?<![\w'])(?:(?:all|both|every)(?: of)? |the |my )*(?:{pattern})(?![\w'])", _ => { which.AddRange(some.Except(which)); return "@"; });
        }
        foreach (var room in all.Select(d => d.Room).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(r => r.Length))
        {
            var (r, here) = (Words(room), all.Where(d => d.Room.Equals(room, StringComparison.OrdinalIgnoreCase)).ToList());
            if (r.Length == 0) continue;
            foreach (var (kind, noun) in Nouns) Swap($"{r} {noun}|{noun} (?:in|of) (?:the |my )?{r}", here.Where(d => d.Kind == kind));
            Swap($"(?:everything|all (?:the )?(?:devices|things)|(?:devices|things)) (?:in|of) (?:the |my )?{r}", here.Where(d => d.Kind is "light" or "plug" or "speaker"));
        }
        foreach (var (name, device) in all.SelectMany(d => d.Aliases.Prepend(d.Name).Select(n => (Words(n), d))).Where(x => x.Item1.Length > 1).OrderByDescending(x => x.Item1.Length))
            Swap($"{name}(?: (?:{Nouns.GetValueOrDefault(device.Kind, "device")}))?", [device]);
        return (s, which);
    }

    private static readonly Dictionary<string, string> Nouns = new() { ["light"] = "(?:lights?|lamps?)", ["plug"] = "(?:plugs?|switch(?:es)?|outlets?)", ["speaker"] = "speakers?" };

    /// <summary>An order for something registered. Null: he names none, or it isn't something these can do.</summary>
    public static (IReadOnlyList<HomeDevice> Which, HomeOrder Order)? Parse(string request, IReadOnlyList<HomeDevice> all)
    {
        if (all.Count == 0) return null;
        var (s, which) = Marked(Plain(request), all);
        if (which.Count == 0) return null;
        const string x = "@(?:(?: and|,|) @)*";
        Match m;
        bool Is(string pattern) => (m = Regex.Match(s, $"^(?:{pattern})$")).Success;
        (IReadOnlyList<HomeDevice>, HomeOrder) Order(string verb, int level = 0, string value = "") => (which, new HomeOrder(which[0].Kind, request, verb, level, value));
        var speakers = which.All(d => d.Kind == "speaker");
        m = Match.Empty;
        if (Is($"(?:turn|switch|power|put) (?<v>on|off) {x}|(?:turn|switch|power|put) {x} (?<v>on|off)")) return Order(m.Groups["v"].Value);
        if (Is($"(?:set|turn|change|put) (?:the )?(?:volume|brightness|level) (?:of|on|for) {x} (?:up |down )?(?:to|at) (?<n>\\d{{1,3}}) ?(?:%|percent)?|(?:set|turn|change|put|dim|brighten|make) {x}(?:'s)?(?: (?:volume|brightness|level))? (?:up |down )?(?:to |at )?(?<n>\\d{{1,3}}) ?(?:%|percent)?"))
            return Order(speakers ? "volume" : "level", Math.Min(100, int.Parse(m.Groups["n"].Value)));
        if (Is($"(?:make|turn|set|change|switch) {x} (?:to )?(?<k>\\d{{4}}) ?(?:k|kelvin)")) return Order("warmth", Math.Clamp(int.Parse(m.Groups["k"].Value), 1500, 6500));
        if (Is($"(?:make|turn|set|change|switch) {x} (?:to )?(?<c>{HomeDevices.Tints})") && HomeDevices.Tint(m.Groups["c"].Value) is var (verb, level, value)) return Order(verb, level, value);
        if (Is($"(?:make|turn) {x} (?:a (?:bit|little) )?(?<h>brighter|dimmer|darker|warmer|cooler|colder|louder|quieter|up|down)(?: a (?:bit|little))?|turn (?<h>up|down) (?:the volume (?:of|on|in) )?{x}(?: a (?:bit|little))?|turn (?:the volume )?(?<h>up|down) (?:on|of) {x}|(?<h>dim|brighten) {x}(?: a (?:bit|little))?"))
            return Order(m.Groups["h"].Value switch { "warmer" => "warmer", "cooler" or "colder" => "cooler", "louder" => "louder", "quieter" => "quieter", "up" or "brighter" or "brighten" => speakers ? "louder" : "brighter", _ => speakers ? "quieter" : "dimmer" });
        if (Is($"(?<v>pause|stop|play|resume|continue|mute|unmute) (?:(?:the )?(?:music|song|it|playing) )?(?:on |in )?{x}")) return Order(m.Groups["v"].Value switch { "stop" or "pause" => speakers ? "pause" : "off", "mute" => "mute", "unmute" => "unmute", _ => "play" });
        if (Is($"(?:play )?(?:the )?(?:next|skip)(?: (?:song|track|one|this))?(?: (?:song|track))? (?:on|in) {x}")) return Order("next");
        if (Is($"(?:is|are) {x} (?:on|off|playing|working|online|connected)|(?:how|what)(?:'s| is| are) {x}(?: (?:set to|doing|using|playing|at|like))?|(?:check|status of|state of) {x}|how much (?:power|electricity) (?:is|does|are) {x} us(?:e|ing)|{x} status")) return Order("state");
        return null;
    }

    /// <summary>"What's in the office?", "which devices do I have?": the room, or "" for all of them.</summary>
    public static string? Asks(string request, IReadOnlyList<HomeDevice> all)
    {
        var s = Plain(request);
        if (Regex.IsMatch(s, "^(?:which|what) (?:smart )?(?:devices|things|lights|lamps|plugs|speakers) (?:do i have|are there|can you (?:control|switch)|are (?:connected|registered))(?: (?:in|at) (?:the |my )?(?:house|home))?$")) return "";
        return all.Select(d => d.Room).Where(r => r.Length > 0).Distinct().FirstOrDefault(r => Regex.IsMatch(s, $"^(?:what(?:'s| is| do i have)|(?:which|what) (?:devices|things) are) (?:there )?in (?:the |my )?{Words(r)}$"));
    }

    /// <summary>One of these cameras by the name he gave it: which, and whether he wants to watch it or to hear what's to be seen.</summary>
    public static (string Id, bool Live)? Camera(string request, IEnumerable<(string Id, string Name)> all)
    {
        var s = Plain(request);
        foreach (var (id, name) in all.OrderByDescending(c => c.Name.Length))
        {
            var c = $"(?:the |my )?{Regex.Replace(Words(name), " cam(?:era)?$", "")}(?:'s)?(?: (?:cam(?:era)?|live))*(?: (?:live|feed|stream|video))?";
            if (Regex.IsMatch(s, $"^(?:show(?: me)?|open|watch|stream|view|put on|let me see) {c}$")) return (id, true);
            if (Regex.IsMatch(s, $"^(?:(?:what|who)(?:'s| is| do you see| can you see| is there)?(?: (?:happening|there))? (?:on|at|in|through|from|by) {c}|look (?:at|through) {c}|check {c}|what does {c} (?:see|show)|is (?:anyone|anybody|someone|somebody|there anyone) (?:at|on|in|by) {c})(?: (?:now|right now))?$")) return (id, false);
        }
        return null;
    }
}
