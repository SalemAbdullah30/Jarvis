using System.Text.RegularExpressions;

namespace Jarvis.Core.Screen;

/// <summary>A thing said by where it is, not by its name: "the small box near Grades posting", "the box between A and B".</summary>
public sealed record RelativeAsk(string Kind, string Relation, string Anchor, string? Anchor2);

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
        t = Regex.Replace(t, @"^(?:where(?:'s| is)?\s+)?(?:the|a|an|that|this|one)\s+", "");
        var m = Words().Match(t);
        if (!m.Success) return null;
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
        return new RelativeAsk(kind, relation, anchor, second);
    }

    /// <summary>The element he means, or null when nothing on screen fits well enough.</summary>
    public static UiElement? Pick(IReadOnlyList<UiElement> elements, RelativeAsk ask)
    {
        var keyA = UiElements.NameKey(ask.Anchor);
        var keyB = ask.Anchor2 is null ? null : UiElements.NameKey(ask.Anchor2);
        if (keyA.Length < 2) return null;
        bool Fits(UiElement e) => Kinds(ask.Kind).Contains(e.Kind) || ask.Kind == "box" && Small(e) && e.CanDo;
        var candidates = elements.Where(Fits).ToList();
        if (candidates.Count == 0) return null;
        // A checkbox (or button) labelled with the words themselves: Canvas names its "done" box after the item.
        var labelled = candidates.Where(e => Both(ask.Anchor, keyA, e.Name) >= 70 || ask.Anchor2 is not null && Both(ask.Anchor2, keyB!, e.Name) >= 70).ToList();
        if (ask.Relation == "near" && labelled.Count > 0) return labelled.OrderByDescending(e => Both(ask.Anchor, keyA, e.Name)).First();
        var anchorA = Anchor(elements, ask.Anchor, keyA, candidates);
        if (anchorA is null) return labelled.FirstOrDefault();
        var anchorB = keyB is null ? null : Anchor(elements, ask.Anchor2!, keyB, candidates);
        UiElement? best = null;
        var bestCost = double.MaxValue;
        foreach (var e in candidates)
        {
            if (e == anchorA || e == anchorB) continue;
            var cost = Cost(e, anchorA, anchorB, ask.Relation);
            if (cost < bestCost) (best, bestCost) = (e, cost);
        }
        return bestCost < 900 ? best : null;
    }

    private static int Both(string anchor, string key, string name) => Math.Max(Score(key, name), WordScore(anchor, name));

    private static UiElement? Anchor(IReadOnlyList<UiElement> elements, string anchor, string key, List<UiElement> candidates) =>
        elements.Where(e => !candidates.Contains(e) || e.Kind is not "checkbox")
            .Select(e => (e, s: Both(anchor, key, e.Name)))
            .Where(x => x.s >= 60)
            .OrderByDescending(x => x.s).ThenBy(x => x.e.Name.Length)
            .Select(x => x.e).FirstOrDefault();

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

    [GeneratedRegex(@"^(?:(?:small|little|tiny|empty|white|blank|grey|gray|square)\s+)*(?<kind>check\s?box|tick\s?box|box|square|button|link|toggle|switch|icon|arrow|dot)\s+(?:that(?:'s| is)\s+|which is\s+|right\s+)?(?<rel>(?:just\s+)?(?:near|next to|beside|by|for|of|on|at|close to|left of|left on|to the left of|on the left of|right of|right on|to the right of|on the right of|above|over|below|under|underneath|before|after|between|in between))\s+(?<anchor>.{2,80})$")]
    private static partial Regex Words();
}
