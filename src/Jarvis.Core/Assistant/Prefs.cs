using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Assistant;

/// <summary>How he wants to be told things, what goes in his briefings, and his time zone.</summary>
public sealed class Prefs
{
    public string QuietFrom { get; set; } = "23:00";
    public string QuietTo { get; set; } = "07:00";
    /// <summary>He set the quiet hours himself: then the watch on his servers keeps to them too (critical ones still come).</summary>
    public bool QuietChosen { get; set; }
    /// <summary>What he's told by himself. Nudges come back every day, so they're off until he turns them on.</summary>
    public Dictionary<string, bool> On { get; set; } = [];
    /// <summary>Most notifications a day that he didn't ask for; urgent ones don't count.</summary>
    public int MostPerDay { get; set; } = 6;
    public string TimeZone { get; set; } = "";
    /// <summary>morning, evening, weekly → what's in it. Left out: the standard.</summary>
    public Dictionary<string, List<string>> Briefings { get; set; } = [];
    /// <summary>Incidents he doesn't want to hear about again unless they get critical (device/kind/subject).</summary>
    public List<string> Hushed { get; set; } = [];

    /// <summary>Groups of notices that are only kept in the app, not sent: servers, email, …</summary>
    public List<string> InAppOnly { get; set; } = [];

    public const string Deadlines = "deadlines", HeadsUp = "heads-ups", Unusual = "unusual usage", Failures = "repeated failures", Nudges = "task nudges", Mail = "important email", Moved = "changed deadlines", Meetings = "calendar reminders";
    public static readonly IReadOnlyDictionary<string, (bool Standard, string What)> Kinds = new Dictionary<string, (bool, string)>
    {
        [Deadlines] = (true, "a task or assignment is almost due, or has just become overdue"),
        [HeadsUp] = (true, "an important reminder is an hour away"),
        [Unusual] = (true, "a server uses far more than it normally does"),
        [Failures] = (true, "the same thing keeps failing"),
        [Mail] = (true, "an important new email came in"),
        [Moved] = (true, "Canvas moved a deadline"),
        [Meetings] = (true, "something on a calendar starts in 15 minutes"),
        [Nudges] = (false, "every evening, the overdue and high priority tasks that are still open"),
    };
    public bool Wants(string kind) => On.TryGetValue(kind, out var on) ? on : Kinds[kind].Standard;

    public bool Quiet(DateTime now) => TimeOnly.TryParse(QuietFrom, CultureInfo.InvariantCulture, out var from) && TimeOnly.TryParse(QuietTo, CultureInfo.InvariantCulture, out var to) && from != to && TimeOnly.FromDateTime(now).IsBetween(from, to);

    public static readonly IReadOnlyList<string> Sections = ["weather", "calendar", "reminders", "tasks", "assignments", "prayer times", "servers", "email", "news", "suggestions"];
    public IReadOnlyList<string> For(string brief) => Briefings.TryGetValue(brief, out var mine) ? mine : brief == "weekly" ? Sections.Where(s => s != "prayer times").ToList() : brief == "evening" ? Sections.Where(s => s is not ("news" or "email")).ToList() : Sections;
}

/// <summary>data/preferences.json. Safe from any thread.</summary>
public sealed class PrefsBook
{
    private readonly string? _file;
    private readonly Lock _lock = new();
    private Prefs _now;

    public PrefsBook(string? file = null)
    {
        _file = file;
        _now = Stored.Read<Prefs>(file) ?? new();
    }

    public event Action? Changed;
    public Prefs Now { get { lock (_lock) return _now; } }

    /// <summary>A changed copy takes the old one's place, so whoever is reading keeps a whole one.</summary>
    public void Edit(Action<Prefs> change)
    {
        lock (_lock)
        {
            var next = JsonSerializer.Deserialize<Prefs>(JsonSerializer.Serialize(_now))!;
            change(next);
            Stored.Write(_file, next);
            _now = next;
        }
        Changed?.Invoke();
    }
}

/// <summary>His files: written beside and moved into place; one that can't be read is put aside, never written over.</summary>
public static class Stored
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new WallClock() } };

    /// <summary>Times as his clock shows them, without an offset: after a move to another time zone 8 o'clock is still 8 o'clock.</summary>
    private sealed class WallClock : System.Text.Json.Serialization.JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.DateTime : throw new JsonException("not a time");
        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
    }

    public static T? Read<T>(string? file) where T : class
    {
        if (file is null || !File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            try { File.Copy(file, file + ".unreadable", overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    public static void Write<T>(string? file, T what)
    {
        if (file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(what, Json));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(file + ".tmp", file, overwrite: true);
    }
}

/// <summary>
/// "Quiet hours from 11 pm to 7 am", "turn on task nudges", "what are my notification settings?", "add prayer times to my morning briefing",
/// "set my time zone to Oregon". By rule.
/// </summary>
/// <param name="setZone">Moves JARVIS's clock; false when this machine doesn't know the zone.</param>
public sealed partial class PrefsTalk(PrefsBook prefs, Func<string, bool> setZone)
{
    private static readonly AgendaReply Only = new("Only the owner can change that. Ask me from your phone, or record your voice with jarvis enroll.", false);

    public AgendaReply? Handle(string request, bool his, DateTime now)
    {
        var t = Words.Plain(request);

        if (Zone().Match(t) is { Success: true } z)
        {
            if (!z.Groups["x"].Success) return new($"I go by {ZoneName(TimeZoneInfo.Local.Id)} time. It's {TimeWords.Clock(now)} there.");
            if (!his) return Only;
            if (ZoneFor(z.Groups["x"].Value) is not { } id || !setZone(id)) return new($"I don't know the time zone \"{z.Groups["x"].Value}\". Say a big city in it, like Los Angeles or Kuwait.", false);
            prefs.Edit(p => p.TimeZone = id);
            return new($"I go by {ZoneName(id)} time from now on. It's {TimeWords.Clock(DateTime.Now)} there. What's set for 8 o'clock stays at 8 o'clock.");
        }

        if (QuietWords().IsMatch(t))
        {
            if (Asking().IsMatch(t)) return new(QuietSay(prefs.Now));
            if (!his) return Only;
            if (Regex.IsMatch(t, @"\b(?:no|turn off|disable|remove|stop|cancel)\b")) { prefs.Edit(p => (p.QuietFrom, p.QuietTo, p.QuietChosen) = ("00:00", "00:00", true)); return new("No more quiet hours: I may notify you at any time."); }
            var m = Regex.Match(t, @"\b(?:from |between |to )?(?<a>\d{1,2}(?::\d\d)?(?: ?[ap]m)?|midnight|noon) (?:to|until|till|and) (?<b>\d{1,2}(?::\d\d)?(?: ?[ap]m)?|midnight|noon)\b");
            if (!m.Success || Clock(m.Groups["a"].Value, evening: true) is not { } a || Clock(m.Groups["b"].Value, evening: false) is not { } b) return new("From when to when? Say, for example: quiet hours from 11 pm to 7 am.", false);
            prefs.Edit(p => (p.QuietFrom, p.QuietTo, p.QuietChosen) = (a.ToString("HH:mm", CultureInfo.InvariantCulture), b.ToString("HH:mm", CultureInfo.InvariantCulture), true));
            return new($"{QuietSay(prefs.Now)} What waits comes afterwards.");
        }

        if (Settings().IsMatch(t)) return new(Say());
        if (Most().Match(t) is { Success: true } most)
        {
            if (!his) return Only;
            var n = (int)TimeWords.Number(most.Groups["n"].Value);
            if (n is < 1 or > 50) return new("Say a number from 1 to 50.", false);
            prefs.Edit(p => p.MostPerDay = n);
            return new($"At most {n} notification{(n == 1 ? "" : "s")} a day by myself. Urgent ones and what you set up yourself don't count.");
        }
        if (Switch().Match(t) is { Success: true } s && KindIn(s.Groups["x"].Value) is { } kind)
        {
            if (!his) return Only;
            var on = Regex.IsMatch(s.Groups["v"].Value, @"^(?:turn on|switch on|enable|start|resume|i want|send me|give me)$") && !s.Groups["off"].Success;
            prefs.Edit(p => p.On[kind] = on);
            return new(on ? kind == Prefs.Nudges ? "On: at 6 every evening I'll name the overdue and high priority tasks that are still open. Say \"turn off task nudges\" to end it." : $"On: I'll tell you when {Prefs.Kinds[kind].What}." : $"Off: no more notifications about {kind}.");
        }
        return Briefs(t, his);
    }

    private AgendaReply? Briefs(string t, bool his)
    {
        if (Content().Match(t) is not { Success: true } c) return null;
        var kinds = c.Groups["k"].Success && c.Groups["k"].Value is "morning" or "evening" or "weekly" ? [c.Groups["k"].Value] : c.Groups["k"].Value == "daily" || c.Groups["s"].Success || !c.Groups["k"].Success ? new[] { "morning", "evening", "weekly" } : ["evening"];
        var named = c.Groups["what"].Success ? SectionsIn(c.Groups["what"].Value) : [];
        if (c.Groups["ask"].Success) return new($"Your {kinds[0]} briefing has {List(prefs.Now.For(kinds[0]))}. You can add or remove: {string.Join(", ", Prefs.Sections)}.");
        if (named.Count == 0) return null;
        if (!his) return Only;
        var verb = c.Groups["v"].Value;
        prefs.Edit(p =>
        {
            foreach (var k in kinds)
            {
                var have = p.For(k);
                p.Briefings[k] = verb == "only" ? named : Regex.IsMatch(verb, "^(?:add|include|put)$") ? Prefs.Sections.Where(s => have.Contains(s) || named.Contains(s)).ToList() : have.Except(named).ToList();
            }
        });
        return new($"Your {(kinds.Length == 1 ? $"{kinds[0]} briefing has" : "briefings now have")} {List(prefs.Now.For(kinds[0]))}{(kinds.Length == 1 ? " now" : "")}.");
    }

    private static string List(IReadOnlyList<string> s) => s.Count == 0 ? "only the greeting" : s.Count == 1 ? s[0] : $"{string.Join(", ", s.Take(s.Count - 1))} and {s[^1]}";

    private static List<string> SectionsIn(string t) => Prefs.Sections.Where(s => Regex.IsMatch(t, s switch
    {
        "weather" => @"\bweather|forecast\b", "calendar" => @"\bcalendar|events?|meetings?\b", "reminders" => @"\breminders?|agenda\b", "tasks" => @"\btasks?|to ?dos?\b", "assignments" => @"\bassignments?|homework|canvas|university\b",
        "prayer times" => @"\bprayers?\b", "servers" => @"\bservers?|health\b", "email" => @"\be ?mails?|inbox|gmail\b", "news" => @"\bnews|headlines\b", _ => @"\bsuggestions?|advice|maintenance\b",
    })).ToList();

    private static string? KindIn(string x) =>
        Regex.IsMatch(x, @"\b(?:nudges?|nagging)\b") || Regex.IsMatch(x, @"\b(?:daily|evening) (?:task )?(?:reminders?|follow ?ups?)\b.*\btasks?\b|\btask reminders?\b") ? Prefs.Nudges : Regex.IsMatch(x, @"\b(?:deadlines?|overdue|due date)\b") ? Prefs.Deadlines : Regex.IsMatch(x, @"\bheads ?ups?\b|\b(?:early|advance) (?:reminders?|warnings?|notice)\b") ? Prefs.HeadsUp
        : Regex.IsMatch(x, @"\bunusual\b|\babnormal\b|\banomal") ? Prefs.Unusual : Regex.IsMatch(x, @"\b(?:repeated|recurring|repeating) (?:failures?|problems?|errors?)\b|\bfailure (?:alerts?|notifications?)\b") ? Prefs.Failures : null;

    private static string QuietSay(Prefs p) => p.QuietFrom == p.QuietTo ? "There are no quiet hours." : $"Quiet hours are from {Pretty(p.QuietFrom)} to {Pretty(p.QuietTo)}: then only urgent things reach your phone.";
    private static string Pretty(string s) => TimeOnly.TryParse(s, CultureInfo.InvariantCulture, out var t) ? TimeWords.Clock(DateTime.Today + t.ToTimeSpan()) : s;

    public string Say()
    {
        var p = prefs.Now;
        string Of(bool on) => string.Join("; ", Prefs.Kinds.Where(k => p.Wants(k.Key) == on).Select(k => on ? $"{k.Key}, when {k.Value.What}" : k.Key));
        return $"On: {Of(true)}. Off: {(Of(false) is { Length: > 0 } off ? off : "nothing")}. {QuietSay(p)} At most {p.MostPerDay} a day by myself.{(p.Hushed.Count > 0 ? $" You've silenced {p.Hushed.Count} server alert{(p.Hushed.Count == 1 ? "" : "s")}." : "")}";
    }

    private static TimeOnly? Clock(string s, bool evening)
    {
        if (s == "midnight") return new(0, 0);
        if (s == "noon") return new(12, 0);
        if (Regex.Match(s, @"^(\d{1,2})(?::(\d\d))? ?([ap]m)?$") is not { Success: true } m) return null;
        var h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (h > 23 || min > 59) return null;
        if (m.Groups[3].Success) { if (h is 0 or > 12) return null; h = h % 12 + (m.Groups[3].Value == "pm" ? 12 : 0); }
        else if (evening && h is >= 6 and < 12) h += 12; // "from 11 to 7" is the night
        else if (evening && h == 12) h = 0;
        return new(h, min);
    }

    private static readonly Dictionary<string, string> Places = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kuwait"] = "Asia/Kuwait", ["kuwait city"] = "Asia/Kuwait", ["oregon"] = "America/Los_Angeles", ["corvallis"] = "America/Los_Angeles", ["portland"] = "America/Los_Angeles", ["california"] = "America/Los_Angeles", ["seattle"] = "America/Los_Angeles", ["pacific"] = "America/Los_Angeles", ["pst"] = "America/Los_Angeles", ["pdt"] = "America/Los_Angeles",
        ["mountain"] = "America/Denver", ["central"] = "America/Chicago", ["texas"] = "America/Chicago", ["eastern"] = "America/New_York", ["est"] = "America/New_York", ["washington"] = "America/New_York", ["boston"] = "America/New_York", ["saudi"] = "Asia/Riyadh", ["saudi arabia"] = "Asia/Riyadh", ["mecca"] = "Asia/Riyadh", ["jeddah"] = "Asia/Riyadh", ["abu dhabi"] = "Asia/Dubai", ["doha"] = "Asia/Qatar", ["uk"] = "Europe/London", ["england"] = "Europe/London", ["utc"] = "Etc/UTC", ["gmt"] = "Etc/UTC", ["japan"] = "Asia/Tokyo", ["turkey"] = "Europe/Istanbul", ["egypt"] = "Africa/Cairo",
    };

    public static string? ZoneFor(string said)
    {
        var x = Regex.Replace(said.Trim(), @"^the |\b(?:standard|daylight)\b|\b(?:time ?zone|time)\b", "", RegexOptions.IgnoreCase).Trim();
        x = Regex.Replace(x, @"\s+", " ");
        if (Places.TryGetValue(x, out var id)) return id;
        return TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id).FirstOrDefault(z => z.Contains('/') && (z.Equals(x, StringComparison.OrdinalIgnoreCase) || Regex.Replace(z.Replace('_', ' ').ToLowerInvariant(), @"[^\w\s]", " ") == x.ToLowerInvariant() || z[(z.LastIndexOf('/') + 1)..].Replace('_', ' ').Equals(x, StringComparison.OrdinalIgnoreCase)));
    }
    public static string ZoneName(string id) => id[(id.LastIndexOf('/') + 1)..].Replace('_', ' ');

    [GeneratedRegex(@"^(?:(?:set|change|switch|update|move) (?:my |the |your )?time ?zone (?:to |is )?(?<x>.+)|my time ?zone is (?:now )?(?<x>.+)|what(?:'s| is) (?:my|your|the) time ?zone|what time ?zone (?:are you|am i) (?:in|on|using))$")]
    private static partial Regex Zone();
    [GeneratedRegex(@"\b(?:quiet hours|do not disturb|don't (?:disturb|notify|bother) me (?:between|from))\b")]
    private static partial Regex QuietWords();
    [GeneratedRegex(@"^(?:what|when|which|do|are|is|show|tell)\b")]
    private static partial Regex Asking();
    [GeneratedRegex(@"^(?:what are|what's|show me|tell me|list|show)\s+(?:my |the |your )?(?:notifications?|alerts?) (?:settings?|preferences?)$|^(?:my )?notification (?:settings|preferences)$|^what (?:do|will|can) you (?:notify|tell|alert) me about$")]
    private static partial Regex Settings();
    [GeneratedRegex(@"^(?:(?:send me |give me |notify me )?(?:at most|no more than|a maximum of|max(?:imum)?) (?<n>\w+) (?:notifications?|alerts?|times) (?:a|per) day)$")]
    private static partial Regex Most();
    [GeneratedRegex(@"^(?<v>turn on|switch on|enable|start|resume|i want|send me|give me|turn off|switch off|disable|stop|no more|pause|don't send me|stop sending me)\s+(?:the |my |any )?(?<x>.+?)(?: (?<off>off)| on| please| again)?$")]
    private static partial Regex Switch();
    [GeneratedRegex(@"^(?:(?<v>add|include|put|remove|drop|leave out|take|exclude|skip|don't include) (?:the |my )?(?<what>.+?) (?:to|in|into|from|out of|on) (?:my |the |all )?(?:my )?(?:(?<k>morning|evening|night|weekly|daily) )?brief(?:ing)?(?<s>s)?|(?<v>only) (?:have |include |put |give me |tell me )?(?<what>.+?) in (?:my |the )?(?:(?<k>morning|evening|night|weekly|daily) )?brief(?:ing)?(?<s>s)?|(?:my |the )(?:(?<k>morning|evening|night|weekly|daily) )?brief(?:ing)?(?<s>s)? should (?<v>only) (?:have|include|contain|be) (?<what>.+)|(?<ask>what's|what is|what does) (?:in )?(?:my |the )(?:(?<k>morning|evening|night|weekly|daily) )?brief(?:ing)?(?: (?:include|have|contain))?)$")]
    private static partial Regex Content();
}

/// <summary>What he said, ready for a rule: small letters, one space, no closing marks, no "please".</summary>
public static partial class Words
{
    public static string Plain(string request) => Same(request).ToLowerInvariant();

    /// <summary>The same, in his own capitals.</summary>
    public static string Same(string request)
    {
        var t = Regex.Replace(ListenGate.StripName(request).Replace('’', '\''), @"\s+", " ").Trim().TrimEnd('.', '!', '?').Trim();
        for (var before = ""; before != t;) { before = t; t = Polite().Replace(t, "").Trim(); }
        return t;
    }

    [GeneratedRegex(@"^(?:please|can you|could you|would you|will you|i want you to|i need you to|i'd like you to|hey|ok|okay|also|and)[\s,]+|[\s,]+please$", RegexOptions.IgnoreCase)]
    private static partial Regex Polite();
}
