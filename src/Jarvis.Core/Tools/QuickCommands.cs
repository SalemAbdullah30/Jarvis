using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>A short command JARVIS can do straight away, without asking the model.</summary>
public sealed record QuickCommand(string Tool, JsonObject Args)
{
    /// <summary>"Open the second one": resolved against the last list (ResultMemory) by the app.</summary>
    public const string FollowUp = "@follow_up";
    /// <summary>"Detailed mode", "quiet mode", "mute yourself": changes how JARVIS answers.</summary>
    public const string Mode = "@mode";
}

/// <summary>
/// Plain commands with one clear meaning ("open the first tab", "scroll down", "click the second
/// video", "stand by") are matched here in code: faster than the model, and the model can't
/// misread "first" as "current". Anything else goes to the model as usual.
/// </summary>
public static partial class QuickCommands
{
    private const string Ordinal = @"first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|last|one|two|three|four|five|six|seven|eight|nine|ten|\d{1,2}(?:st|nd|rd|th)?";

    private static readonly Dictionary<string, int> Numbers = new()
    {
        ["first"] = 1, ["one"] = 1, ["second"] = 2, ["two"] = 2, ["third"] = 3, ["three"] = 3, ["fourth"] = 4, ["four"] = 4,
        ["fifth"] = 5, ["five"] = 5, ["sixth"] = 6, ["six"] = 6, ["seventh"] = 7, ["seven"] = 7, ["eighth"] = 8, ["eight"] = 8,
        ["ninth"] = 9, ["nine"] = 9, ["tenth"] = 10, ["ten"] = 10, ["last"] = -1,
    };

    /// <summary>"Stop", "never mind", "quiet": stop talking, do nothing, stay in the conversation.</summary>
    public static bool IsStop(string text) => Stop().IsMatch(Tidy(text));

    /// <summary>While a guide is showing: "do it", "do it for me", "click it for me".</summary>
    public static bool IsGuideDoIt(string text) => GuideDoIt().IsMatch(Tidy(text));

    /// <summary>While a guide is showing: "next", "next step", "skip this step".</summary>
    public static bool IsGuideNext(string text) => GuideNextStep().IsMatch(Tidy(text));

    /// <summary>"Stand by", "that's all", "go to sleep": ends a "Jarvis" conversation.</summary>
    public static bool IsStandBy(string text) => StandBy().IsMatch(Tidy(text));

    /// <summary>
    /// "Open the first tab and scroll down, then click the second video": several plain commands in one
    /// sentence, in order. Null unless every part is a plain command (then the model plans it instead).
    /// </summary>
    public static IReadOnlyList<QuickCommand>? Steps(string text, bool explorerInFront = false)
    {
        var parts = StepSplit().Split(text.Trim().TrimEnd('.', '!', '?')).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count < 2 || parts.Count > 6) return null;
        var steps = new List<QuickCommand>();
        foreach (var part in parts)
        {
            if (Match(part, explorerInFront) is not { } step) return null;
            steps.Add(step);
        }
        return steps;
    }

    /// <summary>The command, or null. explorerInFront: "the second tab" then means File Explorer's tabs.</summary>
    public static QuickCommand? Match(string text, bool explorerInFront = false)
    {
        var t = Tidy(text);
        if (t.Length == 0 || t.Length > 80) return null;

        if (ShowMeHow().Match(t) is { Success: true } showHow)
            return new QuickCommand("guide", new JsonObject { ["goal"] = showHow.Groups["goal"].Value });

        if (ModeChange().Match(t) is { Success: true } mode)
        {
            var g = mode.Groups;
            var which = g["detailed"].Success ? "detailed" : g["brief"].Success ? "brief" : g["quiet"].Success ? "quiet"
                : g["mute"].Success ? "mute" : "talk";
            return new QuickCommand(QuickCommand.Mode, new JsonObject { ["mode"] = which });
        }

        if (TabSwitch().Match(t) is { Success: true } sw)
        {
            var which = sw.Groups["which"].Value;
            var tab = which is "next" or "previous" ? which : Position(which).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (tab == "-1") tab = "last";
            return new QuickCommand(explorerInFront ? "explorer_switch_tab" : "brave_switch_tab", new JsonObject { ["tab"] = tab });
        }
        if (TabClose().Match(t) is { Success: true } close)
        {
            var which = close.Groups["which"].Value;
            var tab = which is "this" or "the current" or "current" or "" ? "current" : Position(which) is var n && n == -1 ? "last" : n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new QuickCommand(explorerInFront ? "explorer_close_tab" : "brave_close_tab", new JsonObject { ["tab"] = tab });
        }
        if (FollowUpOne().Match(t) is { Success: true } follow)
        {
            var verb = follow.Groups["verb"].Value;
            var which = follow.Groups["which"].Value;
            var position = which switch
            {
                "newest" or "latest" or "most recent" or "top" or "it" or "that" or "that one" or "this one" => 1,
                "oldest" or "bottom" => -1,
                _ => Position(which),
            };
            return new QuickCommand(QuickCommand.FollowUp, new JsonObject
            {
                ["action"] = verb is "close" or "shut" ? "close" : "open",
                ["position"] = position,
                ["it"] = which is "it" or "that" or "that one" or "this one",
            });
        }

        if (Screenshot().Match(t) is { Success: true } shot)
        {
            var args = new JsonObject { ["what"] = shot.Groups["what"].Success ? shot.Groups["what"].Value : "screen" };
            if (shot.Groups["target"].Success) args["target"] = shot.Groups["target"].Value;
            return new QuickCommand("screenshot", args);
        }
        if (PasteShot().Match(t) is { Success: true } paste)
            return new QuickCommand("paste_screenshot", new JsonObject { ["target"] = paste.Groups["target"].Value });

        if (MoveApp().Match(t) is { Success: true } move && AppOk(move.Groups["app"].Value))
        {
            var monitor = move.Groups["mon"].Value switch
            {
                "first" or "one" or "1" => "1", "second" or "two" or "2" => "2", "third" or "three" or "3" => "3", var m => m,
            };
            return new QuickCommand("move_window", new JsonObject { ["app"] = move.Groups["app"].Value, ["monitor"] = monitor });
        }
        if (WindowVerb().Match(t) is { Success: true } win && AppOk(win.Groups["app"].Value))
        {
            var verb = win.Groups["verb"].Value;
            var app = win.Groups["app"].Value;
            return verb is "focus" or "switch to" or "bring up" or "go to"
                ? new QuickCommand("focus_window", new JsonObject { ["app"] = app })
                : new QuickCommand("window_action", new JsonObject
                {
                    ["action"] = verb.StartsWith("minimi") ? "minimize" : verb.StartsWith("maximi") ? "maximize" : verb == "restore" ? "restore" : "close",
                    ["app"] = app,
                });
        }
        if (VideoControl().Match(t) is { Success: true } video)
            return new QuickCommand("youtube", new JsonObject { ["action"] = video.Groups["pause"].Success ? "pause" : "play" });
        if (MusicControl().Match(t) is { Success: true } music)
            return new QuickCommand("media", new JsonObject
            {
                ["action"] = music.Groups["next"].Success ? "next" : music.Groups["prev"].Success ? "previous" : "play_pause",
            });
        if (Volume().Match(t) is { Success: true } vol)
        {
            var args = new JsonObject();
            if (vol.Groups["level"].Success) { args["action"] = "set"; args["percent"] = int.Parse(vol.Groups["level"].Value, System.Globalization.CultureInfo.InvariantCulture); }
            else if (vol.Groups["mute"].Success) args["action"] = vol.Groups["mute"].Value;
            else args["action"] = vol.Groups["dir"].Value is "up" or "louder" ? "up" : "down";
            return new QuickCommand("volume", args);
        }

        if (explorerInFront) return null; // page commands are for Brave

        if (Scroll().Match(t) is { Success: true } scroll)
        {
            var how = scroll.Groups["how"].Value;
            var screens = how switch { "a bit" or "a little" or "a little bit" or "slightly" => 0.5, "a lot" or "more" => 2.0, _ => 1.0 };
            return new QuickCommand("page_scroll", new JsonObject { ["direction"] = scroll.Groups["dir"].Value, ["screens"] = screens });
        }
        if (ScrollEnd().Match(t) is { Success: true } end)
            return new QuickCommand("page_scroll", new JsonObject { ["direction"] = end.Groups["dir"].Value });
        if (ClickNth().Match(t) is { Success: true } click)
        {
            var kind = click.Groups["kind"].Value switch
            {
                "video" or "videos" => "videos",
                "result" or "results" or "search result" or "search results" => "results",
                "button" or "buttons" => "buttons",
                _ => "links",
            };
            return new QuickCommand("page_click", new JsonObject { ["kind"] = kind, ["number"] = Position(click.Groups["which"].Value) });
        }
        return null;
    }

    /// <summary>An app name worth trying: a few words, not a tab, page, video, timer or file.</summary>
    private static bool AppOk(string app) =>
        app.Length is > 0 and < 30 && app.Split(' ').Length <= 3 && !NotAnApp().IsMatch(app);

    private static int Position(string word)
    {
        if (Numbers.TryGetValue(word, out var n)) return n;
        var digits = new string(word.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, out var d) && d > 0 ? d : 1;
    }

    /// <summary>Lower case, no punctuation, without "Jarvis", "please", "can you", "in Brave" and the like.</summary>
    private static string Tidy(string text)
    {
        var t = Punctuation().Replace(text.ToLowerInvariant(), " ");
        t = Spaces().Replace(t, " ").Trim();
        t = Lead().Replace(t, "");
        t = Trail().Replace(t, "");
        return t.Trim();
    }

    [GeneratedRegex(@"^(?:(?<detailed>detailed mode|detail mode|be more detailed|give me more detail|talk more|longer answers|explain more)|(?<brief>brief mode|short mode|keep it short|shorter answers|be brief|less detail)|(?<quiet>quiet mode|be quiet mode|only chime|just chime)|(?<mute>mute yourself|mute jarvis|silent mode|stop talking for now|don't talk|text only)|(?<talk>unmute yourself|unmute jarvis|you can talk again|talk to me again|speak again|voice on|loud mode|normal voice))$")]
    private static partial Regex ModeChange();

    [GeneratedRegex(@"^(?:(?<verb>open|play|show|show me|switch to|go to|pick|choose|select|use|focus|close|shut|click|watch)\s+)?(?:the\s+)?(?:(?<which>" + Ordinal + @"|newest|latest|most recent|oldest|top|bottom)\s+(?:one|1|file|project|item)|(?<which>it|that|that one|this one))$")]
    private static partial Regex FollowUpOne();

    [GeneratedRegex(@"\s*(?:,\s*and then|\s+and then|,\s*then|\s+then|,\s*and|\s+and|,)\s+")]
    private static partial Regex StepSplit();

    [GeneratedRegex(@"^(?:take|grab|make|get|capture)?\s*(?:a|an|the)?\s*(?:screenshot|screen shot|screen capture|snip|snapshot)(?:\s+of\s+(?:the\s+|my\s+)?(?<what>screen|window|this window|area|part of the screen|monitor (?:1|2|one|two)|(?:first|second) monitor|[\w ]{2,20}?))?(?:\s+and\s+(?:paste|put|drop|send|share|post)\s+it\s+(?:in|into|to|on)\s+(?:the\s+)?(?<target>[\w .'-]{2,30}))?$")]
    private static partial Regex Screenshot();

    [GeneratedRegex(@"^(?:paste|drop|send|share|post)\s+(?:it|that|this|the screenshot|the image|the picture|the snip)\s+(?:in|into|to|on)\s+(?:the\s+)?(?<target>[\w .'-]{2,30})$")]
    private static partial Regex PasteShot();

    [GeneratedRegex(@"^(?:show me how|teach me how|walk me through(?: how)?|guide me(?: through)?(?: how)?|show me where|point me to)\s+(?:to\s+|i can\s+|i\s+)?(?<goal>.{3,})$")]
    private static partial Regex ShowMeHow();

    [GeneratedRegex(@"^(?:do it|do it for me|you do it|click it|click it for me|press it|press it for me|go ahead|go ahead and do it)$")]
    private static partial Regex GuideDoIt();

    [GeneratedRegex(@"^(?:next|next step|skip|skip it|skip this step|what's next)$")]
    private static partial Regex GuideNextStep();

    [GeneratedRegex(@"\b(tabs?|page|video|videos|music|song|timers?|guide|link|result|me|how|everything|all|this one|that one)\b")]
    private static partial Regex NotAnApp();

    [GeneratedRegex(@"^(?<verb>minimi[sz]e|maximi[sz]e|restore|close|focus|switch to|bring up|go to)\s+(?:on\s+)?(?:the\s+)?(?<app>[\w' .-]+?)(?:\s+(?:window|app))?$")]
    private static partial Regex WindowVerb();

    [GeneratedRegex(@"^(?:move|put|send|throw|drag)\s+(?:the\s+)?(?<app>[\w' .-]+?)(?:\s+window)?\s+(?:back\s+)?(?:to|on|onto)\s+(?:the\s+)?(?:(?<mon>first|second|third|main|other|left|right|1|2|3)\s+(?:monitor|screen|display)|(?:monitor|screen|display)\s+(?<mon>1|2|3|one|two|three))$")]
    private static partial Regex MoveApp();

    [GeneratedRegex(@"^(?:(?<pause>pause)|(?:play|resume|continue|unpause))(?:\s+(?:it|the video|this video|that video|the youtube video|youtube|the youtube))?$")]
    private static partial Regex VideoControl();

    [GeneratedRegex(@"^(?:(?:pause|play|resume)\s+(?:the\s+)?(?:music|song|spotify|track)|(?<next>next|skip)(?:\s+(?:this\s+|the\s+)?(?:song|track))?|(?<next>next song|skip this song)|(?<prev>previous|last)\s+(?:song|track))$")]
    private static partial Regex MusicControl();

    [GeneratedRegex(@"^(?:(?:turn\s+)?(?:the\s+)?volume\s+(?<dir>up|down)|turn it\s+(?<dir>up|down)|make it\s+(?<dir>louder|quieter)|(?<dir>louder|quieter)|(?:set\s+)?(?:the\s+)?volume\s+(?:to\s+)?(?<level>\d{1,3})(?:\s*(?:percent|%))?|(?<mute>mute|unmute)(?:\s+(?:the\s+)?(?:sound|volume|audio|pc|computer))?)$")]
    private static partial Regex Volume();

    [GeneratedRegex(@"[^\w\s']")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(?:(?:and|ok|okay|hey|jarvis|brave|in brave|on brave|please|now|so|then|can you|could you|would you|will you|i want you to|go ahead and|just)\s+)+")]
    private static partial Regex Lead();

    [GeneratedRegex(@"(?:\s+(?:please|for me|now|jarvis|in brave|on brave|in the browser|on the page|on youtube|in youtube|on screen|on the screen))+$")]
    private static partial Regex Trail();

    [GeneratedRegex(@"^(?:stop|stop talking|stop it|okay stop|quiet|be quiet|shh+|hush|shut up|never ?mind|cancel|cancel that|forget it|skip|skip it|enough)$")]
    private static partial Regex Stop();

    [GeneratedRegex(@"^(?:okay\s+)?(?:stand ?by|go to sleep|that's all|that is all|that's it|we're done|we are done|goodbye|bye|stop listening|go to standby)$")]
    private static partial Regex StandBy();

    [GeneratedRegex(@"^(?:(?:open|go to|switch to|show|show me|take me to|jump to|move to|select)\s+)?(?:the\s+)?(?<which>" + Ordinal + @"|next|previous)\s+tab$|^(?:open\s+|switch to\s+|go to\s+)?tab\s+(?:number\s+)?(?<which>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten)$")]
    private static partial Regex TabSwitch();

    [GeneratedRegex(@"^close\s+(?:the\s+)?(?<which>" + Ordinal + @"|this|current|the current)\s+tab$|^close\s+tab\s+(?:number\s+)?(?<which>\d{1,2})$")]
    private static partial Regex TabClose();

    [GeneratedRegex(@"^(?:scroll|go|move)\s+(?<dir>down|up)(?:\s+(?<how>a little bit|a little|a bit|slightly|a lot|more))?$")]
    private static partial Regex Scroll();

    [GeneratedRegex(@"^(?:scroll|go|jump)\s+(?:back\s+)?(?:up\s+)?to\s+the\s+(?<dir>top|bottom)(?:\s+of\s+the\s+page)?$")]
    private static partial Regex ScrollEnd();

    [GeneratedRegex(@"^(?:click|click on|open|play|watch|tap|press|select|go to|pick)\s+(?:on\s+)?(?:the\s+)?(?<which>" + Ordinal + @")\s+(?<kind>video|videos|result|results|search result|search results|link|links|button|buttons)$")]
    private static partial Regex ClickNth();
}
