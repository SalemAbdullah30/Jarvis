using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>A short command JARVIS can do straight away, without asking the model.</summary>
public sealed record QuickCommand(string Tool, JsonObject Args);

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

    /// <summary>"Stand by", "that's all", "go to sleep": ends a "Jarvis" conversation.</summary>
    public static bool IsStandBy(string text) => StandBy().IsMatch(Tidy(text));

    /// <summary>The command, or null. explorerInFront: "the second tab" then means File Explorer's tabs.</summary>
    public static QuickCommand? Match(string text, bool explorerInFront = false)
    {
        var t = Tidy(text);
        if (t.Length == 0 || t.Length > 80) return null;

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
