using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Screen;

/// <summary>Which element "the first profile" means, and the row it was counted in (for the log and the reply).</summary>
public sealed record NthPick(UiElement? Pick, IReadOnlyList<UiElement> Group, string Note);

/// <summary>
/// "The first profile", "the last account", "the second one from the left": a position among things of one kind
/// in a window, counted the way they're laid out (left to right, then the next row down). Steam's "Who's playing?"
/// screen is the case it was built for: the profiles run left to right and the "Add Account" (+) tile comes after
/// the last one, so the + is never counted as a profile.
/// </summary>
public static partial class Positions
{
    /// <summary>
    /// "final exam for bye" → "final exam": a thing said with what it's for ("for", "from", "in", "on" and a few
    /// words). Null when there's nothing to drop.
    /// </summary>
    public static string? WithoutQualifier(string thing)
    {
        var m = Qualifier().Match(thing.Trim());
        return m.Success && m.Groups["core"].Value.Trim().Length >= 3 ? m.Groups["core"].Value.Trim() : null;
    }

    [GeneratedRegex(@"^(?<core>.+?)\s+(?:for|from|in|on)\s+[\w.'-]+(?:\s+[\w.'-]+){0,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex Qualifier();

    /// <summary>The ordinal words, as a regex piece (longest first so "second to last" wins over "second").</summary>
    public const string Words =
        @"(?:(?:second|third|2nd|3rd)\s+(?:to\s+|from\s+(?:the\s+)?)?last|next\s+to\s+(?:the\s+)?last|penultimate|very\s+first|very\s+last|left\s*most|right\s*most|far\s+left|far\s+right" +
        @"|first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|last|final|\d{1,2}(?:st|nd|rd|th)|number\s+\d{1,2})";

    private static readonly Dictionary<string, int> Ordinals = new()
    {
        ["first"] = 1, ["second"] = 2, ["third"] = 3, ["fourth"] = 4, ["fifth"] = 5, ["sixth"] = 6, ["seventh"] = 7,
        ["eighth"] = 8, ["ninth"] = 9, ["tenth"] = 10, ["last"] = -1, ["final"] = -1, ["penultimate"] = -2,
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10,
        ["leftmost"] = 1, ["rightmost"] = -1, ["farleft"] = 1, ["farright"] = -1,
    };

    /// <summary>
    /// A position from a word: "first" → 1, "3rd" → 3, "number 4" → 4, "last" → -1, "second to last" → -2.
    /// Negative counts from the end. Null when it isn't a position.
    /// </summary>
    public static int? Parse(string? word)
    {
        if (string.IsNullOrWhiteSpace(word)) return null;
        var w = Regex.Replace(word.ToLowerInvariant().Trim().TrimEnd('.', '!', '?'), @"^(?:the|very|number|no\.?|#)\s*", "").Trim();
        w = Regex.Replace(w, @"\s+(?:one|1)$", "").Trim();
        if (Regex.Match(w, @"^(?<n>second|third|2nd|3rd)\s+(?:to\s+|from\s+(?:the\s+)?)?last$") is { Success: true } fromEnd)
            return fromEnd.Groups["n"].Value is "second" or "2nd" ? -2 : -3;
        if (Regex.IsMatch(w, @"^next\s+to\s+(?:the\s+)?last$")) return -2;
        if (Regex.IsMatch(w, @"^very\s+(first|last)$")) return w.EndsWith("first", StringComparison.Ordinal) ? 1 : -1;
        var key = Regex.Replace(w, @"[\s-]+", "");
        if (Ordinals.TryGetValue(key, out var n)) return n;
        var digits = Regex.Match(w, @"^(\d{1,2})(?:st|nd|rd|th)?$");
        return digits.Success && int.Parse(digits.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) is var d and > 0 ? d : null;
    }

    /// <summary>Says a position the way he would: 1 → "first", -1 → "last", -2 → "second to last".</summary>
    public static string Say(int position) => position switch
    {
        1 => "first", 2 => "second", 3 => "third", 4 => "fourth", 5 => "fifth", 6 => "sixth", 7 => "seventh", 8 => "eighth", 9 => "ninth", 10 => "tenth",
        -1 => "last", -2 => "second to last", -3 => "third to last",
        > 0 => $"number {position}",
        _ => $"{-position} from the end",
    };

    /// <summary>"first profile" → (1, "profile"); "the last account" → (-1, "account"); "profile number 2" → (2, "profile").</summary>
    public static (int Position, string Thing)? Split(string? thing)
    {
        var t = (thing ?? "").Trim().TrimEnd('.', '!', '?');
        if (Regex.Match(t, @"^(?:the\s+|my\s+)?(?<o>" + Words + @")\s+(?:one\s+)?(?<rest>.*)$", RegexOptions.IgnoreCase) is { Success: true } m
            && Parse(m.Groups["o"].Value) is { } p)
            return (p, CleanRest(m.Groups["rest"].Value));
        if (Regex.Match(t, @"^(?:the\s+|my\s+)?(?<o>" + Words + @")(?:\s+one)?$", RegexOptions.IgnoreCase) is { Success: true } alone
            && Parse(alone.Groups["o"].Value) is { } pa)
            return (pa, "");
        // "profile number 2", "account 3": only after a kind word, so "Black Ops 2" stays a name.
        if (Regex.Match(t, @"^(?:the\s+|my\s+)?(?<rest>.*?\b(?:" + Nouns + @")s?)\s+(?:number\s+|no\.?\s+|#)?(?<n>\d{1,2})$", RegexOptions.IgnoreCase) is { Success: true } after)
            return (int.Parse(after.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture), CleanRest(after.Groups["rest"].Value));
        return null;
    }

    /// <summary>
    /// The position he said for a kind of thing, read from his own words: "click the first profile" with the thing
    /// "profile" → 1. Catches a model that passed "Profile" and dropped the "first". Null when he said none.
    /// </summary>
    public static int? InRequest(string? request, string noun)
    {
        if (string.IsNullOrWhiteSpace(request)) return null;
        var word = LastWord(noun);
        if (word.Length < 3) return null;
        var stem = Regex.Escape(word.TrimEnd('s'));
        var r = request.ToLowerInvariant();
        if (Regex.Match(r, @"\b(?<o>" + Words + @")\s+(?:(?!and\b|then\b)[\w'-]+\s+){0,2}?" + stem + @"s?\b") is { Success: true } m && Parse(m.Groups["o"].Value) is { } p)
            return p;
        if (Regex.Match(r, @"\b" + stem + @"s?\s+(?:number\s+|no\.?\s+|#)(?<n>\d{1,2})\b") is { Success: true } n)
            return int.Parse(n.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    private const string Nouns = "profile|account|user|player|login|tile|icon|game|item|card|option|entry|row|avatar|tab|button|link";

    /// <summary>A kind of thing rather than a name: "profile", "Steam profile", "account", "tile".</summary>
    public static bool IsKindWord(string? thing) =>
        Regex.IsMatch((thing ?? "").Trim(), @"^(?:the\s+|my\s+|a\s+)?(?:steam\s+|yellow\s+|green\s+|blue\s+)?(?:" + Nouns + @")s?$", RegexOptions.IgnoreCase);

    /// <summary>"yellow profile", "Steam account", "tab": the words end in a kind of thing, not a name ("Light" in "First Light").</summary>
    public static bool EndsWithKindWord(string? words) =>
        Regex.IsMatch((words ?? "").Trim(), @"\b(?:" + Nouns + @")s?$", RegexOptions.IgnoreCase);

    /// <summary>Profiles and accounts: the tiles on a "who's playing?" or "choose an account" screen.</summary>
    public static bool IsAccountWord(string? thing) =>
        Regex.IsMatch(thing ?? "", @"\b(?:profile|account|user|player|login|avatar)s?\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// The name without the kind of thing said after it: "Dr. Lee profile" → "Dr. Lee", "Ryan's Steam account" →
    /// "Ryan". The whole thing comes back when nothing is left.
    /// </summary>
    public static string StripKindWord(string thing)
    {
        var t = thing.Trim().TrimEnd('.', '!', '?');
        var bare = Regex.Replace(t, @"(?:'s)?\s+(?:steam\s+)?(?:" + Nouns + @")s?$", "", RegexOptions.IgnoreCase);
        bare = Regex.Replace(bare, @"^(?:the|my)\s+(?:profile|account|user)\s+(?:called|named|for)\s+", "", RegexOptions.IgnoreCase);
        bare = Regex.Replace(bare, @"^(?:the|my)\s+", "", RegexOptions.IgnoreCase).Trim();
        return bare.Length >= 2 ? bare : t;
    }

    private static string CleanRest(string rest) =>
        Regex.Replace(rest.Trim(), @"\s+(?:on|in)\s+(?:the\s+)?(?:steam|screen|the screen|window|list|row)$", "", RegexOptions.IgnoreCase).Trim();

    private static string LastWord(string noun)
    {
        var words = Regex.Split(noun.Trim().ToLowerInvariant(), @"[^a-z]+").Where(w => w.Length > 0).ToArray();
        return words.Length == 0 ? "" : words[^1];
    }

    /// <summary>
    /// The add tile that marks a row of profiles: its name says account, profile, user or player ("Add Account").
    /// A bare "+" or "New" isn't enough: Claude's "New session" button once passed for Steam's + tile.
    /// </summary>
    public static bool IsAccountAddTile(string name) =>
        IsAddTile(name) && Regex.IsMatch(name, @"\b(?:account|profile|user|player|login)s?\b", RegexOptions.IgnoreCase);

    /// <summary>"Add Account", "Add a profile", "+", "New user": the tile that adds one, not one of them.</summary>
    public static bool IsAddTile(string name) =>
        Regex.IsMatch(name.Trim(), @"^(?:\+|add|new|plus|add\s+new)$|^(?:\+\s*)?(?:add|new|create)\s+(?:a\s+|an\s+|another\s+|new\s+)?(?:steam\s+)?(?:account|profile|user|player|login)s?\b", RegexOptions.IgnoreCase);

    private static bool IsWindowChrome(string name) =>
        Regex.IsMatch(name.Trim(), @"^(?:minimi[sz]e|maximi[sz]e|restore(?: down)?|close|system|help|back|forward|menu|settings|exit|cancel|ok)$", RegexOptions.IgnoreCase);

    private static bool SimilarSize(UiElement a, UiElement b, double slack)
    {
        var w = Math.Max(a.Rect.Width, b.Rect.Width);
        var h = Math.Max(a.Rect.Height, b.Rect.Height);
        return Math.Abs(a.Rect.Width - b.Rect.Width) <= slack * w && Math.Abs(a.Rect.Height - b.Rect.Height) <= slack * h;
    }

    private static int CenterY(UiElement e) => (e.Rect.Top + e.Rect.Bottom) / 2;
    private static int CenterX(UiElement e) => (e.Rect.Left + e.Rect.Right) / 2;

    private static bool Contains(ScreenRect r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    /// <summary>Left to right, then the next row down. A row is things whose middles are level (within half a tile).</summary>
    public static List<UiElement> ReadingOrder(IEnumerable<UiElement> elements)
    {
        var list = elements.OrderBy(CenterY).ToList();
        var rows = new List<List<UiElement>>();
        foreach (var e in list)
        {
            var row = rows.LastOrDefault();
            if (row is not null && Math.Abs(CenterY(e) - CenterY(row[0])) <= Math.Max(8, Math.Min(e.Rect.Height, row[0].Rect.Height) / 2))
                row.Add(e);
            else rows.Add([e]);
        }
        return rows.SelectMany(r => r.OrderBy(e => e.Rect.Left)).ToList();
    }

    /// <summary>One element per tile: a name label inside a tile's picture (or the tile inside its frame) counts once.</summary>
    private static List<UiElement> OnePerTile(IEnumerable<UiElement> elements)
    {
        var kept = new List<UiElement>();
        foreach (var e in elements.OrderByDescending(x => x.CanDo).ThenByDescending(x => x.Kind != "text").ThenByDescending(x => x.Rect.Width * x.Rect.Height))
            if (!kept.Any(k => Contains(k.Rect, CenterX(e), CenterY(e)) || Contains(e.Rect, CenterX(k), CenterY(k))))
                kept.Add(e);
        return kept;
    }

    /// <summary>Is e before the + tile in reading order (an earlier row, or the same row further left)?</summary>
    private static bool Before(UiElement e, UiElement anchor)
    {
        var tolerance = Math.Max(8, Math.Min(e.Rect.Height, anchor.Rect.Height) / 2);
        if (Math.Abs(CenterY(e) - CenterY(anchor)) <= tolerance) return CenterX(e) < CenterX(anchor);
        return CenterY(e) < CenterY(anchor);
    }

    /// <summary>
    /// The things of that kind, in the order he counts them, and the one at that position.
    /// Profiles and accounts: the tiles laid out like the "Add Account" (+) tile, before it; the + itself never counts.
    /// Tabs, buttons, links and list items: those kinds. Anything else: the biggest set of same-size, same-kind things.
    /// </summary>
    public static NthPick Nth(IReadOnlyList<UiElement> elements, string noun, int position)
    {
        var group = Group(elements, noun, out var how);
        if (group.Count == 0) return new NthPick(null, group, $"no {Plural(noun)} found ({how})");
        var index = position > 0 ? position - 1 : group.Count + position;
        var names = string.Join(", ", group.Select(e => $"\"{e.Name}\""));
        var note = $"{group.Count} {(group.Count == 1 ? Single(noun) : Plural(noun))} ({how}), left to right: {names}";
        return index >= 0 && index < group.Count ? new NthPick(group[index], group, note) : new NthPick(null, group, note);
    }

    private static string Single(string noun)
    {
        var w = LastWord(noun);
        return w.Length == 0 ? "item" : w.EndsWith('s') && w.Length > 3 ? w[..^1] : w;
    }

    private static string Plural(string noun) => Single(noun) + "s";

    private static List<UiElement> Group(IReadOnlyList<UiElement> elements, string noun, out string how)
    {
        // "the", "wait", "just": words from a sentence he broke off, not things on screen (4 Dec: "the first the")
        if (Regex.IsMatch(noun.Trim(), @"^(?:the|a|an|it|this|that|these|those|wait|just|um|uh|so|and|or|then|now|there|here)$", RegexOptions.IgnoreCase))
        {
            how = "not a thing on screen";
            return [];
        }
        var usable = elements.Where(e => !IsWindowChrome(e.Name) && e.Rect.Width >= 8 && e.Rect.Height >= 8).ToList();
        var controls = usable.Where(e => e.Kind != "text").ToList();
        if (IsAccountWord(noun))
        {
            var anchor = controls.Where(e => IsAccountAddTile(e.Name)).OrderByDescending(e => e.Rect.Width * e.Rect.Height).FirstOrDefault()
                         ?? usable.Where(e => IsAccountAddTile(e.Name)).OrderByDescending(e => e.Rect.Width * e.Rect.Height).FirstOrDefault();
            if (anchor is not null)
            {
                var others = controls.Where(e => e != anchor && !IsAddTile(e.Name)).ToList();
                // 1. Tiles the same size as the + tile, before it.
                var tiles = OnePerTile(others.Where(e => SimilarSize(e, anchor, 0.35) && Before(e, anchor)));
                how = "tiles like the add tile";
                // 2. Anything clickable level with it, before it (the + may be drawn smaller than a profile).
                if (tiles.Count == 0)
                {
                    tiles = OnePerTile(others.Where(e => e.Rect.Width >= 24 && Overlaps(e, anchor) && Before(e, anchor)));
                    how = "clickable things in the add tile's row";
                }
                // 3. The names written in that row (a picture with no name of its own, the name under it).
                if (tiles.Count == 0)
                {
                    tiles = OnePerTile(usable.Where(e => e != anchor && !IsAddTile(e.Name) && e.Kind == "text" && Near(e, anchor) && CenterX(e) < anchor.Rect.Right));
                    how = "names in the add tile's row";
                }
                if (tiles.Count > 0) return ReadingOrder(tiles);
            }
            // No "Add Account" tile: this isn't a profile screen. A list of chats or files is not a row of profiles.
            how = "no add-account tile on screen";
            return [];
        }

        var kind = Single(noun) switch
        {
            "tab" => "tab",
            "button" => "button",
            "link" => "link",
            "item" or "row" or "entry" => "list item",
            "option" => "option",
            _ => null,
        };
        if (kind is not null)
        {
            how = $"{kind}s";
            return ReadingOrder(OnePerTile(controls.Where(e => e.Kind == kind && !IsAddTile(e.Name))));
        }

        // A name, not a kind ("the second Call of Duty"): only things called that. The browser's own buttons once counted
        // as sixteen "Call of Duty"s and "Reload" was picked.
        if (!EndsWithKindWord(noun) && (noun.Trim().Contains(' ') || noun.Any(char.IsUpper) || noun.Any(char.IsDigit) || noun.Any(c => c > 127)))
        {
            var key = UiElements.NameKey(noun);
            how = $"things named \"{noun.Trim()}\"";
            return key.Length == 0 ? [] : ReadingOrder(OnePerTile(usable.Where(e =>
                UiElements.NameScore(key, e.Name) >= 70 || key.Length >= 4 && UiElements.NameKey(e.Name).Contains(key, StringComparison.Ordinal))));
        }

        // The biggest set of same-size, same-kind clickable things: tiles, cards, avatars.
        List<UiElement> best = [];
        foreach (var e in controls.Where(e => !IsAddTile(e.Name) && e.Rect.Width >= 24 && e.Rect.Height >= 24))
        {
            var set = OnePerTile(controls.Where(x => x.Kind == e.Kind && !IsAddTile(x.Name) && SimilarSize(e, x, 0.2)));
            if (set.Count > best.Count || set.Count == best.Count && set.Count > 0 && Area(set[0]) > Area(best[0])) best = set;
        }
        how = "same-size tiles";
        return best.Count >= 2 ? ReadingOrder(best) : [];
    }

    private static int Area(UiElement e) => e.Rect.Width * e.Rect.Height;

    private static bool Overlaps(UiElement e, UiElement anchor) =>
        e.Rect.Top < anchor.Rect.Bottom && e.Rect.Bottom > anchor.Rect.Top;

    /// <summary>In the + tile's band: level with it, or just under it (a name label under a picture).</summary>
    private static bool Near(UiElement e, UiElement anchor) =>
        CenterY(e) >= anchor.Rect.Top - anchor.Rect.Height / 2 && CenterY(e) <= anchor.Rect.Bottom + anchor.Rect.Height;

    /// <summary>How alike two names are, 0 to 1 (letters and digits only, case ignored).</summary>
    public static double Likeness(string a, string b)
    {
        var x = UiElements.NameKey(a);
        var y = UiElements.NameKey(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;
        var edit = 1.0 - AppNames.Levenshtein(x, y) / (double)Math.Max(x.Length, y.Length);
        var prefix = 0;
        while (prefix < Math.Min(x.Length, y.Length) && x[prefix] == y[prefix]) prefix++;
        // Speech gets the start of a name right more often than the end ("Ryan_Abbot" for "Ryan_Abbott1").
        return Math.Min(1.0, edit + Math.Min(prefix, 4) * 0.02);
    }

    /// <summary>
    /// The name in a small set (the profiles on screen) that's clearly closest to what was heard, when speech
    /// got it a little wrong. Null when none is close, or two are about as close.
    /// </summary>
    public static UiElement? Closest(IReadOnlyList<UiElement> group, string spoken)
    {
        var scored = group.Select(e => (e, Score: Likeness(spoken, e.Name))).OrderByDescending(x => x.Score).ToList();
        if (scored.Count == 0 || scored[0].Score < 0.4) return null;
        if (scored.Count > 1 && scored[0].Score - scored[1].Score < 0.15) return null;
        return scored[0].e;
    }
}
