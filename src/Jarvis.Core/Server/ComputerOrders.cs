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
        return Layouts(t) ?? Computer(t) ?? Workspaces(t) ?? Several(t) ?? Tabs(t, request) ?? Clip(t, request) ?? Screen(t, request) ?? Spots(t);
    }

    /// <summary>"Open Firefox on Ubuntu": this is Ubuntu, so the words add nothing once the rest is an order for a desktop.</summary>
    public static string Here(string request) => OnUbuntu().Match(request) is { Success: true, Index: > 0 } m && request.Remove(m.Index, m.Length) is var rest
        && (ContextOrders.ParseAll(rest).Count > 0 || Files.FileOrders.Parse(rest) is not null) ? rest : request;

    // ------------------------------------------------------------ the computer itself

    private static readonly (string Page, string Words)[] Pages =
    [
        ("wifi", "wifi wi-fi wireless"), ("bluetooth", "bluetooth"), ("sound", "sound audio"), ("display", "display displays screen monitor monitors"), ("network", "network internet vpn"),
        ("background", "background wallpaper appearance"), ("notifications", "notification notifications"), ("power", "power battery"), ("keyboard", "keyboard shortcuts"), ("mouse", "mouse touchpad"),
        ("printers", "printer printers"), ("privacy", "privacy"), ("applications", "app apps application applications"), ("universal-access", "accessibility"),
    ];

    private static ContextOrder? Computer(string t)
    {
        if (LockIt().IsMatch(t)) return Act(DesktopKind.Lock);
        if (WhatsOpen().IsMatch(t)) return Act(DesktopKind.ListWindows);
        if (Another().IsMatch(t)) return Act(DesktopKind.Browser, value: "new_window");
        if (SoundList().IsMatch(t)) return Act(DesktopKind.ListSound);
        if (SoundTo().Match(t) is { Success: true } s) return Act(DesktopKind.SetSound, value: s.Groups["to"].Value);
        if (SettingsPage().Match(t) is { Success: true } p && Pages.FirstOrDefault(x => x.Words.Split(' ').Contains(p.Groups["page"].Value)).Page is { } page) return Act(DesktopKind.Settings, value: page);
        return null;
    }

    [GeneratedRegex(@"\s+on\s+(?:the\s+|my\s+)?(?:ubuntu|linux)(?:\s+(?:desktop|machine|computer|server))?(?=[\s.!?]*$)", RegexOptions.IgnoreCase)]
    private static partial Regex OnUbuntu();
    [GeneratedRegex(@"^lock\s+(?:the\s+|my\s+|this\s+)?(?:screen|desktop|computer|session|ubuntu|tv)$")]
    private static partial Regex LockIt();
    [GeneratedRegex(@"^(?:which|what)\s+(?:windows|apps|applications|programs)\s+(?:are\s+(?:open|running)|do i have open)$|^what(?:'s| is)\s+open$|^(?:list|show me)\s+(?:the |my |all )*(?:open )?windows$")]
    private static partial Regex WhatsOpen();
    [GeneratedRegex(@"^open\s+(?:another|a new|one more|a second)(?:\s+(?:one|window|browser window))?(?:\s+of (?:it|them|those|that))?$")]
    private static partial Regex Another();
    [GeneratedRegex(@"^(?:what|which|list|show me)\s+(?:are\s+)?(?:the\s+|my\s+)?(?:audio|sound|speaker)\s+(?:outputs?|devices?)(?:\s+(?:do i have|are there|can i use|are available|are connected))?$|^(?:where|what)\s+(?:is|does)\s+(?:the\s+)?(?:sound|audio)\s+(?:coming|come|playing|going)\s+(?:out of|from|out|on|to)$")]
    private static partial Regex SoundList();
    [GeneratedRegex(@"^use\s+(?<to>.+?)\s+(?:for|as)\s+(?:the\s+|my\s+)?(?:sound|audio)(?:\s+output)?$|^(?:switch|change|move|send|put|set|play|route)\s+(?:the\s+|my\s+)?(?:sound|audio|music|audio output|sound output|output)\s+(?:over\s+)?(?:to|on|onto|through|from)\s+(?<to>.+)$")]
    private static partial Regex SoundTo();
    [GeneratedRegex(@"^(?:open|show|show me|go to|bring up|take me to)\s+(?:the\s+|my\s+)?(?<page>[a-z-]+)\s+settings$|^(?:open|show|go to)\s+(?:the\s+)?settings\s+(?:for|of)\s+(?:the\s+)?(?<page>[a-z-]+)$")]
    private static partial Regex SettingsPage();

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
        if (Put().Match(Regex.Replace(t, @"^(make (?:it|this|that|them|the window)) (?:go|be|sit) ", "$1 ")) is not { Success: true } m) return null;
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
        // "Open another tab in Firefox": that browser's.
        if (InBrowser().Match(t) is { Success: true, Index: > 0 } b && Tabs(t[..b.Index], request) is { } inside && !inside.Value.StartsWith("url:", StringComparison.Ordinal))
            return inside.Kind == DesktopKind.Browser ? inside with { Target = new(RefKind.Named, b.Groups["name"].Value) } : inside;
        // "Go to YouTube" is the site, also when a window has that word in its title.
        if (GoToSite().Match(t) is { Success: true } go && Sites.TryGetValue(go.Groups["site"].Value, out var home)) return Act(DesktopKind.Browser, value: "url:" + home);
        string? key = NewTab().IsMatch(t) ? "new_tab" : CloseTab().IsMatch(t) ? "close_tab" : ReopenTab().IsMatch(t) ? "reopen_tab" : NextTab().IsMatch(t) ? "next_tab" : PreviousTab().IsMatch(t) ? "previous_tab"
            : GoBack().IsMatch(t) ? "back" : GoForward().IsMatch(t) ? "forward" : Reload().IsMatch(t) ? "reload" : ListTabs().IsMatch(t) ? "tabs" : ToTop().IsMatch(t) ? "top" : ToBottom().IsMatch(t) ? "bottom" : Private().IsMatch(t) ? "private"
            : Bookmark().IsMatch(t) ? "bookmark" : MuteTab().IsMatch(t) ? "mute_tab" : VideoFull().IsMatch(t) ? "video_full" : Zoom().Match(t) is { Success: true } zoom ? (zoom.Groups["in"].Success ? "zoom_in" : zoom.Groups["out"].Success ? "zoom_out" : "zoom_reset") : null;
        if (key is not null) return Act(DesktopKind.Browser, value: key);
        if (SkipAd().IsMatch(t)) return Act(DesktopKind.Click, new(RefKind.Named, "skip"));
        if (CloseCalled().Match(t) is { Success: true } gone) return Act(DesktopKind.Browser, value: "close:" + gone.Groups["name"].Value);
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
        if (Nth().Match(t) is { Success: true } nth) return Act(DesktopKind.Click, new(RefKind.Named, $"{nth.Groups["n"].Value} {nth.Groups["kind"].Value}"));
        var m = Click().Match(t);
        if (!m.Success) m = PressButton().Match(t);
        if (!m.Success) return null;
        var what = Regex.Replace(m.Groups["what"].Value.Trim(), @"^(?:here|there|it|now|the mouse|once)$", "");
        var kind = m.Groups["double"].Success ? DesktopKind.DoubleClick : m.Groups["right"].Success ? DesktopKind.RightClick : DesktopKind.Click;
        return Act(kind, what.Length == 0 ? Nothing : new(RefKind.Named, what));
    }

    /// <summary>A question about what the window in front says: the model answers from its text, and gets no tools while it reads it.</summary>
    public static bool AsksAboutScreen(string request) => AboutScreen().IsMatch(Plain(request));

    /// <summary>"Second video": which of the things on the page, counted as he reads it; -1 for the last. Null: a name, not a count.</summary>
    public static (int Index, string Kind)? Counted(string name)
    {
        if (CountedName().Match(name) is not { Success: true } m) return null;
        return (m.Groups["n"].Value switch { "first" or "1st" or "top" => 0, "second" or "2nd" => 1, "third" or "3rd" => 2, "fourth" or "4th" => 3, "fifth" or "5th" => 4, "sixth" => 5, _ => -1 }, m.Groups["kind"].Value);
    }

    private const string Count = @"(?<n>first|1st|top|second|2nd|third|3rd|fourth|4th|fifth|5th|sixth|last)";
    [GeneratedRegex("^" + Count + @"\s+(?<kind>video|result|link|song|article|tab|one)$")]
    private static partial Regex CountedName();
    [GeneratedRegex(@"^(?:play|open|click|click on|select|choose|go to|watch|start|press)\s+(?:the\s+)?" + Count + @"\s+(?:search\s+|youtube\s+)?(?<kind>video|result|link|song|article|(?<=^(?:play|watch|click|click on)\s.*)one)(?:\s+(?:on|in)\s+(?:the\s+)?(?:page|list|results|youtube))?$")]
    private static partial Regex Nth();
    [GeneratedRegex(@"^(?:close|shut)\s+(?:the |my )(?<name>.+?)\s+tab$")]
    private static partial Regex CloseCalled();
    [GeneratedRegex(@"^(?:what|which)\s+tabs\s+(?:are open|do i have(?: open)?|have i got(?: open)?)$|^(?:list|show me|read me|tell me)\s+(?:my |the |all my )?(?:open )?tabs$")]
    private static partial Regex ListTabs();
    [GeneratedRegex(@"^(?:go|scroll|jump|take me)\s+(?:back\s+|all the way\s+)?(?:up\s+)?to\s+the\s+top(?:\s+of\s+(?:the|this)\s+page)?$|^scroll\s+all\s+the\s+way\s+up$")]
    private static partial Regex ToTop();
    [GeneratedRegex(@"^(?:go|scroll|jump|take me)\s+(?:all the way\s+)?(?:down\s+)?to\s+the\s+(?:bottom|end)(?:\s+of\s+(?:the|this)\s+page)?$|^scroll\s+all\s+the\s+way\s+down$")]
    private static partial Regex ToBottom();
    [GeneratedRegex(@"^open\s+(?:a |an )?(?:new )?(?:private|incognito)\s+(?:window|tab|browser)$")]
    private static partial Regex Private();
    [GeneratedRegex(@"^bookmark\s+(?:this|the|it)(?:\s+(?:page|site|tab))?$|^save\s+this\s+page\s+(?:to|in)\s+(?:my\s+)?bookmarks$")]
    private static partial Regex Bookmark();
    [GeneratedRegex(@"^(?:un)?mute\s+(?:the|this)\s+(?:browser\s+)?tab$")]
    private static partial Regex MuteTab();
    [GeneratedRegex(@"^(?:make|put|play|show|get|watch)\s+(?:the|this)\s+video\s+(?:in\s+|on\s+|go\s+)?full\s?-?screen$|^full\s?-?screen\s+(?:the|this)\s+video$")]
    private static partial Regex VideoFull();
    [GeneratedRegex(@"^zoom\s+(?:(?<in>in)|(?<out>out)|(?:back\s+)?to\s+normal|reset)(?:\s+(?:a (?:bit|little)|more|on (?:the|this) page))*$|^(?<in>make\s+the\s+(?:text|page)\s+(?:bigger|larger))$|^(?<out>make\s+the\s+(?:text|page)\s+smaller)$|^reset\s+(?:the\s+)?zoom$")]
    private static partial Regex Zoom();
    [GeneratedRegex(@"^skip\s+(?:the |this |that )?(?:ad|ads|advert|advertisement|commercial)$")]
    private static partial Regex SkipAd();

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
    [GeneratedRegex(@"^(?:put|move|place|snap|send|shift|drag|dock|stick|throw|set|position|slide|bring(?!\s+(?:up|back))|make(?=\s+(?:it|its|this|that|them|the\s+window)\b))\s+(?<rest>.+)$")]
    private static partial Regex Put();
    [GeneratedRegex(@"^(?:on|to|in|at|into|onto|over|left|right|top|bottom|center|centre)$")]
    private static partial Regex SpotStart();
    [GeneratedRegex(@"^(?:open|close|launch|start|put|place|move|make|arrange|bring|switch|minimi[sz]e|maximi[sz]e|show|snap|tile|split)\s")]
    private static partial Regex OrderWord();
    [GeneratedRegex(@"^(?:open|launch|start)(?:\s+up)?\s+")]
    private static partial Regex OpenWord();

    [GeneratedRegex(@"\s+(?:in|on)\s+(?:the\s+|my\s+)?(?<name>firefox|brave|chrome|chromium|browser)$")]
    private static partial Regex InBrowser();
    [GeneratedRegex(@"^(?:go to|navigate to|visit|browse to|take me to)\s+(?:the\s+)?(?<site>[a-z ]+?)(?:\s+(?:website|site|page|home\s?page))?$")]
    private static partial Regex GoToSite();
    [GeneratedRegex(@"^(?:open|put|show|show me)\s+(?<a>.+?)\s+(?:right\s+)?(?:beside|next to|alongside)\s+(?<b>.+)$")]
    private static partial Regex Neighbours();

    /// <summary>"Open my documents folder beside Firefox": a folder isn't a window yet, so it's opened first. Null: neither is a folder.</summary>
    public static IReadOnlyList<string>? FolderBeside(string request)
    {
        if (Neighbours().Match(Plain(request)) is not { Success: true } m) return null;
        var (a, b) = (m.Groups["a"].Value, m.Groups["b"].Value);
        static bool Folder(string s) => Files.FileOrders.Parse("open " + s) is { Verb: Files.FileVerb.OpenFolder };
        return Folder(a) && !Folder(b) ? [$"open {a}", $"put it next to {b}"] : Folder(b) && !Folder(a) ? [$"open {b}", $"put {a} next to it"] : null;
    }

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
