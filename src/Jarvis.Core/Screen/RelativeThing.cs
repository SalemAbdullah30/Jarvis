using System.Text.RegularExpressions;

namespace Jarvis.Core.Screen;

/// <summary>A thing said by where it is, not by its name: "the small box near Grades posting", "the box between A and B".</summary>
/// <summary>Relation "any" with an empty Anchor: "the small box", "the clickable box on the right" (no words next to it said).</summary>
public sealed record RelativeAsk(string Kind, string Relation, string Anchor, string? Anchor2, string? Side = null)
{
    public bool NoAnchor => Relation == "any";
}

/// <summary>
/// "Show me the small box near Grades posting and happy break", "the box between Principles of Biology and Grades
/// posting", "the checkbox next to Final exam", "the button left of Search": a thing with no name of its own, found by
/// the words next to it, the way a person would (9 Dec: he pointed at the announcement's link, then told him to "type
/// find box"). A checkbox whose own label carries those words (Canvas: "Mark Grades posting… as complete") wins;
/// otherwise the one of that kind nearest the words, on the same row first.
/// </summary>
public static partial class RelativeThing
{
    public static RelativeAsk? Parse(string thing)
    {
        var t = Regex.Replace(thing.ToLowerInvariant().Replace('’', '\''), @"[^\w\s']", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        t = Regex.Replace(t, @"^(?:(?:show me|show|point (?:at|to)|find|look for|looking for|where(?:'s| is)?|is there|there's|there is)\s+)*(?:(?:the|a|an|that|this|one)\s+)?", "");
        t = Regex.Replace(t, @"\s+(?:is|are|at|it|please)$", "");
        // "… near Principles of Biology on the right side": the side of the page, said after the words.
        string? side = null;
        if (Regex.Match(t, @"^(?<rest>.+?)\s+(?:on|in|at|to)\s+the\s+(?<side>right|left|top|bottom)(?:\s+(?:side|hand side|of the (?:page|screen)))?$") is { Success: true } sideMatch)
            (t, side) = (sideMatch.Groups["rest"].Value, sideMatch.Groups["side"].Value);
        var m = Words().Match(t);
        if (!m.Success)
        {
            // "The small box", "a clickable box", "the little box on the right": a box with nothing said next to it.
            return Alone().IsMatch(t) ? new RelativeAsk("box", "any", "", null, side) : null;
        }
        var kind = KindOf(m.Groups["kind"].Value);
        var relation = Regex.Replace(m.Groups["rel"].Value, @"^(?:right|just)\s+", "") switch
        {
            "left of" or "left on" or "to the left of" or "on the left of" or "before" => "left",
            "right of" or "right on" or "to the right of" or "on the right of" or "after" => "right",
            "above" or "over" => "above",
            "below" or "under" or "underneath" => "below",
            "between" or "in between" => "between",
            _ => "near",
        };
        var anchor = Regex.Replace(m.Groups["anchor"].Value, @"^(?:the|a|an)\s+", "").Trim();
        string? second = null;
        if (relation == "between" && Regex.Match(anchor, @"^(?<a>.+?)\s+and\s+(?:the\s+)?(?<b>.+)$") is { Success: true } two)
            (anchor, second) = (two.Groups["a"].Value.Trim(), two.Groups["b"].Value.Trim());
        if (anchor.Length < 2) return null;
        return new RelativeAsk(kind, relation, anchor, second, side);
    }

    /// <summary>The element he means, or null when nothing on screen fits well enough.</summary>
    public static UiElement? Pick(IReadOnlyList<UiElement> elements, RelativeAsk ask)
    {
        if (ask.NoAnchor) return Boxes(elements, ask.Side).FirstOrDefault();
        var keyA = UiElements.NameKey(ask.Anchor);
        var keyB = ask.Anchor2 is null ? null : UiElements.NameKey(ask.Anchor2);
        if (keyA.Length < 2) return null;
        bool Fits(UiElement e) => Kinds(ask.Kind).Contains(e.Kind) || ask.Kind == "box" && Small(e) && e.CanDo;
        var candidates = elements.Where(Fits).ToList();
        if (candidates.Count == 0) return null;
        // The side he said narrows it when there's one there; a page wider than it looks doesn't lose the box (9 Dec).
        if (candidates.Where(e => OnSide(e, elements, ask.Side)).ToList() is { Count: > 0 } sided) candidates = sided;
        // A checkbox (or button) labelled with the words themselves: Canvas names its "done" box after the item.
        var labelled = candidates.Where(e => Both(ask.Anchor, keyA, e.Name) >= 70 || ask.Anchor2 is not null && Both(ask.Anchor2, keyB!, e.Name) >= 70).ToList();
        if (ask.Relation == "near" && labelled.Count > 0) return labelled.OrderByDescending(e => Both(ask.Anchor, keyA, e.Name)).First();
        // The words can be on screen more than once (the course card on the left, the to-do item's course on the right):
        // every good match is tried, and the closest pair wins.
        var anchorsA = Anchors(elements, ask.Anchor, keyA, candidates, ask.Side);
        if (anchorsA.Count == 0) return labelled.FirstOrDefault();
        var anchorB = keyB is null ? null : Anchors(elements, ask.Anchor2!, keyB, candidates, ask.Side).FirstOrDefault();
        UiElement? best = null;
        var bestCost = double.MaxValue;
        foreach (var e in candidates)
        {
            foreach (var a in anchorsA)
            {
                if (e == a || e == anchorB) continue;
                var cost = Cost(e, a, anchorB, ask.Relation);
                if (cost < bestCost) (best, bestCost) = (e, cost);
            }
        }
        if (bestCost < 900) return best;
        // Nothing close on the side he said (what looks like the right of the page isn't always the right of the
        // window, 9 Dec): the words alone decide.
        return ask.Side is not null ? Pick(elements, ask with { Side = null }) : null;
    }

    /// <summary>The checkboxes on screen, top to bottom (on that side of the page, when he said one).</summary>
    public static IReadOnlyList<UiElement> Boxes(IReadOnlyList<UiElement> elements, string? side = null)
    {
        var all = elements.Where(e => e.Kind == "checkbox")
            .GroupBy(e => e.Rect).Select(g => g.First()) // the same box from Windows and from the page
            .OrderBy(e => Math.Round(e.Rect.Top / 12.0)).ThenBy(e => e.Rect.Left).ToList();
        var sided = all.Where(e => OnSide(e, elements, side)).ToList();
        return sided.Count > 0 ? sided : all;
    }

    /// <summary>
    /// What a box is for, in words: its own label without Canvas's "is not marked as done" / "Mark … as complete", or
    /// the words on its row when it has no label of its own.
    /// </summary>
    public static string LabelOf(UiElement box, IReadOnlyList<UiElement> elements)
    {
        var name = Regex.Replace(box.Name.Trim(), @"\s+", " ").TrimEnd('.', ' ');
        name = Regex.Replace(name, @"^(?:mark|unmark|select|check|uncheck)\s+", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+(?:is\s+(?:not\s+)?marked\s+as\s+(?:done|complete|completed)|as\s+(?:done|complete|completed|not done|incomplete))$", "", RegexOptions.IgnoreCase);
        if (name.Length >= 3 && !Regex.IsMatch(name, @"^(?:check ?box|checkbox|toggle|select|on|off|done|complete)$", RegexOptions.IgnoreCase)) return name;
        var row = elements.Where(e => e != box && e.Kind != "checkbox" && e.Name.Trim().Length >= 2
                                      && Math.Min(e.Rect.Bottom, box.Rect.Bottom) - Math.Max(e.Rect.Top, box.Rect.Top) > -4 && e.Rect.Left >= box.Rect.Left - 4)
            .OrderBy(e => e.Rect.Left - box.Rect.Right).FirstOrDefault();
        return row?.Name.Trim() ?? "no label";
    }

    /// <summary>Whether a box is ticked, from its label alone (Canvas: "… is not marked as done"); null when the label doesn't say.</summary>
    public static bool? CheckedFromName(string name)
    {
        name = name.Trim().TrimEnd('.', ' ');
        if (Regex.IsMatch(name, @"\bis\s+not\s+marked\s+as\s+(?:done|complete)|\bnot\s+(?:done|completed|checked)$|^mark\b.*\bas\s+(?:done|complete|completed)$", RegexOptions.IgnoreCase)) return false;
        if (Regex.IsMatch(name, @"\bis\s+marked\s+as\s+(?:done|complete)|^unmark\b|\bas\s+(?:not done|incomplete)$", RegexOptions.IgnoreCase)) return true;
        return null;
    }

    /// <summary>
    /// The box he talks about, anywhere in a sentence: "In Brave, do you see the little box near Grades posting?",
    /// "I'm looking for a small box, do you see it?", "collectible box near Principles of Biology" (9 Dec, by voice:
    /// only the exact "do you see the box near …" shape was understood). Null for a search box, a text box and the like.
    /// </summary>
    public static string? Find(string text)
    {
        var lower = text.ToLowerInvariant().Replace('’', '\'');
        foreach (var clause in Regex.Split(lower, @"[,;:!?]|\.(?:\s|$)|\s+(?:and|then|so)\s+(?=(?:show|tell|point|where|can you|could you|do you|is it|it's)\b)"))
        {
            var c = Regex.Replace(clause, @"[^\w\s']", " ");
            c = Regex.Replace(c, @"\s+", " ").Trim();
            var m = Phrase().Match(c);
            if (!m.Success) continue;
            var phrase = c[m.Index..];
            phrase = Regex.Replace(phrase, @"\s+(?:do you see it|can you see it|do you see|can you see|show it to me|show me|where is it|is it there|please)$", "");
            if (Parse(phrase) is not null) return phrase.Trim();
        }
        return null;
    }

    private static bool OnSide(UiElement e, IReadOnlyList<UiElement> all, string? side)
    {
        if (side is null || all.Count == 0) return true;
        var (ex, ey) = Center(e.Rect);
        return side switch
        {
            "right" => ex >= (all.Min(a => a.Rect.Left) + all.Max(a => a.Rect.Right)) / 2.0,
            "left" => ex <= (all.Min(a => a.Rect.Left) + all.Max(a => a.Rect.Right)) / 2.0,
            "top" => ey <= (all.Min(a => a.Rect.Top) + all.Max(a => a.Rect.Bottom)) / 2.0,
            "bottom" => ey >= (all.Min(a => a.Rect.Top) + all.Max(a => a.Rect.Bottom)) / 2.0,
            _ => true,
        };
    }

    private static int Both(string anchor, string key, string name) => Math.Max(Score(key, name), WordScore(anchor, name));

    private static List<UiElement> Anchors(IReadOnlyList<UiElement> elements, string anchor, string key, List<UiElement> candidates, string? side)
    {
        var scored = elements.Where(e => !candidates.Contains(e) || e.Kind is not "checkbox")
            .Select(e => (e, s: Both(anchor, key, e.Name)))
            .Where(x => x.s >= 60)
            .OrderByDescending(x => x.s).ThenBy(x => x.e.Name.Length).ToList();
        if (scored.Count == 0) return [];
        var top = scored[0].s;
        var good = scored.Where(x => x.s >= top - 10).Select(x => x.e).Take(6).ToList();
        // On the side he said, when one is there.
        var onSide = good.Where(e => OnSide(e, elements, side)).ToList();
        return onSide.Count > 0 ? onSide : good;
    }

    /// <summary>How far an element is from where he said (lower is better); same row counts most.</summary>
    private static double Cost(UiElement e, UiElement a, UiElement? b, string relation)
    {
        var (ex, ey) = Center(e.Rect);
        var (ax, ay) = Center(a.Rect);
        var sameRow = Math.Min(e.Rect.Bottom, a.Rect.Bottom) - Math.Max(e.Rect.Top, a.Rect.Top) > -6;
        var dx = Math.Max(0, Math.Max(a.Rect.Left - e.Rect.Right, e.Rect.Left - a.Rect.Right));
        var dy = Math.Max(0, Math.Max(a.Rect.Top - e.Rect.Bottom, e.Rect.Top - a.Rect.Bottom));
        switch (relation)
        {
            case "left" when ex > ax: return double.MaxValue;
            case "right" when ex < ax: return double.MaxValue;
            case "above" when ey > ay: return double.MaxValue;
            case "below" when ey < ay: return double.MaxValue;
            case "between" when b is not null:
            {
                var (bx, by) = Center(b.Rect);
                if (Math.Abs(ay - by) > 10)
                {
                    // One above the other (a heading, then an item): between them going down, close to them across.
                    if (ey < Math.Min(ay, by) - 12 || ey > Math.Max(ay, by) + 12) return double.MaxValue;
                    var across = Math.Min(Math.Max(0, Math.Max(a.Rect.Left - e.Rect.Right, e.Rect.Left - a.Rect.Right)),
                                          Math.Max(0, Math.Max(b.Rect.Left - e.Rect.Right, e.Rect.Left - b.Rect.Right)));
                    return Math.Abs(ey - (ay + by) / 2) * 0.5 + across;
                }
                // Side by side: between them going across.
                if (ex < Math.Min(ax, bx) - 12 || ex > Math.Max(ax, bx) + 12) return double.MaxValue;
                return Math.Abs(ex - (ax + bx) / 2) * 0.5 + Math.Abs(ey - (ay + by) / 2) * 2;
            }
        }
        // Near: on the same row and close beats close in a straight line; a box usually sits just left of its text.
        var cost = (sameRow ? 0 : 200) + dx + 3 * dy;
        if (sameRow && ex < ax) cost -= 10;
        return cost;
    }

    private static (double X, double Y) Center(Desktop.ScreenRect r) => ((r.Left + r.Right) / 2.0, (r.Top + r.Bottom) / 2.0);

    private static bool Small(UiElement e) => e.Rect.Width <= 48 && e.Rect.Height <= 48;

    private static int Score(string key, string name)
    {
        var n = UiElements.NameKey(name);
        if (n.Length == 0) return 0;
        if (n.Contains(key, StringComparison.Ordinal)) return key.Length >= 6 || n.Length <= key.Length + 6 ? 95 : 75;
        return UiElements.NameScore(key, name);
    }

    /// <summary>
    /// The anchor's words found in a name, as a score: "principle of biology" is in "PRINCIPLES OF BIOLOGY: CELLS" (a
    /// plural, a misheard ending), "grades posting" in "Announcement Grades posting and happy break".
    /// </summary>
    private static int WordScore(string anchor, string name)
    {
        static List<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9]+").Select(m => m.Value)
            .Where(w => w.Length >= 3 && w is not ("the" or "and" or "for" or "with")).ToList();
        var want = Words(anchor);
        if (want.Count == 0) return 0;
        var have = Words(name);
        static string Stem(string w) => w.Length > 4 && w.EndsWith('s') ? w[..^1] : w;
        bool Has(string w) => have.Any(h => Stem(h) == Stem(w) || h.Length >= 5 && w.Length >= 5 && h.StartsWith(w[..5], StringComparison.Ordinal));
        var found = want.Count(Has);
        if (found == 0) return 0;
        if (want.Count >= 2 && found < 2)
        {
            // Half heard right ("great posting" for "Grades posting"): enough when the long, telling word is the one heard.
            var longest = want.OrderByDescending(w => w.Length).First();
            return found * 2 >= want.Count && longest.Length >= 6 && Has(longest) ? 62 : 0;
        }
        return (int)Math.Round(100.0 * found / want.Count * 0.9);
    }

    private static string KindOf(string word) => word switch
    {
        _ when word.Contains("box") || word.Contains("square") || word.Contains("tick") => "box",
        _ when word.Contains("button") => "button",
        _ when word.Contains("link") => "link",
        _ when word.Contains("toggle") || word.Contains("switch") => "toggle",
        _ when word.Contains("icon") || word.Contains("arrow") || word.Contains("dot") => "icon",
        _ => "box",
    };

    private static string[] Kinds(string kind) => kind switch
    {
        "box" => ["checkbox"],
        "button" => ["button", "split button"],
        "link" => ["link"],
        "toggle" => ["checkbox", "button"],
        _ => ["button", "link", "checkbox"],
    };


    [GeneratedRegex(@"^(?:(?:small|little|tiny|empty|white|blank|grey|gray|square|round|clickable|clickables|collectible|collectable|click|checkable|tickable|unchecked|unticked|ticked|checked|selectable|tiny little|itty)\s+)*(?<kind>check\s?box|tick\s?box|click\s?box|box|square|button|link|toggle|switch|icon|arrow|dot)\s+(?:that(?:'s| is)\s+|which is\s+|it's\s+|is\s+|right\s+)?(?<rel>(?:just\s+)?(?:near|next to|beside|by|for|of|on|at|close to|left of|left on|to the left of|on the left of|right of|right on|to the right of|on the right of|above|over|below|under|underneath|before|after|between|in between))\s+(?<anchor>.{2,80})$")]
    private static partial Regex Words();

    [GeneratedRegex(@"^(?:(?:small|little|tiny|empty|white|blank|grey|gray|square|round|clickable|clickables|collectible|collectable|click|checkable|tickable|unchecked|unticked|ticked|checked|selectable|tiny little|itty)\s+)*(?:check\s?box(?:es)?|tick\s?box(?:es)?|click\s?box|box(?:es)?)$")]
    private static partial Regex Alone();

    /// <summary>Where a box phrase starts in a clause: not a search box, text box, chat box or an inbox.</summary>
    [GeneratedRegex(@"(?<!\b(?:search|text|chat|message|input|address|comment|combo|list|drop|dropdown|dialog|tool|sand|lunch|mail|post|jukebox|answer|reply|name|email|password|edit|entry|query|find)\s)(?<!\b(?:search|text|chat|message|input|address|comment|combo|list|drop|dropdown|dialog|tool|answer|reply|name|email|password|edit|entry|query|find)\s(?:small|little|tiny|empty|white|blank|grey|gray|square|round|clickable|clickables|collectible|collectable|click|checkable|tickable|unchecked|unticked|ticked|checked|selectable|tiny little|itty)\s)\b(?:(?:the|a|an|that|this|one)\s+)?(?:(?:small|little|tiny|empty|white|blank|grey|gray|square|round|clickable|clickables|collectible|collectable|click|checkable|tickable|unchecked|unticked|ticked|checked|selectable|tiny little|itty)\s+)*(?:check\s?box(?:es)?|tick\s?box(?:es)?|click\s?box|box(?:es)?)\b")]
    private static partial Regex Phrase();
}
