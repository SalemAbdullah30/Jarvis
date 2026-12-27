using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>How he pointed at something: by name, with a word that leans on what came before, or not at all.</summary>
public enum RefKind { None, This, It, Previous, Both, All, ByAction, Named,
    /// <summary>A list of apps, in <see cref="TargetRef.Name"/> with | between them.</summary>
    Several }

/// <param name="Name">The app he named; for <see cref="RefKind.ByAction"/>, the kind of action ("the one you closed" → Close).</param>
public sealed record TargetRef(RefKind Kind, string Name = "");

public enum OrderVerb
{
    /// <summary>Do <see cref="ContextOrder.Kind"/>.</summary>
    Act,
    Undo,
    Repeat,
    /// <summary>The same as last time, to something else: "and the calculator", "Firefox too", "no, the other one".</summary>
    Same,
}

public sealed record ContextOrder(OrderVerb Verb, DesktopKind Kind, TargetRef Target, string Value = "")
{
    /// <summary>It only means something next to what was just said or done.</summary>
    public bool NeedsContext => Verb != OrderVerb.Act || Target.Kind is RefKind.It or RefKind.Previous or RefKind.Both or RefKind.All or RefKind.ByAction;
}

/// <summary>
/// An order's structure rather than its wording: the verb, the little word that goes with it (back, up, away) wherever it
/// stands in the sentence, and what it points at. "Bring it back", "bring back the browser" and "get that window up again" are
/// one order (show) with three ways of pointing. What a pointer stands for is <see cref="ContextResolver"/>'s job.
/// </summary>
public static partial class ContextOrders
{
    private enum Sense { Show, Hide, Close, Open, Bigger, Smaller, Go, Put, Make, Undo, Again, Move }

    private static readonly Dictionary<string, Sense> Verbs = Lexicon(
        (Sense.Show, "bring get pull fetch show reveal unhide unminimize unminimise focus see find display"),
        (Sense.Hide, "minimize minimise hide tuck"), (Sense.Close, "close quit exit kill shut"),
        (Sense.Open, "open reopen launch relaunch start"), (Sense.Bigger, "maximize maximise enlarge expand"),
        (Sense.Smaller, "shrink restore unmaximize unmaximise"), (Sense.Go, "go switch return jump come"),
        (Sense.Put, "put set change take"), (Sense.Make, "make turn"), (Sense.Undo, "undo revert reverse"), (Sense.Again, "repeat redo do try run"),
        (Sense.Move, "move send throw shift drag"));

    private static Dictionary<string, Sense> Lexicon(params (Sense Sense, string Words)[] rows) =>
        rows.SelectMany(r => r.Words.Split(' ').Select(w => (w, r.Sense))).ToDictionary(x => x.w, x => x.Sense);

    public static ContextOrder? Parse(string request)
    {
        // "type …" is his text, whatever it says; everything else gets the wider orders first (places, layouts, tabs, buttons).
        if (DesktopCommands.Parse(request) is { Kind: DesktopKind.Type } typed) return new(OrderVerb.Act, typed.Kind, new(RefKind.None), typed.Value);
        if (ComputerOrders.Parse(request) is { } wider) return wider;
        // What has a plain meaning already (media, volume, typing, a named app) keeps it.
        var plain = DesktopCommands.Parse(request);
        var mine = Structure(request);
        // "Show me how to…", "find what I…": a question in an order's clothes.
        if ((plain is { OnThis: false } && TakesWindow(plain.Kind) ? plain.Target : mine?.Target.Name ?? "") is { Length: > 0 } name && Asking().IsMatch(name)) return null;
        if (plain is null) return mine;
        if (!TakesWindow(plain.Kind)) return new(OrderVerb.Act, plain.Kind, new(RefKind.None), plain.Value);
        if (plain.Kind == DesktopKind.ExitFullscreen) mine = null; // "exit full screen" closes nothing
        if (mine is not null && (plain.OnThis || mine.Target.Kind != RefKind.Named)) return mine;
        return new(OrderVerb.Act, plain.Kind, plain.OnThis ? new(plain.Target.Length == 0 ? RefKind.None : RefKind.It) : new(RefKind.Named, WithoutWhen(plain.Target)),
            plain.Value.Length == 0 && mine?.Kind == plain.Kind ? mine.Value : plain.Value);
    }

    /// <summary>
    /// Every order in the sentence, in turn: "open Firefox and maximize it", "close that then bring back the other one". Empty unless
    /// each part is an order by itself, so "open the file and tell me what it says" stays with the model.
    /// </summary>
    public static IReadOnlyList<ContextOrder> ParseAll(string request)
    {
        if (DesktopCommands.Parse(request) is { Kind: DesktopKind.Type } typing) return [new(OrderVerb.Act, typing.Kind, new(RefKind.None), typing.Value)];
        if (ComputerOrders.Parse(request) is { } whole) return [whole]; // "put Firefox and Files side by side" is one order, "and" and all
        var parts = Pieces(request.Trim());
        if (parts.Count is > 1 and <= 8)
        {
            var orders = new List<ContextOrder>();
            foreach (var p in parts)
            {
                if (ComputerOrders.OpenAt(p) is { } at && Parse(at.Open) is { } open && Parse(at.Spot) is { } put) { orders.AddRange([open, put]); continue; }
                var o = Parse(p) is { } own && (own.Verb != OrderVerb.Act || !TakesWindow(own.Kind) || orders.Count == 0 || own.Target.Kind != RefKind.None) ? own
                    : orders.Count == 0 ? null
                    : orders[^1].Kind == DesktopKind.Place && ComputerOrders.SpotOnly(p) is { } spot ? spot
                    : Parse("and " + p);
                if (o is null) { orders.Clear(); break; }
                orders.Add(o);
            }
            if (orders.Count > 0) return orders;
        }
        if (parts.Count == 1 && ComputerOrders.OpenAt(request) is { } alone && Parse(alone.Open) is { } first && Parse(alone.Spot) is { } then) return [first, then];
        // Several orders of which one isn't the desktop's: never one app with all those words for a name.
        return Parse(request) is { } one && !(parts.Count > 1 && one is { Kind: DesktopKind.Open or DesktopKind.SwitchTo or DesktopKind.Close, Target.Kind: RefKind.Named } && one.Target.Name.Split(' ').Length > 5) ? [one] : [];
    }

    /// <summary>
    /// The sentence at its "and"s and "then"s, except where the words around one are a single order: "open Files, then put Files and
    /// Firefox side by side". A comma parts it too when an order follows ("open Firefox, maximize it").
    /// </summary>
    private static List<string> Pieces(string request)
    {
        var cuts = Joint().Matches(request).Where(m => m.Index > 0).ToList();
        var pieces = new List<string>();
        for (var i = 0; i <= cuts.Count; i++)
        {
            var from = i == 0 ? 0 : cuts[i - 1].Index + cuts[i - 1].Length;
            var last = i;
            for (var j = cuts.Count; j > i; j--)
                if (ComputerOrders.Parse(request[from..(j == cuts.Count ? request.Length : cuts[j].Index)]) is not null) { last = j; break; }
            pieces.Add(request[from..(last == cuts.Count ? request.Length : cuts[last].Index)]);
            i = last;
        }
        return pieces;
    }

    [GeneratedRegex(@"\s*(?:,\s*(?:and\s+)?then|,\s*and|\band then|\bthen|\band)\s+|\s*,\s*(?=(?:open|close|launch|move|put|make|minimi[sz]e|maximi[sz]e|bring|switch|go|restore|click|type|press|save|scroll|send)\s)", RegexOptions.IgnoreCase)]
    private static partial Regex Joint();

    /// <summary>The kinds that act on a window or an app (the others are the sound, the player, the keyboard).</summary>
    public static bool TakesWindow(DesktopKind k) => k is DesktopKind.Open or DesktopKind.Close or DesktopKind.SwitchTo or DesktopKind.Fullscreen
        or DesktopKind.ExitFullscreen or DesktopKind.Minimize or DesktopKind.Maximize or DesktopKind.Restore or DesktopKind.MoveTo or DesktopKind.Place or DesktopKind.ToWorkspace;

    private static ContextOrder? Structure(string request)
    {
        var t = Regex.Replace(request.ToLowerInvariant().Replace('’', '\''), @"[^\p{L}\p{N}\s'+-]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        t = Courtesy().Replace(t, "").Trim();
        t = Ending().Replace(t, "").Trim();

        var also = Also().Match(t);
        if (also.Success) return new(OrderVerb.Same, default, Point(also.Groups["what"].Value));
        var stripped = Lead().Replace(t, "").Trim();
        var corrected = stripped.Length != t.Length && Correcting().IsMatch(t);
        t = stripped;

        var again = Again().IsMatch(t);
        if (again) t = Again().Replace(t, "").Trim();
        if (t.Length == 0) return again ? new(OrderVerb.Repeat, default, new(RefKind.None)) : null;

        var words = t.Split(' ');
        if (!Verbs.TryGetValue(words[0], out var sense))
        {
            if (Sameness().IsMatch(t)) return new(OrderVerb.Repeat, default, new(RefKind.None));
            // "No, the calculator": a correction names only what should have been different.
            return corrected && words.Length <= 4 && Point(t) is { Kind: not RefKind.None } meant ? new(OrderVerb.Same, default, meant) : null;
        }
        var rest = string.Join(' ', words.Skip(1));

        if (Screen().Match(rest) is { Success: true } screen && sense is Sense.Move or Sense.Put or Sense.Show or Sense.Make && Screen().IsMatch(rest))
        {
            var at = Screen().Match(rest);
            return new(OrderVerb.Act, DesktopKind.MoveTo, Point(rest[..at.Index]), at.Groups["which"].Value.Trim());
        }

        // The particle is lifted out of wherever it stands: "bring | it | back" = "bring back | it".
        var (what, particle) = Lift(rest);
        var target = Point(what);
        ContextOrder? Act(DesktopKind kind) => new(OrderVerb.Act, kind, target);
        var pointed = target.Kind is not (RefKind.Named or RefKind.None);
        switch (sense)
        {
            case Sense.Show:
                if (words[0] == "get" && particle == "away" && target.Kind != RefKind.None) return Act(DesktopKind.Minimize);
                // "Show", "find" and "see" are complete by themselves; "bring" and "get" need their particle.
                if (target.Kind == RefKind.None || target.Kind == RefKind.Named && words[0] is "see" or "find" or "display" && !pointed) return null;
                return particle is "back" or "up" or "front" || !Carrying().IsMatch(words[0]) ? Act(DesktopKind.SwitchTo) : null;
            case Sense.Go:
                if (particle != "back" && !rest.StartsWith("to ", StringComparison.Ordinal)) return null;
                return target.Kind == RefKind.None ? particle == "back" ? new(OrderVerb.Act, DesktopKind.SwitchTo, new(RefKind.Previous)) : null : Act(DesktopKind.SwitchTo);
            case Sense.Hide:
                return Act(DesktopKind.Minimize);
            case Sense.Close:
                return particle == "down" && words[0] == "shut" || target.Kind == RefKind.None ? null : Act(DesktopKind.Close);
            case Sense.Open:
                return target.Kind == RefKind.None ? null : Act(DesktopKind.Open);
            case Sense.Bigger:
                return Act(DesktopKind.Maximize);
            case Sense.Smaller:
                return Act(DesktopKind.Restore);
            case Sense.Put:
                if (Before().IsMatch(rest)) return new(OrderVerb.Undo, default, new(RefKind.None));
                if (particle == "back") return pointed ? new(OrderVerb.Undo, default, target) : target.Kind == RefKind.Named ? Act(DesktopKind.SwitchTo) : null;
                return particle is "away" or "down" && target.Kind != RefKind.None ? Act(DesktopKind.Minimize)
                    : particle == "front" && target.Kind != RefKind.None ? Act(DesktopKind.SwitchTo) : null;
            case Sense.Make:
                if (Before().IsMatch(rest)) return new(OrderVerb.Undo, default, new(RefKind.None));
                if (Size().Match(rest) is not { Success: true } size) return null;
                target = Point(rest[..size.Index]);
                return Act(size.Groups["full"].Success ? DesktopKind.Fullscreen : size.Groups["big"].Success ? DesktopKind.Maximize : DesktopKind.Restore) is { } sized
                    ? sized with { Value = size.Value.Contains("small") || size.Value.Contains("tiny") ? "smaller" : "" } : null;
            case Sense.Undo:
                return target.Kind == RefKind.Named && !Deed().IsMatch(what) ? null : new(OrderVerb.Undo, default, new(RefKind.None));
            case Sense.Again:
                // "Do it" alone is a yes, not a repeat.
                if (target.Kind == RefKind.Named && !Sameness().IsMatch(what)) return null;
                return again || words[0] is "repeat" or "redo" || Sameness().IsMatch(what) ? new(OrderVerb.Repeat, default, new(RefKind.None)) : null;
            default:
                return null;
        }
    }

    /// <summary>What a phrase points at. Articles, prepositions and words like "window" say nothing about which one.</summary>
    /// <summary>"The browser I was using before" → "the browser".</summary>
    private static string WithoutWhen(string p) => Regex.Replace(p, @"(?<=\w)\s+(?:that\s+)?(?:i|we)\s+(?:was|were|had)\s+(?:using|in|on|open)(?:\s+(?:before|earlier|just now|a moment ago))?$", "");

    public static TargetRef Point(string phrase)
    {
        var p = Filler().Replace(phrase.Trim(), "").Trim();
        p = WithoutWhen(p);
        if (p.Length == 0) return new(RefKind.None);
        if (OfAction().Match(p) is { Success: true } done && Did(done.Groups["did"].Value) is { } kind) return new(RefKind.ByAction, kind.ToString());
        if (PointsThis().IsMatch(p)) return new(RefKind.This);
        if (PointsIt().IsMatch(p)) return new(RefKind.It);
        if (PointsPrevious().IsMatch(p)) return new(RefKind.Previous);
        if (PointsBoth().IsMatch(p)) return new(RefKind.Both);
        if (PointsAll().IsMatch(p)) return new(RefKind.All);
        p = Noun().Replace(Article().Replace(p, ""), "").Trim();
        return p.Length == 0 ? new(RefKind.It) : new(RefKind.Named, p);
    }

    private static DesktopKind? Did(string past) => past[..3] switch
    {
        "min" or "hid" or "put" => DesktopKind.Minimize, "clo" or "qui" => DesktopKind.Close, "ope" or "sta" or "lau" => DesktopKind.Open,
        "max" => DesktopKind.Maximize, "mov" => DesktopKind.MoveTo, "res" or "shr" => DesktopKind.Restore, _ => null,
    };

    private static (string What, string Particle) Lift(string rest)
    {
        var m = Particle().Matches(rest).LastOrDefault();
        if (m is null) return (rest, "");
        var word = m.Groups["p"].Value;
        var what = Regex.Replace((rest[..m.Index] + " " + rest[(m.Index + m.Length)..]).Trim(), @"\s+", " ");
        return (what, word.Contains("front") || word.EndsWith("foreground", StringComparison.Ordinal) || word is "forward" ? "front" : word.Contains("way") ? "away" : word.StartsWith("back", StringComparison.Ordinal) ? "back" : word);
    }

    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay|please|jarvis|um|uh|so|well|alright|all right|just|quickly|let's|let me|go ahead and|i need you to|i want you to|i'd like you to|i want to|(?:can|could|would|will) (?:you|i)(?: please)?|would you mind)\s+)+")]
    private static partial Regex Courtesy();

    [GeneratedRegex(@"(?:\s+(?:please|for me|to me|now|right now|thanks|thank you|jarvis|sir|then|would you|will you|can you))+$")]
    private static partial Regex Ending();

    // "No, …", "I meant …", "and then …": how a turn hooks onto the last one.
    [GeneratedRegex(@"^(?:(?:no|nope|wait|actually|sorry|i meant|i said|i mean|not that|and|then|now|also|but|please|can you|could you|just)\s+)+")]
    private static partial Regex Lead();

    [GeneratedRegex(@"^(?:no|nope|wait|actually|sorry|i meant|i said|i mean|not that)\b")]
    private static partial Regex Correcting();

    [GeneratedRegex(@"^(?:(?:and|now|also|then)\s+)*(?:(?:do\s+)?the same (?:for|with|to|thing (?:for|with|to))|(?:what|how) about|same (?:for|with))\s+(?<what>.+?)(?:\s+(?:too|as well|also))?$|^(?:and|also)\s+(?<what>(?:the\s+|my\s+)?[\w'-]+(?:\s+[\w'-]+)??)(?:\s+(?:too|as well|also))?$|^(?:and\s+)?(?<what>(?:the\s+|my\s+)?[\w'-]+(?:\s+[\w'-]+)?)\s+(?:too|as well)$")]
    private static partial Regex Also();

    [GeneratedRegex(@"(?:^|\s+)(?:again|once more|one more time|another time|over again)$")]
    private static partial Regex Again();

    [GeneratedRegex(@"^(?:the\s+)?same(?:\s+(?:thing|again))?$|^(?:the\s+)?(?:last|previous)\s+(?:thing|action|command|order)$")]
    private static partial Regex Sameness();

    [GeneratedRegex(@"(?:^|\s+)(?:back\s+)?(?:to|on|onto|over to)\s+(?:the\s+|my\s+)?(?<which>left|right|other|next|first|second|third|main|big|1st|2nd|3rd|\d)?(?:[\s-]+hand)?\s*(?:screen|monitor|display|tv)(?:\s+(?<which>one|two|three|\d))?$|\s+(?:to|on)\s+(?:the\s+)?(?<which>left|right)$")]
    private static partial Regex Screen();

    [GeneratedRegex(@"(?:^|\s)(?<p>back up|back|up|forward|forwards|(?:to|in|into) (?:the )?(?:front|foreground)|away|out of (?:the|my) way|down)(?=\s|$)")]
    private static partial Regex Particle();

    [GeneratedRegex(@"^(?:how|what|why|when|where|who|which|whether)\b")]
    private static partial Regex Asking();

    [GeneratedRegex(@"^(?:bring|get|pull|fetch)$")]
    private static partial Regex Carrying();

    [GeneratedRegex(@"\b(?:how|the way|like|as|where)\s+(?:it|that|they|things|everything)\s+(?:was|were)\b|\b(?:it|that|this|things|everything)\s+(?:back\s+)?(?:to\s+)?(?:how|the way|like|where)\b.*\bbefore$")]
    private static partial Regex Before();

    [GeneratedRegex(@"\s*\b(?:(?<full>full[\s-]?screen)|(?<big>bigger|big|larger|large|huge|fill the screen|full size)|(?<small>smaller|small|tiny|normal(?: size)?|regular size|normal again))(?:\s+(?:a bit|a little))?$")]
    private static partial Regex Size();

    [GeneratedRegex(@"^(?:what you (?:just )?did|(?:the\s+)?(?:last|previous|that)(?:\s+(?:one|thing|action|change|command|step))?)$")]
    private static partial Regex Deed();

    [GeneratedRegex(@"^(?:(?:to|of|on|at|with|me|both of(?= them)|for)\s+)+")]
    private static partial Regex Filler();

    [GeneratedRegex(@"^(?:the|that)\s+(?:one|window|app|thing|program)?\s*(?:that\s+|which\s+)?(?:you|i|we)(?:'ve|\s+have)?\s+(?:just\s+)?(?<did>minimi[sz]ed|hid|closed|quit|opened|started|launched|maximi[sz]ed|moved|restored|shrunk|put away)(?:\s+(?:before|earlier|just now))?$")]
    private static partial Regex OfAction();

    [GeneratedRegex(@"^this(?:\s+(?:one|window|app|thing|program))?$|^(?:the\s+)?(?:current|active|front)\s+(?:one|window|app)$")]
    private static partial Regex PointsThis();

    [GeneratedRegex(@"^(?:it|its\s+(?:window|app)|that|that\s+(?:one|window|app|thing|program)|the\s+(?:one|window|app|thing|program)|the\s+same\s+(?:one|window|app))$")]
    private static partial Regex PointsIt();

    [GeneratedRegex(@"^(?:the\s+|my\s+)?(?:previous|last|other|earlier|former)(?:\s+(?:one|window|app|thing|program))?$|^(?:the\s+)?(?:one|window|app)\s+(?:before|from before)(?:\s+(?:it|that|this))?$|^(?:where|what)\s+i\s+was(?:\s+(?:doing|on|before))*$")]
    private static partial Regex PointsPrevious();

    [GeneratedRegex(@"^(?:both(?: (?:of )?(?:the |my |these |those )?(?:windows|apps|programs))?|both of them|them|them both|those|these|the two(?: of them)?|the two (?:windows|apps))$")]
    private static partial Regex PointsBoth();

    [GeneratedRegex(@"^(?:everything|all|all of (?:them|it)|(?:all\s+)?(?:the |my |your )?(?:open )?(?:windows|apps|programs)|every (?:window|app|program))(?: that is open| there)?$")]
    private static partial Regex PointsAll();

    [GeneratedRegex(@"^(?:(?:the|a|an|my|our|that|this|up)\s+)+(?=\S)")]
    private static partial Regex Article();

    [GeneratedRegex(@"(?:^|\s+)(?:app|application|program|window)$")]
    private static partial Regex Noun();
}
