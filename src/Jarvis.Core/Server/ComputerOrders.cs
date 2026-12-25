using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>
/// The wider orders for a computer: places on the screen, several windows at once, saved layouts, workspaces, buttons in a window, the
/// browser and the clipboard. Structure, like <see cref="ContextOrders"/>, which calls this first; what "it" or "both" mean is worked out there.
/// </summary>
public static partial class ComputerOrders
{
    private static readonly TargetRef Nothing = new(RefKind.None);
    private static ContextOrder Act(DesktopKind kind, TargetRef? target = null, string value = "") => new(OrderVerb.Act, kind, target ?? Nothing, value);

    /// <summary>Lower case and without courtesies, but with the commas (they part a list of apps).</summary>
    private static string Plain(string request)
    {
        var t = Regex.Replace(request.ToLowerInvariant().Replace('’', '\''), @"[^\p{L}\p{N}\s',.:/%&?=_~#+×÷−-]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim().TrimEnd('.', '?', ',', ' ');
        t = Courtesy().Replace(t, "");
        return Ending().Replace(t, "").Trim();
    }

    public static ContextOrder? Parse(string request)
    {
        var t = Plain(request);
        if (t.Length == 0) return null;
        return Layouts(t) ?? Workspaces(t) ?? Several(t) ?? Tabs(t, request) ?? Clip(t, request) ?? Screen(t, request) ?? Spots(t);
    }

    // ------------------------------------------------------------ layouts and workspaces

    private static ContextOrder? Layouts(string t)
    {
        if (AllBack().IsMatch(t)) return Act(DesktopKind.AllBack);
        if (ListLayouts().IsMatch(t)) return Act(DesktopKind.ListLayouts);
        if (Save().Match(t) is { Success: true } s) return Act(DesktopKind.SaveLayout, value: LayoutName(s.Groups["name"].Value));
        if (Forget().Match(t) is { Success: true } f) return Act(DesktopKind.ForgetLayout, value: LayoutName(f.Groups["name"].Value));
        if (Restore().Match(t) is { Success: true } r && !Number().IsMatch(r.Groups["name"].Value)) return Act(DesktopKind.RestoreLayout, value: LayoutName(r.Groups["name"].Value));
        return null;
    }

    private static string LayoutName(string spoken)
    {
        var n = Regex.Replace(spoken.Trim(), @"^(?:(?:as|called|named|my|the|a)\s+)+", "");
        return Regex.Replace(n, @"^(?:as|called|named|my|the|a|this|saved|usual|normal|current|window)$", "").Trim();
    }

    private static ContextOrder? Workspaces(string t)
    {
        if (ToWorkspace().Match(t) is { Success: true } m) return Act(DesktopKind.ToWorkspace, ContextOrders.Point(m.Groups["what"].Value), Which(m));
        return GoWorkspace().Match(t) is { Success: true } g ? Act(DesktopKind.Workspace, value: Which(g)) : null;
        static string Which(Match m) => m.Groups["which"].Value switch
        {
            "first" or "one" or "1st" => "1", "second" or "two" or "2nd" => "2", "third" or "three" or "3rd" => "3", "fourth" or "four" => "4", "last" => "previous", var w => w,
        };
    }

    // ------------------------------------------------------------ several windows

    private static ContextOrder? Several(string text)
    {
        var t = Regex.Replace(Placement.NumbersToDigits(text), @"^(?:i(?: would|'d)?\s+(?:need|want|like)(?: to (?:see|have))?|give me|let me (?:have|see))\s+", "put ");
        var how = "";
        if (Ratio().Match(t) is { Success: true } r)
        {
            how = ":" + string.Join(',', r.Groups["n"].Captures.Select(c => c.Value));
            t = Regex.Replace(t.Remove(r.Index, r.Length), @"\s+", " ").Trim(' ', ',');
        }
        var m = Beside().Match(t);
        if (!m.Success) m = Split().Match(t);
        if (!m.Success) m = Tile().Match(t);
        if (!m.Success && NextTo().Match(t) is { Success: true } n)
            return Act(DesktopKind.Arrange, List($"{n.Groups["a"].Value}, {n.Groups["b"].Value}"), "columns" + how);
        if (!m.Success) return null;
        if (List(m.Groups["who"].Value) is not { } who) return null;
        var shape = m.Groups["shape"].Value;
        var rows = shape.Contains("top of") || shape.Contains("above") || shape.Contains("rows") || shape.Contains("stack");
        return Act(DesktopKind.Arrange, who, (rows ? "rows" : shape.Contains("grid") || shape.Length == 0 && how.Length == 0 && !Split().IsMatch(t) ? "grid" : "columns") + how);
    }

    /// <summary>"Firefox, Files and the calculator" → those three; "both", "everything" keep their meaning.</summary>
    private static TargetRef? List(string who)
    {
        var parts = Regex.Split(who.Trim(), @"\s*(?:,\s*and|,|\band\b|\bwith\b|&)\s*").Where(p => p.Length > 0).ToList();
        if (parts.Count == 0) return new(RefKind.Both);
        if (parts.Count > 6 || parts.Skip(1).Any(p => OrderWord().IsMatch(p))) return null; // "… and put them": another order, not an app
        if (parts.Count == 1) return ContextOrders.Point(parts[0]) is { Kind: RefKind.Both or RefKind.All } all ? all : null;
        var names = parts.Select(ContextOrders.Point).ToList();
        if (names.Any(n => n.Kind is not (RefKind.Named or RefKind.It or RefKind.This))) return null;
        return new(RefKind.Several, string.Join('|', names.Select(n => n.Kind == RefKind.Named ? n.Name : "it")));
    }

    // ------------------------------------------------------------ a spot, a size

    private static ContextOrder? Spots(string t)
    {
        if (Sized().Match(t) is { Success: true } z)
        {
            var by = z.Groups["n"].Success ? " " + z.Groups["n"].Value : z.Groups["bit"].Success ? " 10" : z.Groups["lot"].Success ? " 40" : "";
            var way = z.Groups["how"].Value switch { "larger" => "bigger", "thinner" => "narrower", var h => h };
            // Plain "bigger" and "smaller" have meant maximize and normal size here all along; ContextOrders and the dialog keep that.
            if (way is "bigger" or "smaller" && by.Length == 0) return null;
            return Act(DesktopKind.Place, ContextOrders.Point(z.Groups["what"].Value), "~" + way + by);
        }
        if (Nudge().Match(t) is { Success: true } u)
            return Act(DesktopKind.Place, ContextOrders.Point(u.Groups["what"].Value), "~" + u.Groups["way"].Value + (u.Groups["lot"].Success ? " 40" : ""));
        if (Put().Match(t) is not { Success: true } m) return null;
        // The longest ending that is only a place: "put the text editor on the top right" → the text editor, top right.
        var words = m.Groups["rest"].Value.Split(' ');
        for (var i = 0; i < words.Length && !(i > 0 && words[i - 1] is "and" or "then"); i++) // past an "and" it's another order
            if (Placement.Spot(string.Join(' ', words.Skip(i))) is not null && (i == 0 || SpotStart().IsMatch(words[i])))
                return Act(DesktopKind.Place, ContextOrders.Point(string.Join(' ', words.Take(i))), string.Join(' ', words.Skip(i)));
        return null;
    }

    /// <summary>The part after "and" with no verb of its own: "put Firefox on the left and Files on the right".</summary>
    public static ContextOrder? SpotOnly(string part) => Parse("put " + part) is { Kind: DesktopKind.Place, Target.Kind: RefKind.Named } p ? p : null;

    /// <summary>"Open Firefox on the left" → "open Firefox", "put it on the left".</summary>
    public static (string Open, string Spot)? OpenAt(string part)
    {
        var t = Plain(part);
        if (OpenWord().Match(t) is not { Success: true } o) return null;
        return Parse("put " + t[o.Length..]) is { Kind: DesktopKind.Place, Target: { Kind: RefKind.Named } name } p && !p.Value.StartsWith('~') ? ($"open {name.Name}", $"put it {p.Value}") : null;
    }

    // ------------------------------------------------------------ the browser

    public static readonly IReadOnlyDictionary<string, string> Sites = new Dictionary<string, string>
    {
        ["youtube"] = "https://www.youtube.com", ["google"] = "https://www.google.com", ["gmail"] = "https://mail.google.com", ["github"] = "https://github.com", ["netflix"] = "https://www.netflix.com",
        ["whatsapp"] = "https://web.whatsapp.com", ["chatgpt"] = "https://chatgpt.com", ["claude"] = "https://claude.ai", ["reddit"] = "https://www.reddit.com", ["twitter"] = "https://x.com",
        ["facebook"] = "https://www.facebook.com", ["instagram"] = "https://www.instagram.com", ["amazon"] = "https://www.amazon.com", ["wikipedia"] = "https://www.wikipedia.org",
        ["google maps"] = "https://maps.google.com", ["google drive"] = "https://drive.google.com",
    };

    private static ContextOrder? Tabs(string t, string request)
    {
        string? key = NewTab().IsMatch(t) ? "new_tab" : CloseTab().IsMatch(t) ? "close_tab" : ReopenTab().IsMatch(t) ? "reopen_tab" : NextTab().IsMatch(t) ? "next_tab" : PreviousTab().IsMatch(t) ? "previous_tab"
            : GoBack().IsMatch(t) ? "back" : GoForward().IsMatch(t) ? "forward" : Reload().IsMatch(t) ? "reload" : null;
        if (key is not null) return Act(DesktopKind.Browser, value: key);
        if (TabCalled().Match(t) is { Success: true } tab) return Act(DesktopKind.Browser, value: "tab:" + tab.Groups["name"].Value);
        if (Visit().Match(t) is { Success: true } v)
        {
            // The address as he wrote it: paths can be case-sensitive.
            var at = request.IndexOf(v.Groups["url"].Value, StringComparison.OrdinalIgnoreCase);
            if (Address(at < 0 ? v.Groups["url"].Value : request.Substring(at, v.Groups["url"].Length)) is { } url) return Act(DesktopKind.Browser, value: "url:" + url);
        }
        if (Search().Match(t) is { Success: true } s)
            return Act(DesktopKind.Browser, value: "url:" + (s.Groups["on"].Value == "youtube" ? "https://www.youtube.com/results?search_query=" : "https://www.google.com/search?q=") + Uri.EscapeDataString(s.Groups["q"].Value));
        return null;
    }

    /// <summary>A web address he may open: http or https only, never file: or a script.</summary>
    public static string? Address(string text)
    {
        var t = text.Trim().TrimEnd('.', ',');
        if (!t.Contains("://")) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Contains('.') && u.UserInfo.Length == 0 ? u.AbsoluteUri : null;
    }

    public static bool IsBrowser(string appId) => Browsers().IsMatch(appId);
    public static bool IsTerminal(string appId) => Terminals().IsMatch(appId);

    // ------------------------------------------------------------ the clipboard, the keyboard's usual words

    private static ContextOrder? Clip(string t, string request)
    {
        if (ClipboardRead().IsMatch(t)) return Act(DesktopKind.ReadClipboard);
        if (ClipboardClear().IsMatch(t)) return Act(DesktopKind.SetClipboard);
        if (ClipboardSet().Match(request.Trim()) is { Success: true } c) return Act(DesktopKind.SetClipboard, value: c.Groups["text"].Value.Trim('"', '“', '”'));
        string? keys = t switch
        {
            "copy" or "copy it" or "copy this" or "copy that" or "copy the text" or "copy the selection" or "copy the selected text" => "copy",
            "paste" or "paste it" or "paste that" or "paste it here" or "paste here" => "paste",
            "cut" or "cut it" or "cut this" or "cut that" => "ctrl+x",
            "select all" or "select everything" or "select all the text" or "select all of it" => "ctrl+a",
            "save the file" or "save this file" or "save the document" or "save it" or "save my work" => "ctrl+s",
            _ => null,
        };
        return keys is null ? null : Act(DesktopKind.Press, value: keys);
    }

    // ------------------------------------------------------------ what's in a window

    private static ContextOrder? Screen(string t, string request)
    {
        if (Read().IsMatch(t)) return Act(DesktopKind.ReadScreen);
        if (Sideways().Match(t) is { Success: true } s) return Act(s.Groups["way"].Value == "left" ? DesktopKind.ScrollLeft : DesktopKind.ScrollRight);
        if (Drag().Match(t) is { Success: true } d && Placement.Spot(d.Groups["to"].Value) is null && !ScreenWord().IsMatch(d.Groups["to"].Value))
            return Act(DesktopKind.Drag, new(RefKind.Named, d.Groups["what"].Value), d.Groups["to"].Value);
        var m = Click().Match(t);
        if (!m.Success) m = PressButton().Match(t);
        if (!m.Success) return null;
        var what = Regex.Replace(m.Groups["what"].Value.Trim(), @"^(?:here|there|it|now|the mouse|once)$", "");
        var kind = m.Groups["double"].Success ? DesktopKind.DoubleClick : m.Groups["right"].Success ? DesktopKind.RightClick : DesktopKind.Click;
        return Act(kind, what.Length == 0 ? Nothing : new(RefKind.Named, what));
    }

    /// <summary>A question about what the window in front says: the model answers from its text, and gets no tools while it reads it.</summary>
    public static bool AsksAboutScreen(string request) => AboutScreen().IsMatch(Plain(request));

    /// <summary>Buttons that can't be taken back once pressed: he is asked first.</summary>
    public static bool Risky(string label) => RiskyLabel().IsMatch(label);

    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay|please|jarvis|um|uh|so|well|now|then|and|alright|just|quickly|let's|go ahead and|i need you to|i want you to|i'd like you to|(?:can|could|would|will) you(?: please)?|would you mind)[\s,]+)+")]
    private static partial Regex Courtesy();
    [GeneratedRegex(@"(?:[\s,]+(?:please|for me|now|right now|thanks|thank you|jarvis|sir))+$")]
    private static partial Regex Ending();

    [GeneratedRegex(@"^(?:put|set|bring|get|move|change)\s+(?:everything|all(?: of)?(?: it| them| the windows| my windows)?|(?:the|my) windows)\s+back(?:\s+(?:to\s+)?(?:the way|how|where|like|as)\s+(?:it|they|things|everything)\s+(?:was|were)(?:\s+before)?)?$|^(?:put|set)\s+(?:everything|all of it|the windows|my windows)\s+(?:the way|how|where|like|as)\s+(?:it|they)\s+(?:was|were)(?:\s+before)?$|^restore\s+(?:everything|all|(?:all\s+)?(?:the |my )?windows|(?:the |my |all )*(?:previous |last |old |earlier )*(?:window )?positions|(?:the |my )?(?:previous|last|old|earlier) (?:layout|arrangement))$|^undo\s+(?:everything|all(?: of)?(?: it| that)?)$")]
    private static partial Regex AllBack();
    [GeneratedRegex(@"^(?:what|which|list|show me|tell me)\s+(?:are\s+)?(?:my\s+|the\s+|all\s+)*(?:saved\s+)?(?:layouts|workspaces|setups)(?:\s+(?:do i have|have i saved|are saved|are there|you know|did i save))?$")]
    private static partial Regex ListLayouts();
    [GeneratedRegex(@"^(?:save|remember|store|keep)\s+(?:(?:this|the|my|these|current|window)\s+)*(?:layout|arrangement|workspace|setup|set-up|desktop|windows|positions)(?<name>(?:\s+(?:as|called|named))(?:\s+[\w'-]+){1,5}?)?(?:\s+(?:layout|workspace|setup|arrangement))?$|^(?:save|remember|store|keep)\s+(?:this|it)\s+as\s+(?<name>(?:[\w'-]+\s+){1,5}?)(?:layout|workspace|setup|arrangement)$")]
    private static partial Regex Save();
    [GeneratedRegex(@"^(?:forget|delete|remove)\s+(?:my|the)\s+(?<name>.+?)\s+(?:layout|workspace|setup|arrangement)$")]
    private static partial Regex Forget();
    [GeneratedRegex(@"^(?:prepare|restore|load|open|open up|bring back|bring up|set up|get|start|switch to|go to|use|apply|arrange)\s+(?:my|the|our)\s+(?<name>(?:[\w'-]+\s+){0,4}?)(?:layout|workspace|setup|set-up|arrangement|environment)(?:\s+(?:ready|back|up))*$")]
    private static partial Regex Restore();
    [GeneratedRegex(@"^\s*(?:next|previous|last|other|first|second|third|fourth|\d)\s*$")]
    private static partial Regex Number();

    private const string Space = @"(?:the\s+)?(?:(?<which>next|previous|last|first|second|third|fourth|1st|2nd|3rd)\s+(?:workspace|virtual desktop|desktop)|(?:workspace|virtual desktop|desktop)\s+(?:number\s+)?(?<which>\d|one|two|three|four))$";
    [GeneratedRegex(@"^(?:move|send|put|take)\s+(?<what>.+?)\s+(?:to|on|onto)\s+" + Space)]
    private static partial Regex ToWorkspace();
    [GeneratedRegex(@"^(?:(?:go|switch|change|move|jump)(?:\s+(?:over|back))?\s+to\s+|show(?:\s+me)?\s+|take me to\s+)?" + Space)]
    private static partial Regex GoWorkspace();

    [GeneratedRegex(@"\s*\b(?:(?:at|in|with|on|as)\s+)?(?:a\s+)?(?<n>\d{2})(?:\s*(?:/|:|-|to|by|percent|%|,|and)?\s*(?<n>\d{2})){1,3}\s*(?:percent|%)?(?:\s+(?:split|ratio|layout))?\b")]
    private static partial Regex Ratio();
    [GeneratedRegex(@"^(?:(?:put|place|arrange|set|show|tile|snap|have|line up|get|move|open)\s+(?:up\s+)?)?(?<who>.*?)\s*\b(?<shape>side by side|next to each other|beside each other|(?:in|into|as) (?:(?:two|three|four|2|3|4) )?columns|(?:in|into|as) (?:(?:two|three|four|2|3|4) )?rows|in a row|(?:in|into|as) a grid|on top of each other|(?:one )?above (?:the other|each other)|stacked)$")]
    private static partial Regex Beside();
    [GeneratedRegex(@"^(?:split|share|divide)\s+(?:the |my )?(?:screen|desktop|monitor)\s+(?:between|with|for|among|across)\s+(?<who>.+?)(?<shape>)$")]
    private static partial Regex Split();
    [GeneratedRegex(@"^(?:arrange|tile|organi[sz]e|tidy(?: up)?|line up)\s+(?<who>.+?)(?<shape>)$")]
    private static partial Regex Tile();
    [GeneratedRegex(@"^(?:put|place|move|open|show|snap)\s+(?<a>.+?)\s+(?:right\s+)?(?:next to|beside|alongside)\s+(?<b>.+)$")]
    private static partial Regex NextTo();

    [GeneratedRegex(@"^(?:make|get)\s+(?<what>.+?)\s+(?:(?<bit>a bit|a little|slightly|a little bit)\s+|(?<lot>a lot|much)\s+)?(?:(?<n>\d{1,2})\s*(?:percent|%)\s+)?(?<how>bigger|larger|smaller|wider|narrower|thinner|taller|shorter)(?:\s+(?:by\s+)?(?<n>\d{1,2})\s*(?:percent|%)|\s+(?<bit>a bit|a little))?$")]
    private static partial Regex Sized();
    [GeneratedRegex(@"^(?:move|shift|nudge|push|slide)\s+(?<what>.+?)\s+(?:(?:a bit|a little|slightly|a little bit|(?<lot>a lot|further|more))\s+)(?:to the\s+)?(?<way>left|right|up|down)$|^(?:move|shift|nudge|push|slide)\s+(?<what>.+?)\s+(?:to the\s+)?(?<way>left|right|up|down)\s+(?:a bit|a little|slightly|a little bit|(?<lot>a lot|further|more))$")]
    private static partial Regex Nudge();
    [GeneratedRegex(@"^(?:put|move|place|snap|send|shift|drag|dock|stick|throw|set|position|slide)\s+(?<rest>.+)$")]
    private static partial Regex Put();
    [GeneratedRegex(@"^(?:on|to|in|at|into|onto|over|left|right|top|bottom|center|centre)$")]
    private static partial Regex SpotStart();
    [GeneratedRegex(@"^(?:open|close|launch|start|put|place|move|make|arrange|bring|switch|minimi[sz]e|maximi[sz]e|show|snap|tile|split)\s")]
    private static partial Regex OrderWord();
    [GeneratedRegex(@"^(?:open|launch|start)(?:\s+up)?\s+")]
    private static partial Regex OpenWord();

    [GeneratedRegex(@"^(?:open\s+|make\s+|give me\s+)?(?:a |another )?new\s+tab$|^open\s+(?:a|another)\s+tab$")]
    private static partial Regex NewTab();
    [GeneratedRegex(@"^(?:close|shut)\s+(?:the |this |that |current )*(?:browser )?tab$")]
    private static partial Regex CloseTab();
    [GeneratedRegex(@"^(?:reopen|bring back|restore|open)\s+(?:the |that |my |last )*(?:closed )?tab(?:\s+(?:again|i (?:just )?closed|you (?:just )?closed))?$")]
    private static partial Regex ReopenTab();
    [GeneratedRegex(@"^(?:(?:go|switch|move)\s+to\s+)?(?:the\s+)?next\s+tab$")]
    private static partial Regex NextTab();
    [GeneratedRegex(@"^(?:(?:go|switch|move)\s+(?:back\s+)?to\s+)?(?:the\s+)?(?:previous|last)\s+tab$")]
    private static partial Regex PreviousTab();
    [GeneratedRegex(@"^go\s+back\s+(?:a|one|to the (?:previous|last))\s+page$|^(?:the\s+)?(?:previous|last)\s+page$")]
    private static partial Regex GoBack();
    [GeneratedRegex(@"^go\s+forward(?:\s+(?:a|one)\s+page)?$|^next\s+page$")]
    private static partial Regex GoForward();
    [GeneratedRegex(@"^(?:refresh|reload)(?:\s+(?:it|the page|this page|the tab|this tab|the browser|the website|the site))?$")]
    private static partial Regex Reload();
    [GeneratedRegex(@"^(?:switch|go|jump|move)\s+(?:back\s+)?to\s+(?:the |my )?(?<name>.+?)\s+tab$|^(?:show|open)\s+(?:me\s+)?(?:the |my )(?<name>.+?)\s+tab$")]
    private static partial Regex TabCalled();
    [GeneratedRegex(@"^(?:go to|open|open up|visit|browse to|take me to|pull up|load|show me)\s+(?:the (?:website|site|page)\s+)?(?<url>https?://\S+|(?:[\w-]+\.)+(?:com|org|net|io|ai|dev|edu|gov|co|uk|tv|me|app|kw|info|gg|xyz)(?:/\S*)?)$")]
    private static partial Regex Visit();
    [GeneratedRegex(@"^(?:search|look)\s+(?:(?:on |the )?(?<on>google|youtube|web|internet|online)\s+)?(?:for|up)\s+(?<q>.+?)(?:\s+(?:on|in)\s+(?:the\s+)?(?<on>google|youtube|web|internet|browser))$|^(?:search)\s+(?:on |the )?(?<on>google|youtube|web|internet|online)\s+for\s+(?<q>.+)$|^google\s+(?!chrome|maps|drive|docs)(?<q>.+)$")]
    private static partial Regex Search();
    [GeneratedRegex(@"firefox|chrom|brave|epiphany|vivaldi|opera|librewolf|msedge|microsoft-edge", RegexOptions.IgnoreCase)]
    private static partial Regex Browsers();
    [GeneratedRegex(@"ptyxis|terminal|console|konsole|kitty|alacritty|wezterm|ghostty", RegexOptions.IgnoreCase)]
    private static partial Regex Terminals();

    [GeneratedRegex(@"^(?:what(?:'s| is)|read(?: me)?|show me|tell me what(?:'s| is))\s+(?:on\s+|in\s+)?(?:the |my )?clipboard$|^what did i (?:just )?copy$")]
    private static partial Regex ClipboardRead();
    [GeneratedRegex(@"^(?:clear|empty|wipe)\s+(?:the |my )?clipboard$")]
    private static partial Regex ClipboardClear();
    [GeneratedRegex(@"^(?:(?:please|jarvis|can you|could you)[\s,]+)*(?:copy|put)\s+(?<text>.+?)\s+(?:to|on|onto|in|into)\s+(?:the |my )?clipboard[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClipboardSet();

    [GeneratedRegex(@"^(?:what(?:'s| is)\s+(?:on|happening on|showing on|in)\s+(?:my |the |this )?(?:screen|window|page|dialog(?: box)?)(?:\s+(?:right now|now))?|what am i looking at|(?:read|describe)(?:\s+me)?\s+(?:out\s+)?(?:my |the |this )?(?:screen|window|page|dialog(?: box)?)|what (?:buttons|options|links|controls)\s+(?:are (?:there|on (?:the )?screen|in this window)|can i (?:click|press)|do you see|can you see)|look at (?:my |the |this )?(?:screen|window|page))$")]
    private static partial Regex Read();
    [GeneratedRegex(@"\b(?:what|which|who|why|how|when|where|is|does|do|summari[sz]e|explain|tell)\b.*\b(?:on|in|at|from|about|of)?\s*(?:my|the|this|that)\s+(?:screen|page|dialog|error|error message|message on (?:my|the) screen|window)\b|^(?:summari[sz]e|explain) (?:this|that)$")]
    private static partial Regex AboutScreen();
    [GeneratedRegex(@"^scroll\s+(?:to the\s+)?(?<way>left|right)(?:\s+(?:a bit|a little|more))?$")]
    private static partial Regex Sideways();
    [GeneratedRegex(@"^drag\s+(?:the\s+)?(?<what>.+?)\s+(?:and drop it\s+)?(?:to|onto|into|on|over)\s+(?:the\s+)?(?<to>.+)$")]
    private static partial Regex Drag();
    [GeneratedRegex(@"\b(?:screen|monitor|display|tv|workspace)\b")]
    private static partial Regex ScreenWord();
    [GeneratedRegex(@"^(?:(?<double>double)[\s-]?|(?<right>right)[\s-]?|left[\s-]?)?click(?:\s+on)?(?:\s+(?:the\s+)?(?<what>.+?))?$")]
    private static partial Regex Click();
    [GeneratedRegex(@"^(?:press|hit|push|tap|select|choose|tick|check|activate)\s+(?:on\s+)?(?:the\s+)?(?<what>.+?\s+(?:button|link|menu|checkbox|check box|option|icon|switch|tab|item))$")]
    private static partial Regex PressButton();
    [GeneratedRegex(@"\b(?:delete|remove|erase|format|wipe|discard|don't save|uninstall|install|buy|pay|purchase|order now|place order|checkout|subscribe|send|post|publish|submit|transfer|confirm|sign out|log out|shut ?down|power off|restart|reset|empty|quit|overwrite|replace|agree|accept)\b|حذف|شراء|ارسال|إرسال|دفع", RegexOptions.IgnoreCase)]
    private static partial Regex RiskyLabel();
}
