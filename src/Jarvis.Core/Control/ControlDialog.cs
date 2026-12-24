using System.Text.RegularExpressions;
using Jarvis.Core.Chat;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;

namespace Jarvis.Core.Control;

/// <param name="Private">Holds lines of a log: shown to him, not written down.</param>
public sealed record ControlReply(string Say, bool Ok, bool Private = false);

/// <summary>
/// Looking into and changing what he approved on his machines, understood and carried out by rule: the model has no part in it.
/// Looking is immediate. A change is asked about first, with the exact machine and thing; only a yes that comes straight after, from
/// the same place, within a minute, does it, once. Then it's looked at again, and that's what he's told and what's remembered.
/// </summary>
public sealed partial class ControlDialog(DeviceRegistry registry, DeviceTalk talk, IRemoteHands hands, ActionMemory memory)
{
    public const string Kept = "Control";
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Topical = TimeSpan.FromMinutes(5), ListAge = TimeSpan.FromMinutes(2);

    private sealed record Asked(ControlVerb Verb, Device Device, ControlTarget Target, string Token, string From, DateTime Until, string Request, string UndoOf);
    private sealed record Choosing(ControlVerb Verb, IReadOnlyList<(Device Device, ControlTarget Target)> Among, string From, DateTime Until, int Last);
    private Asked? _asked;
    private Choosing? _choosing;
    private DateTime? _lapsed;
    private (Device Device, ControlTarget Target, DateTime At)? _topic;
    private readonly Dictionary<string, (ControlList List, DateTime At)> _lists = [];
    private readonly Dictionary<string, DateTime> _silentAt = [];

    /// <summary>Told when he had something stopped or started himself, so the watch doesn't report it as news.</summary>
    public Action<Device, ControlTarget, ControlVerb>? Changed { get; set; }

    private IReadOnlyList<Device> Reachable => registry.All.Where(d => d.Control is not null).ToList();

    /// <summary>Something else was talked about: "it" isn't the container any more.</summary>
    public void Elsewhere() => _topic = null;

    /// <summary>His answer to "Shall I restart…?" or "Which one?". Null: it wasn't one, and the question is gone.</summary>
    public async Task<ControlReply?> AnswerAsync(string request, string from, bool his, DateTime now, CancellationToken ct)
    {
        var (asked, choosing) = (_asked, _choosing);
        (_asked, _choosing) = (null, null); // whatever he says now, an old question never stays open
        if (asked is not null) _lapsed = now;
        if (asked is not null && asked.From == from && his)
        {
            if (No().IsMatch(request.Trim())) return new("Very well, I'll leave it.", true);
            if (Agrees(request, asked))
            {
                _lapsed = null;
                return now <= asked.Until ? await CarryOutAsync(asked, now, ct).ConfigureAwait(false) : new("That was a while ago, so I haven't done it. Ask me again.", false);
            }
        }
        if (choosing is not null && choosing.From == from && now <= choosing.Until)
        {
            if (No().IsMatch(request.Trim())) return new("Very well.", true);
            var words = Words(DeviceTalk.Plain(request), out var kind);
            var place = talk.Named(request);
            var left = choosing.Among.Where(x => (kind.Length == 0 || x.Target.Kind == kind) && (place.Count == 0 || place.Contains(x.Device))).ToList();
            if (Whole(DeviceTalk.Plain(request), left) is { Count: > 0 } exact) (left, words) = (exact, [exact[0].Target.Name]);
            else if (words.Count > 0) left = Best(words, left);
            if (left.Count == 1 && (words.Count > 0 || kind.Length > 0 || place.Count > 0)) return await OnAsync(choosing.Verb, left[0].Device, left[0].Target, request, from, his, choosing.Last, now, ct).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>A yes to a question that's gone: said to be that, so it's never taken for done. For when nothing else is waiting for one.</summary>
    public ControlReply? TooLate(string request, DateTime now)
    {
        if (_lapsed is not { } at || now - at > TimeSpan.FromMinutes(3) || Offers.Accept("Shall I do it?", request) is null) return null;
        _lapsed = null;
        return new("Nothing is waiting for your yes any more, so I haven't done anything. Say again what you'd like.", false);
    }

    /// <summary>"Yes", "go ahead", "yes, restart it", "yes, restart web on Server One"; not "yes, stop it" to a restart.</summary>
    private bool Agrees(string request, Asked a)
    {
        if (Offers.Accept("Shall I do it?", request) is not null) return true;
        if (YesAnd().Match(request.Trim()) is not { Success: true } m) return false;
        var t = DeviceTalk.Plain(request[m.Length..]);
        if (Change().Match(t) is not { Success: true } c || VerbOf(c.Groups["verb"].Value, a.Target.Kind) != a.Verb) return false;
        if (talk.Named(request) is { Count: > 0 } named && !named.SequenceEqual([a.Device])) return false;
        var words = Words(talk.Without(c.Groups["what"].Value), out var kind);
        return (kind.Length == 0 || kind == a.Target.Kind) && (words.Count == 0 || words is ["it"] or ["that"] || Whole(c.Groups["what"].Value, [(a.Device, a.Target)]).Count == 1 || Best(words, [(a.Device, a.Target)]).Count == 1);
    }

    /// <summary>A request to look at or change something approved. Null when it's about something else.</summary>
    public async Task<ControlReply?> HandleAsync(string request, string from, bool his, DateTime now, CancellationToken ct)
    {
        if (Reachable.Count == 0) return null;
        if (await BackOrAgainAsync(request, from, his, now, ct).ConfigureAwait(false) is { } back) return back;

        var t = DeviceTalk.Plain(request);
        var named = talk.Named(request);
        if (named.Count == 0 && There().IsMatch(t) && talk.LastOne(now) is { } last) named = [last];
        var rest = talk.Without(t);
        var place = named.FirstOrDefault();

        if (WhatCanYou().IsMatch(t)) return await TellListAsync(place, now, ct).ConfigureAwait(false);

        if (place is { Control: not null } && Machine().IsMatch(rest)) return new($"I don't restart or switch off {Name(place)} itself, only what you've approved on it.", false);

        var logs = Logs().IsMatch(t) && !LogInOut().IsMatch(t);
        var change = Change().Match(rest);
        var status = !logs && !change.Success && State().Match(rest) is { Success: true } s ? s : null;
        if (!logs && !change.Success && status is null) return null;
        var what = logs ? rest : change.Success ? change.Groups["what"].Value : status!.Groups["what"].Value;
        var words = Words(what, out var kind);
        var verb = logs ? ControlVerb.Logs : status is not null ? ControlVerb.Status : VerbOf(change.Groups["verb"].Value, kind);
        // "Close Firefox", "start the calculator" are for the desktop in front of him, unless he names another machine.
        if (verb == ControlVerb.Close && (place is null || place.IsSelf)) return null;
        if (status is not null && kind.Length == 0) return null; // "is WCS up?" is its page (DeviceTalk)

        if (place is not null && place.Control is null) return null;
        if (words is ["it"] or ["that"] or ["this"] or ["them"] || words.Count == 0 && logs && place is null && kind.Length == 0)
        {
            if (_topic is not { } about || now - about.At > Topical) return logs ? new("Whose logs? Say the container or the service.", false) : null;
            return await OnAsync(verb, about.Device, about.Target, request, from, his, LastLines(t), now, ct).ConfigureAwait(false);
        }
        if (words.Count == 0 && kind.Length == 0 && place is not null) return logs ? new($"Whose logs on {Name(place)}? Say the container or the service.", false) : null;

        // Which one. Asked of the machines themselves, so it's what's there now.
        var all = new List<(Device Device, ControlTarget Target)>();
        var silent = new List<Device>();
        foreach (var d in place is not null ? [place] : Reachable)
        {
            // Not named, and it didn't answer a moment ago: "start the music" shouldn't wait for it, nor its SSH guard take JARVIS for an attacker.
            if (place is null && _silentAt.TryGetValue(d.Id, out var at) && now - at < TimeSpan.FromMinutes(10)) { silent.Add(d); continue; }
            if (await ListAsync(d, now, ct).ConfigureAwait(false) is not { } list) { silent.Add(d); continue; }
            all.AddRange(list.Targets.Select(x => (d, x)));
        }
        var found = all.Where(x => (kind.Length == 0 || x.Target.Kind == kind) && (verb == ControlVerb.Close) == (x.Target.Kind == "app")).ToList();
        if (Whole(what, found) is { Count: > 0 } exact) (found, words) = (exact, words.Count == 0 ? [exact[0].Target.Name] : words);
        else if (words.Count > 0) found = Best(words, found);
        var sure = place is not null || kind.Length > 0 || logs;
        if (found.Count == 0)
        {
            if (silent.Count > 0 && sure) return new($"I can't reach {Name(silent[0])}'s controls right now, so I haven't done anything.", false);
            if (!sure) return null; // "stop the music", "start a timer"
            if (verb == ControlVerb.Close) return new($"I can't close {string.Join(' ', words)} on {Name(place!)}: you haven't approved that there. On it, run: sudo jarvis-control allow app {string.Join('-', words)} close", false);
            return new($"I don't see {(kind.Length > 0 ? $"a {kind}" : "a container or service")} called {string.Join(' ', words)}{(place is null ? "" : $" on {Name(place)}")} that I may {(logs ? "read the logs of" : "touch")}.", false);
        }
        var may = found.Where(x => verb == ControlVerb.Status || x.Target.Allowed.Contains(verb)).ToList();
        if (may.Count == 0)
            return found.Count == 1 || words.Count > 0 && found.Count < 4 ? await RefusedAsync(verb, found[0].Device, found[0].Target, now, ct).ConfigureAwait(false) : new($"None of those is approved for that on {Name(found[0].Device)}.", false);
        if (may.Count > 1)
        {
            _choosing = new(verb, may, from, now + AnswerWithin, LastLines(t));
            return new($"Which one: {Or(may.Take(6).Select(x => x.Target.Spoken + (may.Select(y => y.Device).Distinct().Count() > 1 ? $" on {Name(x.Device)}" : "")).ToList())}{(may.Count > 6 ? $", or one of {may.Count - 6} more" : "")}?", true);
        }
        return await OnAsync(verb, may[0].Device, may[0].Target, request, from, his, LastLines(t), now, ct).ConfigureAwait(false);
    }

    private async Task<ControlReply> OnAsync(ControlVerb verb, Device d, ControlTarget target, string request, string from, bool his, int last, DateTime now, CancellationToken ct, string undoOf = "")
    {
        _topic = (d, target, now);
        if (verb == ControlVerb.Status)
        {
            _lists.Remove(d.Id);
            var fresh = (await ListAsync(d, now, ct).ConfigureAwait(false))?.Targets.FirstOrDefault(x => x.Kind == target.Kind && x.Name == target.Name);
            return fresh is null ? new($"I can't see {target.Spoken} on {Name(d)} right now.", false) : new($"{Cap(target.Spoken)} on {Name(d)} is {Speak(fresh.State, fresh.Health)}.", true);
        }
        if (verb == ControlVerb.Logs)
        {
            var text = await hands.AskAsync(d, ControlProtocol.Logs(target, LogReading.Asked), TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            return ControlProtocol.ParseLogs(text) is { } lines ? new(LogReading.Tell($"{Cap(target.Spoken)} on {Name(d)}", lines, last), true, Private: true)
                : ControlProtocol.Error(text) == "not allowed" ? await RefusedAsync(verb, d, target, now, ct).ConfigureAwait(false) : new($"I couldn't read those logs: {Name(d)}'s controls didn't answer.", false);
        }
        if (!his) return new("Only Salem can have me change something there. He can ask from his phone.", false);

        var answer = await hands.AskAsync(d, ControlProtocol.Prepare(verb, target), TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        if (ControlProtocol.ParseReady(answer) is not { } ready)
            return ControlProtocol.Error(answer) is { } no ? no is "not allowed" or "changes off" ? await RefusedAsync(verb, d, target, now, ct).ConfigureAwait(false) : new($"I can't: {Reason(no, target, d)}.", false)
                : new($"I can't reach {Name(d)}'s controls right now, so I haven't done anything.", false);
        var up = ready.State is "running" or "restarting";
        if (verb == ControlVerb.Start && up || verb is ControlVerb.Stop or ControlVerb.Close && !up)
            return new($"{Cap(target.Spoken)} on {Name(d)} is already {Speak(ready.State, ready.Health)}, so there's nothing to do.", true);
        _asked = new(verb, d, target, ready.Token, from, now + AnswerWithin, request, undoOf);
        return new($"Shall I {ControlProtocol.Word(verb)} {target.Spoken} on {Name(d)}? It's {Speak(ready.State, ready.Health)} now{verb switch
        {
            ControlVerb.Restart when up => ", and will be away for a moment",
            ControlVerb.Stop => ", and stays off until it's started again",
            ControlVerb.Close => ". Anything unsaved in it may be lost, and I can't open it again from here",
            _ => "",
        }}.", true);
    }

    private async Task<ControlReply> CarryOutAsync(Asked a, DateTime now, CancellationToken ct)
    {
        var word = ControlProtocol.Word(a.Verb);
        var text = await hands.AskAsync(a.Device, ControlProtocol.Do(a.Token, a.Verb, a.Target), TimeSpan.FromSeconds(125), ct).ConfigureAwait(false);
        _lists.Remove(a.Device.Id);
        _topic = (a.Device, a.Target, now);
        string say;
        var good = false;
        if (ControlProtocol.ParseOutcome(text) is { } o)
        {
            good = o.Good;
            var health = o.Health switch { "healthy" => " and healthy", "starting" => ", though its health check hasn't finished yet", _ => "" };
            say = !good ? a.Verb switch
            {
                ControlVerb.Close => $"{a.Target.Name} is still open on {Name(a.Device)}. It may be asking about unsaved work; I don't force it.",
                ControlVerb.Stop => $"{Cap(a.Target.Spoken)} on {Name(a.Device)} didn't stop: it's {Speak(o.After, o.Health)}.",
                _ => $"{Cap(a.Target.Spoken)} on {Name(a.Device)} didn't come up properly: it's {Speak(o.After, o.Health)}. Ask me for its logs.",
            } : a.Verb switch
            {
                ControlVerb.Close => $"Closed {a.Target.Name} on {Name(a.Device)}. I checked: it's gone.",
                ControlVerb.Stop => $"Stopped {a.Target.Spoken} on {Name(a.Device)}. I checked: it's off. Say \"undo that\" to start it again.",
                ControlVerb.Start => $"Started {a.Target.Spoken} on {Name(a.Device)}. I checked: it's running{health}.",
                _ => $"Restarted {a.Target.Spoken} on {Name(a.Device)}. I checked: it's running again{health}.",
            };
            if (good) Changed?.Invoke(a.Device, a.Target, a.Verb);
        }
        else if (ControlProtocol.Error(text) is { } no) say = $"I haven't done it: {Reason(no, a.Target, a.Device)}.";
        else
        {
            // Never tried twice: it may well have happened.
            var there = (await ListAsync(a.Device, now, ct).ConfigureAwait(false))?.Targets.FirstOrDefault(x => x.Kind == a.Target.Kind && x.Name == a.Target.Name);
            say = $"I lost contact with {Name(a.Device)} while asking it to {word} {a.Target.Spoken}, so I can't say it worked." + (there is null ? "" : $" It's {Speak(there.State, there.Health)} now.") + " I haven't tried again.";
        }
        memory.Add(new ActionRecord(now, Kept, a.Request, good, say) { Device = a.Device.Id, Verb = word, TargetKind = a.Target.Kind, Target = a.Target.Name, UndoOf = a.UndoOf });
        if (good && a.UndoOf.Length > 0) memory.MarkUndone(a.UndoOf);
        return new(say, good);
    }

    /// <summary>"Undo that" and "do it again", when the last thing done was one of these. Asked about like any other change.</summary>
    private async Task<ControlReply?> BackOrAgainAsync(string request, string from, bool his, DateTime now, CancellationToken ct)
    {
        var order = ContextOrders.Parse(request)?.Verb;
        if (order is not (OrderVerb.Undo or OrderVerb.Repeat)) return null;
        var undo = order == OrderVerb.Undo;
        var last = undo ? memory.All().LastOrDefault(a => a is { Ok: true, Undone: false, UndoOf: "", Result: not "recalled" }) : memory.Last;
        if (last is not { Kind: Kept } a || now - a.At > TimeSpan.FromMinutes(30)) return null;
        if (registry.Find(a.Device) is not { Control: not null } d || !Enum.TryParse<ControlVerb>(a.Verb, true, out var verb)) return new("I can't reach that machine's controls any more.", false);
        var target = new ControlTarget(a.TargetKind, a.Target, []);
        if (!undo) return await OnAsync(verb, d, target, request, from, his, 0, now, ct).ConfigureAwait(false);
        return verb switch
        {
            ControlVerb.Stop => await OnAsync(ControlVerb.Start, d, target, request, from, his, 0, now, ct, a.Id).ConfigureAwait(false),
            ControlVerb.Start => await OnAsync(ControlVerb.Stop, d, target, request, from, his, 0, now, ct, a.Id).ConfigureAwait(false),
            ControlVerb.Close => new($"I can't open {a.Target} on {Name(d)} again from here.", false),
            _ => new($"A restart can't be taken back. {Cap(target.Spoken)} is running again already.", false),
        };
    }

    private async Task<ControlReply> RefusedAsync(ControlVerb verb, Device d, ControlTarget target, DateTime now, CancellationToken ct)
    {
        _lists.Remove(d.Id);
        var word = verb == ControlVerb.Logs ? "logs" : ControlProtocol.Word(verb);
        return verb != ControlVerb.Logs && await ListAsync(d, now, ct).ConfigureAwait(false) is { Changes: false }
            ? new($"I may only look at {Name(d)}: changes are switched off there. To allow them, run on it: sudo jarvis-control changes on", false)
            : new($"You haven't approved that: I may not {(verb == ControlVerb.Logs ? "read the logs of" : word)} {target.Spoken} on {Name(d)}. To approve it, run on it: sudo jarvis-control allow {target.Kind} {target.Name} {word}", false);
    }

    private static string Reason(string no, ControlTarget t, Device d) => no switch
    {
        "protected" => $"{t.Name} keeps {Name(d)} reachable, so I never touch it",
        "missing" => $"{t.Spoken} isn't there any more",
        "not confirmed" => "your yes came too late for it. Ask me again",
        "busy" => $"something else is being done on {Name(d)} right now",
        "not allowed" or "changes off" => "it isn't approved any more",
        _ => $"{Name(d)} refused it",
    };

    private async Task<ControlReply> TellListAsync(Device? place, DateTime now, CancellationToken ct)
    {
        var said = new List<string>();
        foreach (var d in place is { Control: not null } ? [place] : Reachable)
        {
            if (await ListAsync(d, now, ct).ConfigureAwait(false) is not { } list) { said.Add($"I can't reach {Name(d)}'s controls right now."); continue; }
            var change = list.Targets.Where(x => x.Allowed.Any(v => v != ControlVerb.Logs)).ToList();
            var logs = list.Targets.Count(x => x.Allowed.Contains(ControlVerb.Logs));
            said.Add($"On {Name(d)}: " + (!list.Changes && change.Count == 0 ? "I may only look; changes are switched off" : change.Count == 0 ? "nothing is approved for me to change"
                : "after your yes, " + string.Join("; ", change.Take(12).Select(x => $"{string.Join(", ", x.Allowed.Where(v => v != ControlVerb.Logs).Select(ControlProtocol.Word))} {x.Spoken}")))
                + (logs > 0 ? $". I can read the logs of {logs}." : "."));
        }
        return new(string.Join(" ", said), true);
    }

    private async Task<ControlList?> ListAsync(Device d, DateTime now, CancellationToken ct)
    {
        if (_lists.TryGetValue(d.Id, out var known) && now - known.At < ListAge) return known.List;
        if (ControlProtocol.ParseList(await hands.AskAsync(d, ControlProtocol.List, TimeSpan.FromSeconds(12), ct).ConfigureAwait(false)) is not { } list) { _silentAt[d.Id] = now; return null; }
        _silentAt.Remove(d.Id);
        _lists[d.Id] = (list, now);
        return list;
    }

    // ------------------------------------------------------------ words

    private static string Name(Device d) => d.IsSelf ? "my server" : d.Name;
    private static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    private static string Or(IReadOnlyList<string> of) => of.Count <= 1 ? string.Concat(of) : $"{string.Join(", ", of.SkipLast(1))} or {of[^1]}";
    private static string Speak(string state, string health) => state switch
    {
        "running" => health switch { "healthy" => "running and healthy", "unhealthy" => "running but unhealthy", "starting" => "starting up", _ => "running" },
        "exited" or "stopped" or "created" => "off", "failed" => "off after failing", "missing" => "not there", "" => "in a state I can't read", _ => state,
    };

    private static ControlVerb VerbOf(string word, string kind) => word switch
    {
        "restart" or "reboot" or "bounce" => ControlVerb.Restart, "start" or "turn on" or "bring up" or "start up" => ControlVerb.Start,
        "close" or "quit" or "exit" when kind.Length == 0 || kind == "app" => ControlVerb.Close, _ => ControlVerb.Stop,
    };

    private static int LastLines(string t) => LastFew().Match(t) is { Success: true } m ? int.TryParse(m.Groups["n"].Value, out var n) ? Math.Clamp(n, 1, 10) : 5 : 0;

    /// <summary>The words that name something, and "container", "service" or "app" when he said so.</summary>
    private static List<string> Words(string t, out string kind)
    {
        kind = Regex.Match(t, @"\b(container|service|app)\b").Value;
        return t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Filler().IsMatch(w)).ToList();
    }

    /// <summary>The ones whose whole name is in the sentence; of "web" and "wcs web", the longer.</summary>
    private static List<(Device Device, ControlTarget Target)> Whole(string t, IReadOnlyList<(Device Device, ControlTarget Target)> among)
    {
        static string Spaced(string s) => $" {DeviceTalk.Plain(s)} ";
        var there = among.Where(x => Spaced(t).Contains(Spaced(x.Target.Name), StringComparison.Ordinal)).ToList();
        return there.Count == 0 ? there : there.Where(x => x.Target.Name.Length == there.Max(y => y.Target.Name.Length)).ToList();
    }

    /// <summary>Exactly that name, or else every one of his words is a part of it ("kuwaitgates database": kuwaitgates-mysql).</summary>
    private static List<(Device Device, ControlTarget Target)> Best(IReadOnlyList<string> words, IReadOnlyList<(Device Device, ControlTarget Target)> among)
    {
        static string Joined(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");
        var whole = Joined(string.Concat(words));
        var same = among.Where(x => Joined(x.Target.Name) == whole).ToList();
        if (same.Count > 0) return same;
        return among.Where(x =>
        {
            var parts = Regex.Split(x.Target.Name.ToLowerInvariant(), "[^a-z0-9]+").Where(p => p.Length > 0).ToList();
            return words.All(w => parts.Contains(w) || w.Length >= 4 && Joined(x.Target.Name).Contains(w) || Same(w).Any(parts.Contains)) || whole.Length >= 5 && Joined(x.Target.Name).Contains(whole);
        }).ToList();
    }

    private static string[] Same(string word) => word switch
    {
        "database" or "db" => ["mysql", "postgres", "postgresql", "mariadb", "mongo", "mongodb", "db", "database"], "website" or "site" or "page" or "web" => ["web", "frontend", "nginx", "site", "app"],
        "cache" => ["redis", "memcached", "cache"], "backend" or "server" => ["api", "backend", "server"], _ => [],
    };

    [GeneratedRegex(@"^(?:the|my|its|his|a|an|container|containers|service|services|app|apps|docker|on|of|from|for|in|at|to|please|again|now|and|sir|jarvis|there|up|show|me|check|read|get|give|look|tell|see|what|whats|is|are|was|were|do|does|did|say|says|saying|any|logs?|errors?|problems?|issues?|trouble|wrong|recent|latest|last|lines?|entries|\d{1,2}|few|today|out|with|about|one|ones|thing|inspect|investigate|find|can|could|you|has|have|been|just|gracefully|properly|over)$")]
    private static partial Regex Filler();
    [GeneratedRegex(@"^(?:(?:please|jarvis|can you|could you|would you|will you|go ahead and|just|now|then|and|ok|okay|i want you to|i need you to|gracefully)\s+)*(?<verb>restart|reboot|bounce|stop|shut down|turn off|switch off|kill|start up|start|turn on|bring up|close|quit|exit)\s+(?<what>\S.*)$")]
    private static partial Regex Change();
    [GeneratedRegex(@"^(?:(?:please|jarvis|can you|could you|would you|will you|go ahead and|just|now|then|and|ok|okay|gracefully)\s+)*(?:restart|reboot|shut down|turn off|switch off|stop|power off)(?:\s+(?:itself|completely|now|please|again))*$")]
    private static partial Regex Machine();
    [GeneratedRegex(@"^(?:(?:and|so|jarvis|ok|okay|check if|tell me if|can you check if)\s+)*(?:is|are|how is|what is the (?:status|state) of|status of|check)\s+(?<what>\S.*?)(?:\s+(?:running|up|down|ok|okay|healthy|doing|working|alive|off|on))*$")]
    private static partial Regex State();
    [GeneratedRegex(@"\blogs?\b")]
    private static partial Regex Logs();
    [GeneratedRegex(@"\blog (?:in|out|me|on|off|into|this|that)\b|\blogs? (?:in|out)\b|\blogged\b")]
    private static partial Regex LogInOut();
    [GeneratedRegex(@"\blast (?:(?<n>\d{1,2}|few) )?(?:lines?|entries)\b")]
    private static partial Regex LastFew();
    [GeneratedRegex(@"\b(?:there|on it)$")]
    private static partial Regex There();
    [GeneratedRegex(@"\bwhat (?:can|may) (?:you|i) (?:control|restart|manage|change|stop)\b|\bwhat are you allowed to\b|\b(?:what|which)\b.*\b(?:approved|can you (?:control|restart|manage|change))\b")]
    private static partial Regex WhatCanYou();
    [GeneratedRegex(@"^(?:no|nope|nah|no thanks|no thank you|don't|don’t|cancel|leave it|never ?mind|stop|not now|wait)\b[^a-z]*(?:\w+[.!]?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex No();
    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|sure|ok|okay|go ahead)\b[,.!\s]*(?:please\s+)?(?:and\s+)?", RegexOptions.IgnoreCase)]
    private static partial Regex YesAnd();
}
