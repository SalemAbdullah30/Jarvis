using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Screen;
using Jarvis.Core.Files;
using Jarvis.Core.Gaming;
using Jarvis.Core.Hud;

namespace Jarvis.Core.Tools;

/// <summary>A short command JARVIS can do straight away, without asking the model.</summary>
/// <param name="ModelIfFails">If the tool fails, let the model try instead of reporting the failure
/// ("open Example Store" may be a site, an app or a folder; the model can look around).</param>
public sealed record QuickCommand(string Tool, JsonObject Args, bool ModelIfFails = false)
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

    /// <summary>
    /// He corrected himself: "Open YouTube. I mean, open WhatsApp." is "Open WhatsApp." (5 Dec: both were tried).
    /// Only what comes after the last "I mean" / "I meant" / "no wait", when that's a request of its own.
    /// </summary>
    public static string SelfCorrected(string text)
    {
        // "Move it to the second, first monitor": he picked again before the noun; the last one counts.
        text = PickedAgain().Replace(text, "${b} ${noun}");
        // "Open Discoveral group or discovered group I mean" (9 Dec): the words before "I mean" replace as many words
        // before the "or", and the first word (the verb) always stays.
        if (TrailingMean().Match(text) is { Success: true } tm)
        {
            var head = tm.Groups["head"].Value.Trim().TrimEnd(',').Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var fix = tm.Groups["fix"].Value.Trim().TrimEnd(',').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var take = Math.Min(fix.Length, head.Count - 1);
            if (fix.Length is > 0 and <= 5 && take > 0) return string.Join(' ', head.Take(head.Count - take).Concat(fix)) + ".";
        }
        var m = SelfCorrection().Matches(text);
        if (m.Count == 0) return text;
        var rest = text[(m[^1].Index + m[^1].Length)..].Trim();
        if (rest.Length == 0) return text;
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        // "Close Claude, I mean MobaXterm": only the name was corrected, so the verb stays (6 Dec: both were closed).
        // Only for "verb + name" ("move it to monitor 1, I mean 2" is a different correction, left alone).
        var before = text[..m[0].Index].Trim().TrimEnd(',', '.');
        if (!CorrectionVerb().IsMatch(rest) && words <= 4 && before.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4
            && !Regex.IsMatch(before, @"\b(?:to|on|in|into|from|at|by|with)\b", RegexOptions.IgnoreCase)
            && CorrectionVerb().Match(before) is { Success: true } verb)
            return char.ToUpperInvariant(verb.Value[0]) + verb.Value[1..].ToLowerInvariant() + " " + rest;
        return words >= 2 ? char.ToUpperInvariant(rest[0]) + rest[1..] : text;
    }

    [GeneratedRegex(@"^(?:open|close|quit|exit|kill|minimi[sz]e|maximi[sz]e|restore|focus|launch|start|play|pause|mute|unmute|hide|show|switch to|go to|move|snap|center|centre|click|press|select|search for|search)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CorrectionVerb();

    /// <summary>
    /// He stopped himself mid-sentence: "show me the, wait, just wait", "open, hold on". Nothing is done (on 4 Dec the
    /// words "the", "wait" and "just" were each pointed at). Ends with wait / hold on / hang on / never mind / scratch that.
    /// </summary>
    public static bool IsHold(string text) =>
        Hold().IsMatch(Regex.Replace(text.ToLowerInvariant(), @"[^a-z' ]", " ").Trim()) && !IsStop(text);

    /// <summary>While a guide is showing: "do it", "do it for me", "click it for me".</summary>
    public static bool IsGuideDoIt(string text) => GuideDoIt().IsMatch(Tidy(text));

    /// <summary>While a guide is showing: "open it", "open that". Double-clicks a desktop icon or file instead of selecting it.</summary>
    public static bool IsGuideOpen(string text) => GuideOpen().IsMatch(Tidy(text));

    /// <summary>"Not bad.", "Close, not bad.", "Focus good.": Salem judging the last result, not a window command.</summary>
    public static bool IsRemark(string text) => Remark().IsMatch(Bare(text));

    /// <summary>While a guide is showing: "next", "next step", "skip this step".</summary>
    public static bool IsGuideNext(string text) => GuideNextStep().IsMatch(Tidy(text));

    /// <summary>"Stand by", "that's all", "go to sleep": ends a "Jarvis" conversation.</summary>
    public static bool IsStandBy(string text) => StandBy().IsMatch(Tidy(text));

    /// <summary>
    /// "Again", "again, again", "one more time", "do it again twice": how many more times to do the last plain command.
    /// Null when that isn't what he said.
    /// </summary>
    public static int? AgainCount(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"[^a-z ]", " ");
        t = Regex.Replace(t, @"\b(?:jarvis|please|and|now|ok|okay)\b", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0) return null;
        var m = Regex.Match(t, @"^(?:(?:do|try) (?:it|that|this) )?(?:(?<again>again|once more|one more time)(?: |$))+(?<times>twice|two times|three times|2 times|3 times)?$");
        if (!m.Success) m = Regex.Match(t, @"^(?:do (?:it|that|this) )?(?<times>two|three|2|3) more times$");
        if (!m.Success) return null;
        var times = m.Groups["times"].Value switch { "twice" or "two times" or "2 times" or "two" or "2" => 2, "three times" or "3 times" or "three" or "3" => 3, _ => 0 };
        return Math.Clamp(times > 0 ? times : m.Groups["again"].Captures.Count, 1, 5);
    }

    /// <summary>"Thank you", "thanks Jarvis", "perfect, thank you": the owner's "that's it". Closes a guide and sends the island home.</summary>
    public static bool IsThanks(string text) => Thanks().IsMatch(Tidy(text));

    /// <summary>
    /// A bare "no", "wrong one", "that's not it": what he was just shown or given was wrong. Never a new request (9 Dec:
    /// "No." went to the model, which started a guide to "it is not" and showed "Create new project", twice).
    /// </summary>
    public static bool IsNo(string text) => NoWords().IsMatch(Bare(text));

    /// <summary>
    /// "I didn't see", "show me again", "where was it?": what he was just shown, shown again (9 Dec: "I didn't see, thank
    /// you." after the pointer had gone got "Sorry, I didn't catch that").
    /// </summary>
    public static bool IsShowAgain(string text) => ShowAgainWords().IsMatch(Bare(text));

    [GeneratedRegex(@"^(?:i didn't see(?: it| that| where)?|i did not see(?: it| that)?|i couldn't see(?: it| that)?|i can't see(?: it| that)?|i missed it|i missed that|show me again|show me that again|show it again|show me it again|show me where again|point at it again|point to it again|where was it|where was that|where is it again|again where|one more time where)(?:\s+(?:thank you|thanks|please|again|sorry))?$")]
    private static partial Regex ShowAgainWords();

    /// <summary>"What time is it?" (and "what term is it", as speech hears it), "show me the time": read from the clock.</summary>
    public static bool AsksTime(string text) => TimeWords().IsMatch(Tidy(text));

    /// <summary>"What's the date?", "what day is it?": read from the clock.</summary>
    public static bool AsksDate(string text) => DateWords().IsMatch(Tidy(text));

    /// <summary>A bare "smaller", "even bigger", "a bit more": the last size change again, this way (+1) or that (-1).</summary>
    public static int? Comparative(string text) => Tidy(text) switch
    {
        var t when Bigger().IsMatch(t) => 1,
        var t when Smaller().IsMatch(t) => -1,
        _ => null,
    };

    [GeneratedRegex(@"^(?:(?:no+|nope|nah)(?:\s+(?:no+|nope))*(?:\s+(?:that's wrong|that is wrong|wrong|wrong one|not that(?: one)?|not this one|that's not it|that is not it|not it|it's not|it is not|that's not right|that is not right|not right|that's not what i (?:meant|said|wanted)))?|wrong|wrong one|that's wrong|that is wrong|not that(?: one)?|not this one|that's not it|that is not it|not it|that's not right|that is not right|that's not what i (?:meant|said|wanted))$")]
    private static partial Regex NoWords();

    [GeneratedRegex(@"^(?:what(?:'s| is)? (?:the )?(?:time|term)(?: is it)?(?: now| right now)?|what (?:time|term) is it(?: now| right now)?|what time do you have|show me the time|tell me the time|time please|the time|do you know what time it is|what's the time now|check the time|what time it is)$")]
    private static partial Regex TimeWords();

    [GeneratedRegex(@"^(?:what(?:'s| is)? (?:the |today's )?date(?: today)?|what day is (?:it|today)(?: today)?|what's today|what is today|today's date|what date is it(?: today)?)$")]
    private static partial Regex DateWords();

    [GeneratedRegex(@"^(?:(?:even|a (?:little|bit|little bit)|little|bit|slightly|much|way|a lot)\s+)?(?:bigger|larger|more|grow)(?:\s+(?:still|again|please))?$")]
    private static partial Regex Bigger();

    [GeneratedRegex(@"^(?:(?:even|a (?:little|bit|little bit)|little|bit|slightly|much|way|a lot)\s+)?(?:smaller|less|tinier|shrink)(?:\s+(?:still|again|please))?$")]
    private static partial Regex Smaller();

    /// <summary>
    /// "You did not press anything, press it", "you didn't open it", "try again", "that didn't work, try again": the
    /// last plain command once more.
    /// </summary>
    public static bool IsRetry(string text) => RetryWords().IsMatch(Bare(text));

    [GeneratedRegex(@"^(?:(?:no|nope|hey|dude|bro|man)\s+)*(?:you\s+(?:did\s*n[o']?t|didn't|did not|never)\s+(?:press|click|open|close|do|type|minimi[sz]e|maximi[sz]e|scroll|play|launch|start|send|paste|focus|switch|hit|tap|select)(?:\s+(?:anything|it|that|this|the button|anything at all))?(?:\s+(?:press|click|open|do|hit|tap|try)\s+(?:it|that)(?:\s+again)?)?|try (?:it |that )?again|(?:it|that) didn't work(?:\s+try (?:it |that )?again)?|nothing happened(?:\s+try (?:it |that )?again)?|do it properly)$")]
    private static partial Regex RetryWords();

    /// <summary>"Undo", "undo that", "put it back", "actually no": put back what the last change did.</summary>
    public static bool IsUndo(string text) => UndoWords().IsMatch(Bare(text)) || UndoWords().IsMatch(UndoLead().Replace(Bare(text), ""));

    /// <summary>"Actually, put it back", "wait, undo that": the lead-in doesn't change what's asked (9 Dec replay).</summary>
    [GeneratedRegex(@"^(?:(?:actually|wait|oh|sorry|so|then|now|just|hey|alright|all right)\s+)+")]
    private static partial Regex UndoLead();

    /// <summary>While dictating: "stop typing", "stop dictation", "done typing".</summary>
    public static bool IsStopDictation(string text) => StopDictation().IsMatch(Bare(text));

    /// <summary>Lower case, no punctuation, no "Jarvis" or "please": for whole-phrase checks that keep "no" and "actually".</summary>
    private static string Bare(string text)
    {
        var t = Punctuation().Replace(text.ToLowerInvariant(), " ");
        t = Regex.Replace(t, @"\b(jarvis|please|okay|ok)\b", " ");
        return Spaces().Replace(t, " ").Trim();
    }

    /// <summary>"Thank you, that's it": thanks, and the conversation is over too.</summary>
    public static bool IsThanksAndDone(string text) =>
        IsThanks(text) && System.Text.RegularExpressions.Regex.IsMatch(Tidy(text), @"\b(?:that's it|that is it|that's all|that is all)\b");

    /// <summary>While a guide is showing: "go back", "stop showing me", "close the guide": clears it.</summary>
    public static bool IsGuideExit(string text) => GuideExit().IsMatch(Tidy(text));

    /// <summary>
    /// "Open the first tab and scroll down, then click the second video": several plain commands in one
    /// sentence, in order. Null unless every part is a plain command (then the model plans it instead).
    /// </summary>
    public static IReadOnlyList<QuickCommand>? Steps(string text, bool explorerInFront = false)
    {
        // "Look at my screen and take a picture and tell me the answer": one thing, not three steps.
        if (Jarvis.Core.Screen.ScreenAnswer.Asks(text) || Jarvis.Core.Screen.ScreenAnswer.PointAsks(text) || Jarvis.Core.Screen.ScreenFill.Asks(text)
            || Jarvis.Core.Screen.ScreenDrag.Asks(text)) return null;
        // Words inside quotes are one thing to say ("with a caption, \"Hi, there\""): commas and "and" there don't split steps.
        var quoted = new List<string>();
        var shielded = QuotedSpan().Replace(text.Trim().TrimEnd('.', '!', '?'), m => { quoted.Add(m.Value); return $"\u0001{quoted.Count - 1}\u0002"; });
        var parts = StepSplit().Split(shielded).Select(p => p.Trim()).Where(p => p.Length > 0)
            .Select(p => Regex.Replace(p, "\u0001(\\d+)\u0002", m => quoted[int.Parse(m.Groups[1].Value)])).ToList();
        // "Take a screenshot and look at it. Show me where…": "look at it" isn't a step of its own, it's how he'll find it.
        if (parts.Count >= 2 && parts.Any(p => LookOnly().IsMatch(Tidy(p)))
            && parts.Any(p => Regex.IsMatch(p, @"\b(?:screenshot|show me|where)\b", RegexOptions.IgnoreCase)) && !parts.Any(p => Regex.IsMatch(p, @"^\s*type\b", RegexOptions.IgnoreCase)))
        {
            parts = parts.Where(p => !LookOnly().IsMatch(Tidy(p))).ToList();
            if (parts.Count == 1) return Match(parts[0], explorerInFront) is { } single ? [single] : null;
        }
        if (parts.Count < 2 || parts.Count > 6) return null;
        var steps = new List<QuickCommand>();
        for (var i = 0; i < parts.Count; i++)
        {
            // "Pause, minimize, Brave", "Minimize, minimize Claude": a bare "minimize" is for the app said next, when one is.
            if (i + 1 < parts.Count && Regex.IsMatch(parts[i].Trim().TrimEnd('.', ','), @"^(?:minimi[sz]e|maximi[sz]e)$", RegexOptions.IgnoreCase)
                && Match(parts[i] + " " + parts[i + 1], explorerInFront) is { } named) { steps.Add(named); i++; continue; }
            if (Match(parts[i], explorerInFront) is { } step)
            {
                steps.Add(step);
                // "Close File Explorer and go to the second tab": once Explorer is closed or put away, its tabs aren't meant.
                if (step.Tool is "window_action" && step.Args["app"]?.GetValue<string>() is { } closed
                    && Regex.IsMatch(closed, @"explorer", RegexOptions.IgnoreCase)
                    && step.Args["action"]?.GetValue<string>() is "close" or "minimize") explorerInFront = false;
                continue;
            }
            // Speech-to-text puts commas in odd places: "Pause, minimize, Brave." → "minimize Brave".
            if (i + 1 < parts.Count && Match(parts[i] + " " + parts[i + 1], explorerInFront) is { } joined) { steps.Add(joined); i++; continue; }
            return null;
        }
        // "Focus Brave and look for a small box, clickable box": one box, shown once (the one said by its words, if any).
        var boxSteps = steps.Where(st => st.Tool == "point_at" && RelativeThing.Parse(st.Args["thing"]?.GetValue<string>() ?? "") is not null).ToList();
        if (boxSteps.Count > 1)
        {
            var keep = boxSteps.OrderBy(st => RelativeThing.Parse(st.Args["thing"]!.GetValue<string>())!.NoAnchor ? 1 : 0).First();
            steps.RemoveAll(st => boxSteps.Contains(st) && st != keep);
        }
        // "Focus Brave and show me the small box": the box is looked for in Brave.
        for (var i = 1; i < steps.Count; i++)
            if (steps[i].Tool == "point_at" && steps[i].Args["app"] is null && steps[i - 1] is { Tool: "focus_window" } focused
                && focused.Args["app"]?.GetValue<string>() is { Length: > 0 } focusedApp)
                steps[i].Args["app"] = focusedApp;
        // "Paste it in PowerShell and hit enter": the Enter is for PowerShell too, not whatever window he's in.
        for (var i = 1; i < steps.Count; i++)
            if (steps[i].Tool == "press_keys" && steps[i].Args["app"] is null && TargetOf(steps[i - 1]) is { } previous)
                steps[i].Args["app"] = previous;
        // "Take a screenshot and look at it, show me where the small box is": he means look, not a picture on the clipboard.
        for (var i = steps.Count - 2; i >= 0; i--)
            if (steps[i] is { Tool: "screenshot" } shot && shot.Args["target"] is null && shot.Args["send"] is null
                && steps[i + 1].Tool is "point_at" or "look_at_screen" or "answer_on_screen")
                steps.RemoveAt(i);
        // "Focus Steam and on the left side scroll down to the bottom": the scroll is Steam's, whatever is in front by then
        // (9 Dec: it scrolled Claude).
        for (var i = 1; i < steps.Count; i++)
            if (steps[i].Tool == "page_scroll" && steps[i].Args["app"] is null
                && steps[i - 1] is { Tool: "focus_window" or "open_app" } before
                && (before.Args["app"] ?? before.Args["name"])?.GetValue<string>() is { Length: > 0 } scrolledApp)
                steps[i].Args["app"] = scrolledApp;
        // Said twice ("Open Steam. Open Steam.", "Click it. Click it."): speech repeats, he doesn't mean it twice.
        // Things that move by a step (scrolling, volume, skipping) are left: twice there means twice.
        for (var i = steps.Count - 1; i > 0; i--)
            if (steps[i].Tool == steps[i - 1].Tool && steps[i].Args.ToJsonString() == steps[i - 1].Args.ToJsonString()
                && steps[i].Tool is not ("page_scroll" or "volume" or "media" or "youtube" or "scroll_window" or "brave_switch_tab"))
                steps.RemoveAt(i);
        // "Open a new tab and search for X": one new tab with the search, not two tabs.
        for (var i = steps.Count - 2; i >= 0; i--)
        {
            if (steps[i].Tool != "brave_new_tab" || steps[i + 1].Tool != "brave_new_tab") continue;
            var (first, next) = (steps[i].Args, steps[i + 1].Args);
            if (first.Count == 0) steps.RemoveAt(i);
            // "Open YouTube and search for lo-fi": one YouTube search.
            else if (first["site"]?.GetValue<string>() is { } said && Regex.Replace(said, @"^(?:(?:a|an|the|my|new)\s+)+", "") is var site
                     && first["search"] is null && next["search"] is not null && next["site"] is null && SearchSites().IsMatch(site))
            {
                steps[i] = steps[i] with { Args = new JsonObject { ["site"] = site, ["search"] = next["search"]!.GetValue<string>() } };
                steps.RemoveAt(i + 1);
            }
        }
        return steps;
    }

    /// <summary>The app a step typed, pasted or pressed keys into, if it named one.</summary>
    private static string? TargetOf(QuickCommand step) => step.Tool switch
    {
        "press_keys" => step.Args["app"]?.GetValue<string>(),
        "paste_screenshot" => step.Args["target"]?.GetValue<string>(),
        "type_in_page" => step.Args["target"]?.GetValue<string>(),
        _ => null,
    };

    /// <summary>How many separate things one sentence asks for ("open X, then close Y, plus Z" → 3). 1 for a single request.</summary>
    public static int PartCount(string text)
    {
        var quoted = new List<string>();
        var shielded = QuotedSpan().Replace(text.Trim().TrimEnd('.', '!', '?'), m => { quoted.Add(m.Value); return $"\u0001{quoted.Count - 1}\u0002"; });
        return Math.Max(1, StepSplit().Split(shielded).Count(p => p.Trim().Length > 0));
    }

    /// <summary>
    /// Openings speech-to-text mishears that no one would say to JARVIS (9 Dec): "I'll put a YouTube tab" (open a YouTube
    /// tab), "Claude's PowerShell" (close PowerShell), "open a new turbine PowerShell" (a new tab in PowerShell).
    /// </summary>
    public static string Misheard(string text)
    {
        var t = Regex.Replace(text, @"^(\s*)(?:i'll|i will|all|oh|i)\s+put\s+(?=(?:a|the|my|that)\s+[\w .'-]{2,30}?\s+tab\b)", "$1open ", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"^(\s*)claude'?s\s+(?=[\w.-]{2,20}(?:\s+[\w.-]{2,12})?[.!?]?\s*$)(?!(?:is|are|was|answer|reply|response|idea|turn)\b)", "$1close ", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\bnew\s+turbine\b", "new tab in", RegexOptions.IgnoreCase);
        // "DC the box near grades of posting" (9 Dec, by voice): "do you see".
        t = Regex.Replace(t, @"^(\s*)(?:d\.?\s?c\.?|dici|didi see|d you see|you see)\s+(?=(?:the|a|an|that|this|my|any)\s)", "$1do you see ", RegexOptions.IgnoreCase);
        // "Open a new tab in PowerShell": the same as "in PowerShell, open a new tab".
        t = Regex.Replace(t, @"^(\s*)(open|make|start|add)\s+(a\s+)?new\s+tab\s+in\s+(?!brave\b|the browser\b)(?<app>[\w .-]{2,25}?)([.!?]?)\s*$", "$1in ${app}, $2 $3new tab$4", RegexOptions.IgnoreCase);
        return t;
    }

    /// <summary>The command, or null. explorerInFront: "the second tab" then means File Explorer's tabs.</summary>
    public static QuickCommand? Match(string text, bool explorerInFront = false)
    {
        // A phrase the owner taught ("coffee" → "keep my pc awake") is read as the command it points to.
        text = PhraseAliases.Resolve(text);
        // "The second tab in Brave" means Brave's tabs even with File Explorer in front.
        if (explorerInFront && Regex.IsMatch(text, @"\b(?:brave|browser|chrome)\b", RegexOptions.IgnoreCase)) explorerInFront = false;
        // Speech often hears "click" as "lick" ("Lick it."): nobody asks JARVIS to lick anything.
        text = Regex.Replace(text, @"^(\s*)lick\b", "$1click", RegexOptions.IgnoreCase);
        text = Misheard(text);
        // "What am I focused on right now?": the window in front, straight from Windows (not a look at the screen).
        if (FrontQuestion().IsMatch(Tidy(text))) return new QuickCommand("front_window", []);
        // "Look at my screen and tell me the answer to this question": the vision model answers it (shown and said).
        // "Move the boxes to the right places", "drag the labels": a drag-and-drop question, done with the mouse.
        if (Jarvis.Core.Screen.ScreenDrag.Asks(text))
        {
            var dragArgs = new JsonObject();
            if (Jarvis.Core.Screen.ScreenAnswer.Monitor(text) is { } dragMonitor) dragArgs["monitor"] = dragMonitor;
            return new QuickCommand("drag_answers_on_screen", dragArgs);
        }
        // "Look at the screen and put the right answer in the boxes": solved, then typed into the page's answer boxes.
        if (Jarvis.Core.Screen.ScreenFill.Asks(text))
        {
            var fillArgs = new JsonObject();
            if (Jarvis.Core.Screen.ScreenAnswer.Monitor(text) is { } fillMonitor) fillArgs["monitor"] = fillMonitor;
            return new QuickCommand("fill_answers_on_screen", fillArgs);
        }
        // "Show me the right answer": the same, and then he points at it on the screen.
        if (Jarvis.Core.Screen.ScreenAnswer.PointAsks(text) || Jarvis.Core.Screen.ScreenAnswer.Asks(text))
        {
            var answerArgs = new JsonObject();
            if (Jarvis.Core.Screen.ScreenAnswer.PointAsks(text)) answerArgs["point"] = true;
            if (Jarvis.Core.Screen.ScreenAnswer.Monitor(text) is { } answerMonitor) answerArgs["monitor"] = answerMonitor;
            return new QuickCommand("answer_on_screen", answerArgs);
        }
        // "Open the Jarvis directory in PowerShell", "open a terminal in my Minecraft folder": a new window in that folder.
        if (new[] { OpenTerminalIn().Match(Tidy(text)), OpenInTerminal().Match(Tidy(text)) }
                .FirstOrDefault(m => m.Success && (m.Groups["t1"].Success || m.Groups["t2"].Success || m.Groups["t3"].Success)) is { } term
            && !NotAFolder().IsMatch(term.Groups["name"].Value))
        {
            var shell = term.Groups["t1"].Success ? term.Groups["t1"].Value : term.Groups["t2"].Success ? term.Groups["t2"].Value : term.Groups["t3"].Value;
            return new QuickCommand("open_terminal", new JsonObject
            {
                ["folder"] = term.Groups["name"].Value.Trim(),
                ["shell"] = Jarvis.Core.Coding.Terminals.Kind(shell) switch
                {
                    Jarvis.Core.Coding.TerminalKind.Cmd => "cmd", Jarvis.Core.Coding.TerminalKind.Pwsh => "pwsh",
                    Jarvis.Core.Coding.TerminalKind.Terminal => "terminal", _ => "powershell",
                },
            });
        }
        // "In VS Code, open the Minecraft directory": that folder opened in VS Code (it heard "directory" as "directly").
        if (OpenInVsCode().Match(Tidy(text)) is { Success: true } vs && (vs.Groups["vs1"].Success || vs.Groups["vs2"].Success))
            return new QuickCommand("open_in_vscode", new JsonObject { ["folder"] = vs.Groups["name"].Value.Trim() });
        // "Fix yourself", "what's wrong with you": his own logs, read and shown in the code box with the ways to fix them.
        if (FixYourself().IsMatch(Tidy(text))) return new QuickCommand("check_myself", []);
        // "Send them to Claude", "give it to Codex": what he found goes to that helper.
        if (SendToFixer().Match(text) is { Success: true } sendTo)
            return new QuickCommand("fix_myself", new JsonObject { ["how"] = sendTo.Groups["who"].Value.ToLowerInvariant().StartsWith("codex", StringComparison.Ordinal) ? "codex" : "claude" });
        // "Write me a Python script that renames my photos": his model writes it into a file, opened in VS Code.
        if (WriteCodeAsk().IsMatch(text.Trim())) return new QuickCommand("write_code", new JsonObject { ["request"] = text.Trim() });
        // "What do you see on monitor one?": look at that monitor.
        if (Regex.IsMatch(text, @"^\W*(?:what|tell me what)\s+(?:do|can)?\s*(?:you\s+)?see\s+(?:on|in)\s+(?:this\s+|my\s+|the\s+)?(?:monitor|screen)\b", RegexOptions.IgnoreCase)
            && Jarvis.Core.Screen.ScreenAnswer.Monitor(text) is { } lookMonitor)
            return new QuickCommand("look_at_screen", new JsonObject { ["question"] = "What is on this screen right now, and which app is in front?", ["monitor"] = lookMonitor }, ModelIfFails: true);
        // Routines keep their own words and numbers ("at 8:30", "3.5 GB"), so they're read before tidying.
        if (Jarvis.Core.Schedule.RoutineWords.Daily(text) is { } daily)
            return new QuickCommand("daily_reminder", new JsonObject { ["time"] = daily.Time, ["label"] = daily.Label, ["days"] = daily.Days });
        if (Jarvis.Core.Schedule.RoutineWords.WatchFor(text) is { } watch)
        {
            var w = new JsonObject { ["kind"] = watch.Kind, ["limit"] = watch.Limit };
            if (watch.Target is not null) w["target"] = watch.Target;
            return new QuickCommand("watch", w);
        }
        // "Whenever I say JarvisGBT, that's ChatGPT": a speech fix taught by voice.
        if (TeachWord().Match(text.Trim().TrimEnd('.', '!', '?')) is { Success: true } teach
            && Unquote(teach.Groups["heard"].Value) is { Length: >= 2 } heardWord && Unquote(teach.Groups["meant"].Value) is { Length: >= 2 } meantWord)
            return new QuickCommand("learn_word", new JsonObject { ["heard"] = heardWord, ["meant"] = meantWord });
        // "Remember that my Steam games are on the D drive": saved straight away, never just claimed.
        if (RememberFact().Match(text.Trim().TrimEnd('.', '!')) is { Success: true } fact && fact.Groups["fact"].Value.Trim().Length >= 3)
            return new QuickCommand("remember", new JsonObject { ["fact"] = fact.Groups["fact"].Value.Trim() });
        // "Note that the lab is due Friday", "add eggs to my shopping list": his words, kept as he said them.
        if (NoteCommand(text) is { } note) return note;
        if (QuickLaunchCommand(text) is { } quickLaunch) return quickLaunch;
        // "Type what I copied before that" is the clipboard history, not the words "what I copied".
        if (ClipPaste().Match(Tidy(text)) is { Success: true } copiedBefore)
            return new QuickCommand("clipboard_copy", new JsonObject { ["item"] = copiedBefore.Groups["before"].Success ? "before" : "last", ["into_box"] = true });
        // "Type what I say" starts dictation; it isn't a request to type the words "what I say".
        if (DictateWords().IsMatch(Tidy(text))) return new QuickCommand("dictation_start", []);
        // Typed words and captions can be long and need their own capitals, so they're read before the short-command checks.
        if (TypeInto(text) is { } typed) return typed;
        if (PasteWithCaption(text) is { } captioned) return captioned;
        var t = Tidy(text);
        // "Move any file that isn't an application, a folder or a game to Random Files": the loose files go in, apps and games stay.
        if (Regex.Match(text.Trim(), @"^(?:please\s+)?(?:move|put|send)\s+(?:any|every|all|the)\s+(?:loose\s+)?(?:files?|things|stuff|items)\s+(?:that|which)\s+(?:is|are)\s*(?:n'?t|not)\s+(?:an?\s+)?(?:app|application|game|folder|program|shortcut)s?(?:\s*,?\s*(?:or|and|nor)\s+(?:an?\s+)?(?:app|application|game|folder|program|shortcut)s?)*\s*,?\s+(?:to|into|in)\s+(?:the\s+)?(?:(?:file|folder)\s+)?(?:name\s+)?(?<to>.{1,60}?)(?:\s+folder)?[.!?]?$", RegexOptions.IgnoreCase) is { Success: true } keepApps)
            return new QuickCommand("gather_desktop", new JsonObject { ["to"] = keepApps.Groups["to"].Value.Trim(), ["keep"] = "apps and games" });
        // "Move every game from this file into the desktop", "move every game from desktop to the new file called games":
        // game shortcuts and game folders go to the place said (the Desktop when none is).
        if (Regex.Match(text.Trim(), @"^(?:please\s+)?(?:move|put|send|take|bring)\s+(?:every|all|any|the|all\s+of\s+the|all\s+the|these|those)?\s*games?(?:\s+(?:from|out\s+of|off|in)\s+(?<from>.{1,60}?))?\s+(?:to|onto|into|on|back\s+(?:to|onto))\s+(?<to>.{1,60}?)[.!?]?$", RegexOptions.IgnoreCase) is { Success: true } games)
        {
            var from = games.Groups["from"].Success ? games.Groups["from"].Value.Trim() : "";
            var to = games.Groups["to"].Value;
            return new QuickCommand("move_games", new JsonObject
            {
                ["from"] = SpokenNames.IsThisOne(from) ? "" : from,
                ["to"] = SpokenNames.IsDesktop(to) ? "" : SpokenNames.Clean(to),
            });
        }
        // "Move 007 First Light, Arc creators, and Call of Duty World War II to desktop": several named things back to the Desktop.
        // Only "move"/"put", and only to the Desktop or to a named file or folder: "take a screenshot and paste it into Discord" is not this.
        if (Regex.Match(text.Trim(), @"^(?:please\s+)?(?:move|put)\s+(?<names>.+?)(?:\s+(?:from|out\s+of|off)\s+(?<from>.{1,60}?))?\s+(?:to|onto|into)\s+(?<to>.{1,60}?)[.!?]?$", RegexOptions.IgnoreCase) is { Success: true } named
            && (SpokenNames.IsDesktop(named.Groups["to"].Value) || Regex.IsMatch(named.Groups["to"].Value, @"\b(?:file|folder)s?\b", RegexOptions.IgnoreCase))
            && GameItems.SplitNames(named.Groups["names"].Value) is { Count: >= 2 } names)
        {
            var from = named.Groups["from"].Success ? named.Groups["from"].Value.Trim() : "";
            var to = named.Groups["to"].Value;
            return new QuickCommand("move_games", new JsonObject
            {
                ["names"] = string.Join(", ", names),
                ["from"] = SpokenNames.IsThisOne(from) ? "" : from,
                ["to"] = SpokenNames.IsDesktop(to) ? "" : SpokenNames.Clean(to),
            });
        }
        // "Move every file to games": the loose files go into that folder. The question says how many, so a no is easy.
        if (Regex.Match(text.Trim(), @"^(?:please\s+)?(?:move|put|send)\s+(?:every|all|any)\s+(?:loose\s+)?files?\s+(?:to|into|in)\s+(?<to>.{1,60}?)[.!?]?$", RegexOptions.IgnoreCase) is { Success: true } every
            && !SpokenNames.IsDesktop(every.Groups["to"].Value))
            return new QuickCommand("gather_desktop", new JsonObject { ["to"] = SpokenNames.Clean(every.Groups["to"].Value) });
        // "Show me file called games": the arrow goes to that folder on the desktop (the name is cleaned in the app).
        if (Regex.Match(text.Trim(), @"^(?:please\s+)?(?:show me|point (?:at|to)|where(?:'s| is))\s+(?:me\s+)?(?:the\s+|a\s+|my\s+)?(?<thing>(?:file|folder)s?\s+(?:called|named)\s+.{1,60}?)(?:\s+is)?[.!?]?$", RegexOptions.IgnoreCase) is { Success: true } pointAt)
            return new QuickCommand("point_at", new JsonObject { ["thing"] = SpokenNames.PointName(pointAt.Groups["thing"].Value) });
        // "Show me the chat where it says Jarvis Steam Profile Bugs": the thing with those words (4 Dec: it searched for a
        // search box instead, and then pointed at "Search").
        if (Regex.Match(text.Trim(), "^(?:(?:no|okay|ok|now)[, ]+)?(?:please\\s+)?(?:show me|point (?:at|to)|where(?:'s| is)|find)\\s+(?:me\\s+)?(?:the|a|my)\\s+(?:chat|conversation|thread|message|email|tab|project|item|link|button|file|folder|video|song|playlist)\\s+(?:where it says|that says|which says|saying|called|named|titled|with)\\s+[\"“']?(?<thing>[^\"”']{2,80}?)[\"”']?(?:\\s+is)?[.!?]*$", RegexOptions.IgnoreCase) is { Success: true } says)
            return new QuickCommand("point_at", new JsonObject { ["thing"] = says.Groups["thing"].Value.Trim().TrimEnd('.', ',') });
        // "Show me." on its own: the folder JARVIS worked on last (the app decides which that is).
        if (Regex.IsMatch(text.Trim().TrimEnd('.', '!', '?'), @"^(?:show me|show it|show me it|where is it|where's it|point at it)$", RegexOptions.IgnoreCase))
            return new QuickCommand("point_at", new JsonObject { ["thing"] = "" });

        // "In Brave, do you see the little box near Grades posting?", "collectible box near Principles of Biology", "read
        // me the ones not checked" (9 Dec, by voice): a box on the screen, found by the words next to it, before any guide.
        if (BoxList(text) is { } boxList) return boxList;
        if (BoxAsk(text) is { } box) return box;
        if (ReadBullets().IsMatch(t))
            return new QuickCommand("look_at_screen", new JsonObject { ["question"] = "Read out the bullet points you can see, word for word, in order. Only what is really written there." });
        if (SeeAsk(t) is { } seeing) return seeing; // long sentences too: "there's one small box in between … show it to me"
        if (t.Length == 0 || t.Length > 80) return null;
        var loose = Loose(text); // keeps dots and "on YouTube"

        if (TeachMacro(text) is { } macro)
            return new QuickCommand("teach_macro", new JsonObject { ["phrase"] = macro.Phrase, ["commands"] = new JsonArray(macro.Commands.Select(c => (JsonNode)c).ToArray()) });
        if (Apps(loose) is { } intoApp) return intoApp;
        // "Focus for 45 minutes", "start a pomodoro": a timer called Focus session (the notch shows it counting down).
        if (FocusSession().Match(t) is { Success: true } focus)
        {
            var minutes = focus.Groups["n"].Success ? int.Parse(focus.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture) : 25;
            // A bare "now focus" is not a timer: it needs a length, or the word session or pomodoro.
            if (minutes is >= 1 and <= 240 && (focus.Groups["n"].Success || t.Contains("session") || t.Contains("pomodoro")))
                return new QuickCommand("set_timer", new JsonObject { ["seconds"] = minutes * 60, ["label"] = "Focus session" });
        }
        if (BareSum(text) is { } bareSum) return bareSum;
        if (ConvertCommand(text) is { } convert) return convert;
        if (DrawCommand(text) is { } draw) return draw;
        if (Everyday(t) is { } everyday) return everyday;
        if (Assistant(t) is { } assistant) return assistant;
        if (ProfilePick(t) is { } profile) return profile;
        if (PlayFile(t, text) is { } file) return file;
        if (AppControl(t) is { } inApp)
        {
            // "In Brave, click Close all": Brave was named first (and tidied away), so it's Brave's button.
            if (inApp.Args["app"] is null && NamesBrave().IsMatch(text.ToLowerInvariant())) inApp.Args["app"] = "Brave";
            return inApp;
        }

        // "Show me where it is": "it" is whatever was just talked about, which the model knows and this rule doesn't
        // (9 Dec: after "show me the time" it guided to "it is" and pointed at a Close button).
        if (ShowMeHow().Match(t) is { Success: true } showHow && !PronounGoal().IsMatch(showHow.Groups["goal"].Value))
        {
            // "Show me where the box that is near Grades posting": a thing by where it is, pointed at, not a how-to guide.
            var goal = showHow.Groups["goal"].Value;
            return RelativeThing.Parse(goal) is not null
                ? new QuickCommand("point_at", new JsonObject { ["thing"] = goal })
                : new QuickCommand("guide", new JsonObject { ["goal"] = goal });
        }

        if (ModeChange().Match(t) is { Success: true } mode)
        {
            var g = mode.Groups;
            var which = g["sassy"].Success ? "sassy" : g["light"].Success ? "light" : g["serious"].Success ? "serious"
                : g["detailed"].Success ? "detailed" : g["brief"].Success ? "brief" : g["quiet"].Success ? "quiet"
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
            if (shot.Groups["send"].Success && shot.Groups["target"].Success) args["send"] = true; // "…paste it to ChatGPT and send it"
            return new QuickCommand("screenshot", args);
        }
        if (PasteShot().Match(t) is { Success: true } paste)
        {
            var pasteArgs = new JsonObject { ["target"] = paste.Groups["target"].Value };
            if (paste.Groups["send"].Success) pasteArgs["send"] = true;
            return new QuickCommand("paste_screenshot", pasteArgs);
        }

        // "press enter", "press control s": keys into the app in front. Only key names, so "press Play" still clicks.
        // "remove the last screenshot": the Recycle Bin, after he says yes (recycle_file asks first).
        // "delete the first screenshot in Claude": the screenshot itself, never typed into the chat.
        if (Regex.Match(t, @"^(?:please\s+)?(?:remove|delete|recycle|trash|bin)\s+(?:the\s+|that\s+|my\s+|this\s+)?(?<ord>(?:first|second|third|fourth|fifth|last|latest|newest|previous)\s+)?screenshot(?:\s+(?:in|on|from|to)\s+[\w ]+)?\s*$") is { Success: true } removeShot)
            return new QuickCommand("recycle_file", new JsonObject { ["file"] = (removeShot.Groups["ord"].Success ? removeShot.Groups["ord"].Value.Trim() : "last") + " screenshot" });
        // "paste" on its own: the screenshot goes where he last pasted it.
        if (Regex.IsMatch(t, @"^(?:please\s+)?paste(?:\s+(?:it|that|the screenshot|the image|it there))?\s*$"))
            return new QuickCommand("paste_screenshot", new JsonObject());
        // "hit enter", "head enter" (voice), "press enter in PowerShell": the key, pressed in that app.
        if (PressKeys().Match(t) is { Success: true } press)
        {
            var keyArgs = new JsonObject { ["keys"] = press.Groups["keys"].Value.Replace(" ", "+") };
            if (press.Groups["app"].Success) keyArgs["app"] = press.Groups["app"].Value.Trim();
            return new QuickCommand("press_keys", keyArgs);
        }
        if (OpenSite().Match(loose) is { Success: true } siteFirst) // "go to example.com" is a site, not a window
            return new QuickCommand("brave_new_tab", new JsonObject { ["site"] = siteFirst.Groups["host"].Value }, ModelIfFails: true);
        // "delete the notes that I have": his notes, to the Recycle Bin after a yes (8 Dec: promised, nothing happened)
        if (DeleteNotes().Match(t) is { Success: true } notes)
            return new QuickCommand("note_delete", new JsonObject { ["note"] = notes.Groups["n"].Success ? notes.Groups["n"].Value : "all" });
        if (MoveApp().Match(t) is { Success: true } move && AppOk(move.Groups["app"].Value))
        {
            var monitor = move.Groups["mon"].Value switch
            {
                "first" or "one" or "1" => "1", "second" or "two" or "2" => "2", "third" or "three" or "3" => "3", var m => m,
            };
            return new QuickCommand("move_window", new JsonObject { ["app"] = move.Groups["app"].Value, ["monitor"] = monitor });
        }
        // "close this Steam store page" / "close this website": the Brave tab in front, not an app
        if (Regex.IsMatch(t, @"^close\s+(?:this|that|the current)\b[\w' .-]*\b(?:tab|page|store|website|site|video|article|chat)$"))
            return new QuickCommand("brave_close_tab", new JsonObject { ["tab"] = "current" });
        if (Regex.IsMatch(t, @"^(?:please\s+)?(?:update|upgrade)\s+(?:yourself|your\s*self|jarvis|you|me|the\s+app|to\s+the\s+latest(?:\s+version)?)[.!?]?$", RegexOptions.IgnoreCase))
            return new QuickCommand("update_jarvis", new JsonObject());
        if (Regex.IsMatch(t, @"^(?:check\s+for\s+(?:an\s+|any\s+)?updates?|(?:is\s+there|any)\s+(?:an\s+)?updates?(?:\s+(?:for\s+(?:you|jarvis)|available))?)[.!?]?$", RegexOptions.IgnoreCase))
            return new QuickCommand("check_update", new JsonObject());
        if (Regex.IsMatch(t, @"^(?:what\s+(?:version|build)\s+(?:are\s+you|is\s+(?:this|jarvis|running))|what(?:'s|\s+is)\s+(?:your|jarvis'?s?)\s+version|jarvis\s+version|version)[.!?]?$", RegexOptions.IgnoreCase))
            return new QuickCommand("jarvis_version", new JsonObject());
        if (MinimizeAllWords().IsMatch(t))
            return new QuickCommand("minimize_all", new JsonObject());
        if (CloseAllWords().IsMatch(t))
            return new QuickCommand("close_all", new JsonObject());
        // Monitors come before window names: "focus monitor one" is a monitor, not a window called "monitor one".
        if (FocusMonitor().Match(t) is { Success: true } mon)
            return new QuickCommand("focus_monitor", new JsonObject { ["monitor"] = mon.Groups["mon"].Value });
        // Desktop tidying: "organize my desktop", "tidy up the desktop by date". Asks how if no way is said.
        // "Rearrange files", "arrange my desktop", "make my desktop look beautiful": the icons in a clean grid, no gaps.
        if (Regex.Match(t, @"^(?:please\s+)?(?:(?:re-?arrange|arrange|line\s+up|straighten(?:\s+out)?|align|neaten)\s+(?:up\s+)?(?:my\s+|the\s+|this\s+)?(?:files?|desktop|desk|disk|icons?|stuff|things|everything|screen)|make\s+(?:my\s+|the\s+|this\s+)?(?:desktop|desk|screen)\s+(?:look|looks)\s+(?:nice|beautiful|good|pretty|clean|neat|tidy|better|sorted))(?:\s+(?:on|for|in)\s+(?:my\s+|the\s+)?(?:desktop|screen))?(?:\s+(?:on\s+)?(?:(?:monitor|screen)\s+(?<mon>one|two|too|three|1|2|3|first|second|third|main|other)|(?<mon>one|two|too|three|1|2|3|first|second|third|main|other)\s+(?:monitor|screen)))?[.!?]?$", RegexOptions.IgnoreCase) is { Success: true } arrange)
        {
            var arrangeArgs = new JsonObject();
            if (arrange.Groups["mon"].Success) arrangeArgs["monitor"] = arrange.Groups["mon"].Value;
            return new QuickCommand("arrange_desktop", arrangeArgs);
        }
        // "Tidy up" on its own means the desktop (the owner: "if I say tidy up, then tidy it up"), and so does "tidy up monitor two":
        // every monitor shows the same Desktop folder. "Tadi"/"tidi" are how speech hears "tidy".
        if (Regex.Match(t, @"^(?:(?:tidy|tidi|tadi|tidey|tidie|organi[sz]e)(?:\s+it)?(?:\s+up)?(?:\s+it)?(?:\s+(?:my\s+|the\s+|this\s+)?(?:desktop|desk|disk|screen|monitor\s+(?<mon>one|two|too|three|1|2|3)|(?<mon>first|second|third|main|other)\s+(?:monitor|screen)))?(?:\s+up)?|(?:clean|sort)(?:\s+up|\s+out)?\s+(?:my\s+|the\s+|this\s+)?desktop)(?:\s+by\s+(?<by>type|date|size))?$") is { Success: true } tidy)
        {
            var tidyArgs = new JsonObject();
            if (tidy.Groups["by"].Success) tidyArgs["by"] = tidy.Groups["by"].Value;
            if (tidy.Groups["mon"].Success) tidyArgs["monitor"] = tidy.Groups["mon"].Value;
            return new QuickCommand("tidy_desktop", tidyArgs);
        }
        // "What do you see on the desktop?" / "what's on my desktop": the Desktop folder's contents, read straight from disk.
        if (Regex.IsMatch(t, @"^(?:what(?:'s| is| do you see| can you see| have i got| do i have)|show me what's|list(?: what's)?)\s+(?:on|in)\s+(?:my|the)\s+desktop$"))
            return new QuickCommand("desktop_items", new JsonObject());
        if (Regex.IsMatch(t, @"^(?:undo|revert)\s+(?:the\s+)?tidy(?:\s+up)?$|^put\s+(?:the\s+)?desktop\s+back$"))
            return new QuickCommand("undo_tidy", new JsonObject());
        // "make a folder called Minecraft" (on the Desktop, or "in Documents"). Matched on the words as said, for the name's capitals.
        if (Regex.Match(text.Trim().TrimEnd('.', '!', '?'), @"^(?:please\s+)?(?:make|create|new|add)\s+(?:a\s+)?(?:new\s+)?(?:folder|file)\s+(?:called|named)\s+(?<name>.{1,60}?)(?:\s+(?:on|in)\s+(?:the\s+|my\s+)?(?<where>desktop|documents|downloads|pictures|music|videos))?$", RegexOptions.IgnoreCase) is { Success: true } make)
            return new QuickCommand("new_folder", make.Groups["where"].Success
                ? new JsonObject { ["name"] = make.Groups["name"].Value, ["where"] = make.Groups["where"].Value }
                : new JsonObject { ["name"] = make.Groups["name"].Value });
        // "Minimize." / "Maximize." on their own: the window in front, the same as "minimize it" (9 Dec replay: "I can't do that").
        if (t is "minimize" or "minimise" or "maximize" or "maximise")
            return new QuickCommand("window_action", new JsonObject { ["action"] = t.StartsWith("mini") ? "minimize" : "maximize", ["app"] = "it" });
        if (WindowVerb().Match(t) is { Success: true } win && AppOk(win.Groups["app"].Value) && !Regex.IsMatch(win.Groups["app"].Value, @"^(?:the\s+)?(?:top|bottom)\b"))
        {
            var verb = win.Groups["verb"].Value;
            var app = win.Groups["app"].Value;
            return verb is "focus" or "switch to" or "bring up" or "go to"
                ? new QuickCommand("focus_window", new JsonObject { ["app"] = app }) // failure is said plainly: the model has no window tools' answer to add
                : new QuickCommand("window_action", new JsonObject
                {
                    ["action"] = verb.StartsWith("minimi") ? "minimize" : verb.StartsWith("maximi") ? "maximize" : verb == "restore" ? "restore" : "close",
                    ["app"] = app,
                });
        }
        if (Opening(t, loose, explorerInFront) is { } opening) return opening;
        // "it" / "that" resolve to the last app he used, inside the window tool (WithWindow).
        if (Resize().Match(t) is { Success: true } resize && AppOk(resize.Groups["app"].Value) && resize.Groups["app"].Value is not ("them" or "both" or "all"))
        {
            var size = resize.Groups["size"].Value switch
            {
                var c when c.StartsWith("cent", StringComparison.Ordinal) || c.StartsWith("middle", StringComparison.Ordinal) => "center",
                "smaller" or "shrink" => "smaller",
                "bigger" or "larger" or "enlarge" => "bigger",
                "full screen" or "fullscreen" => "maximize",
                var h when h.StartsWith("half", StringComparison.Ordinal) || h.StartsWith("left", StringComparison.Ordinal) => "left_half",
                var h when h.StartsWith("right", StringComparison.Ordinal) => "right_half",
                _ => "normal",
            };
            return size == "maximize"
                ? new QuickCommand("window_action", new JsonObject { ["action"] = "maximize", ["app"] = resize.Groups["app"].Value })
                : new QuickCommand("resize_window", new JsonObject { ["app"] = resize.Groups["app"].Value, ["size"] = size });
        }
        if (VideoControl().Match(t) is { Success: true } video)
            return new QuickCommand("youtube", new JsonObject { ["action"] = video.Groups["pause"].Success ? "pause" : "play" });
        if (MusicControl().Match(t) is { Success: true } music)
            return new QuickCommand("media", new JsonObject
            {
                ["action"] = music.Groups["next"].Success ? "next" : music.Groups["prev"].Success ? "previous" : "play_pause",
            });
        // "What's the volume?": read it (9 Dec live test: the model answered "I didn't check the volume" and did nothing).
        if (VolumeAsk().IsMatch(t)) return new QuickCommand("volume", new JsonObject { ["action"] = "get" });
        // "Set a timer for 2 minutes", "a five minute timer for the pizza", "remind me in 10 minutes to call mom" (9 Dec live
        // test: the model named a plain two-minute timer "Focus session", from an old conversation).
        if (TimerFor(t) is { } timer) return timer;
        if (CancelTimer().Match(t) is { Success: true } cancel)
            return new QuickCommand("cancel_timer", new JsonObject { ["which"] = cancel.Groups["all"].Success ? "all" : cancel.Groups["what"].Success ? cancel.Groups["what"].Value : "timer" });
        if (Volume().Match(t) is { Success: true } vol)
        {
            var args = new JsonObject();
            if (vol.Groups["level"].Success) { args["action"] = "set"; args["percent"] = int.Parse(vol.Groups["level"].Value, System.Globalization.CultureInfo.InvariantCulture); }
            else if (vol.Groups["mute"].Success) args["action"] = vol.Groups["mute"].Value;
            else args["action"] = vol.Groups["dir"].Value is "up" or "louder" ? "up" : "down";
            return new QuickCommand("volume", args);
        }

        if (PlainClick().Match(t) is { Success: true } plain && ThingOk(plain.Groups["thing"].Value))
        {
            var plainArgs = new JsonObject { ["control"] = plain.Groups["thing"].Value };
            if (NamesBrave().IsMatch(text.ToLowerInvariant())) plainArgs["app"] = "Brave"; // "And Brave, hit close all"
            return new QuickCommand("click_control", plainArgs, ModelIfFails: true);
        }

        if (explorerInFront) return null; // page commands are for Brave

        // "Steam on the left side, scroll up", "in Steam, scroll up", "scroll up in Steam" (heard "scroll up and Steam"):
        // the scroll, in that app (9 Dec: the model moved Steam to the left monitor instead).
        string? scrollApp = null;
        if (!Scroll().IsMatch(t) && !ScrollEnd().IsMatch(t) && ScrollApp().Match(t) is { Success: true } scrollIn
            && (Scroll().IsMatch(scrollIn.Groups["rest"].Value) || ScrollEnd().IsMatch(scrollIn.Groups["rest"].Value))
            && !NotScrollApp().IsMatch(scrollIn.Groups["app"].Value))
            (scrollApp, t) = (scrollIn.Groups["app"].Value, scrollIn.Groups["rest"].Value);
        if (Scroll().Match(t) is { Success: true } scroll)
        {
            var how = scroll.Groups["how"].Value;
            var screens = how switch { "a bit" or "a little" or "a little bit" or "slightly" => 0.5, "a lot" or "more" => 2.0, _ => 1.0 };
            if (scroll.Groups["times"].Success)
                screens *= scroll.Groups["times"].Value.Split(' ')[0] switch { "twice" or "two" or "2" => 2, "three" or "3" => 3, "four" or "4" => 4, "five" or "5" => 5, _ => 1 };
            var scrollArgs = new JsonObject { ["direction"] = scroll.Groups["dir"].Value, ["screens"] = screens };
            if (scroll.Groups["area"].Success) scrollArgs["area"] = scroll.Groups["area"].Value;
            else if (scroll.Groups["side"].Success) scrollArgs["area"] = "left"; // a site's sidebar (ChatGPT's chats) is on the left
            if (NamesBrave().IsMatch(text.ToLowerInvariant())) scrollArgs["app"] = "Brave"; // "in Brave, scroll up": Brave, whatever is in front
            else if (scrollApp is not null) scrollArgs["app"] = scrollApp;
            return new QuickCommand("page_scroll", scrollArgs);
        }
        if (ScrollEnd().Match(t) is { Success: true } end)
        {
            var endArgs = new JsonObject { ["direction"] = end.Groups["dir"].Value };
            if (end.Groups["area"].Success) endArgs["area"] = end.Groups["area"].Value; // "scroll up to the top on the left side" (9 Dec)
            if (NamesBrave().IsMatch(text.ToLowerInvariant())) endArgs["app"] = "Brave";
            else if (scrollApp is not null) endArgs["app"] = scrollApp;
            return new QuickCommand("page_scroll", endArgs);
        }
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

    /// <summary>
    /// "Open Steam", "open example.com", "search for X on YouTube", "new tab", "play Call of Duty": done
    /// straight away. If it fails (not installed, not a site), the model gets a go instead.
    /// </summary>
    private static QuickCommand? Opening(string t, string loose, bool explorerInFront)
    {
        // "Open YouTube tab", "go to the YouTube tab", "a new YouTube tab", "open YouTube in a new tab": the site's tab.
        // The tool goes to the tab that's already open unless he said new (9 Dec: it opened a second YouTube tab).
        if (SiteTab().Match(t) is { Success: true } siteTab && siteTab.Groups["site"].Value.Trim() is var tabSite
            && (Jarvis.Core.Desktop.Websites.KnownAddress(tabSite) is not null || Domain().IsMatch(tabSite)))
            return new QuickCommand("brave_new_tab", new JsonObject { ["site"] = tabSite }, ModelIfFails: true);
        // "The tab next to it on the right", "the next tab", "the tab on the left": Brave's neighbour tab.
        if (NeighbourTab().Match(t) is { Success: true } neighbour)
            return new QuickCommand("brave_switch_tab", new JsonObject { ["tab"] = neighbour.Groups["prev"].Success ? "previous" : "next" });
        // "Switch back to the dashboard tab": a tab by its title (the app's own tabs first, then Brave's); a miss goes to the model.
        if (SwitchNamedTab().Match(t) is { Success: true } namedTab && namedTab.Groups["name"].Value.Trim() is { Length: >= 2 } tabName
            && Positions.Parse(tabName) is null && tabName is not ("next" or "previous" or "last" or "first" or "other" or "new"))
            return new QuickCommand("brave_switch_tab", new JsonObject { ["tab"] = tabName }, ModelIfFails: true);
        // "How many tabs are open in Brave?", "what tabs do I have open?": read fresh every time, never from memory.
        if (TabsQuestion().IsMatch(t)) return new QuickCommand("brave_tabs", []);
        // "Close the YouTube tab": that site's tab, without the model.
        if (CloseSiteTab().Match(t) is { Success: true } closeTab && closeTab.Groups["site"].Value.Trim() is var closeSite
            && (Jarvis.Core.Desktop.Websites.KnownAddress(closeSite) is not null || Domain().IsMatch(closeSite)))
            return new QuickCommand("brave_close_tab", new JsonObject { ["tab"] = closeSite });
        if (NewTab().IsMatch(t))
            return new QuickCommand(explorerInFront ? "explorer_new_tab" : "brave_new_tab", new JsonObject());
        if (Search().Match(loose) is { Success: true } search)
        {
            var q = search.Groups["q"].Value.Trim().TrimEnd('.', '!', '?');
            if (q.Length is < 2 or > 60 || q is "it" or "that" or "this") return null;
            if (Domain().IsMatch(q)) // "search for example.com" means go there
                return new QuickCommand("brave_new_tab", new JsonObject { ["site"] = q }, ModelIfFails: true);
            var args = new JsonObject { ["search"] = q };
            if (search.Groups["site"].Success && search.Groups["site"].Value != "google") args["site"] = search.Groups["site"].Value;
            return new QuickCommand("brave_new_tab", args, ModelIfFails: true);
        }
        if (OpenSite().Match(loose) is { Success: true } site)
            return new QuickCommand("brave_new_tab", new JsonObject { ["site"] = site.Groups["host"].Value }, ModelIfFails: true);
        // "Open Battlefield 6 from Epic", "play Fortnite from another launcher": that game, from that launcher. With no
        // launcher named, a game comes from Steam (9 Dec: he plays Steam games).
        if (GameFromStore().Match(t) is { Success: true } fromStore && NameOk(fromStore.Groups["name"].Value)
            && Jarvis.Core.Gaming.GameLibrary.StoreNamed(fromStore.Groups["store"].Value) is { } storeName)
            return new QuickCommand("launch_game", new JsonObject { ["game"] = fromStore.Groups["name"].Value, ["store"] = storeName });
        if (PlayGame().Match(t) is { Success: true } play && NameOk(play.Groups["name"].Value))
            return new QuickCommand("launch_game", new JsonObject { ["game"] = play.Groups["name"].Value }, ModelIfFails: true);
        if (OpenThing().Match(t) is { Success: true } open)
        {
            var name = open.Groups["name"].Value;
            // "open YouTube tab", "open the ChatGPT website": the site, opened in a new tab.
            if (SiteSuffix().Replace(name, "") is var bare && bare != name && Jarvis.Core.Desktop.Websites.KnownAddress(bare) is not null)
                return new QuickCommand("brave_new_tab", new JsonObject { ["site"] = bare }, ModelIfFails: true);
            if (name is "file explorer" or "explorer" or "the file explorer")
                return new QuickCommand("open_app", new JsonObject { ["name"] = "File Explorer" }, ModelIfFails: true);
            if (!NameOk(name) || FileWords().IsMatch(name)) return null;
            if (Jarvis.Core.Desktop.Websites.KnownAddress(name) is not null)
                return new QuickCommand("brave_new_tab", new JsonObject { ["site"] = name }, ModelIfFails: true);
            return new QuickCommand("open_app", new JsonObject { ["name"] = name }, ModelIfFails: true);
        }
        return null;
    }

    /// <summary>
    /// A named thing in a desktop app: "in Steam, click Library", "Steam, show me where Battlefield 6 is",
    /// "click Library in Steam", "highlight Battlefield 6", "show me where is Battlefield 6".
    /// Pointing → point_at (no model); clicking → click_control (accessibility action, no mouse).
    /// </summary>
    private static QuickCommand? AppControl(string t)
    {
        string? app = null, verb, thing;
        if (AppFirst().Match(t) is { Success: true } first && AppWordOk(first.Groups["app"].Value)
            && (first.Groups["verb"].Value != "open" || first.Groups["in"].Success))
            (app, verb, thing) = (first.Groups["app"].Value, first.Groups["verb"].Value, first.Groups["thing"].Value);
        else if (AppFirst().Match(t) is { Success: true } place && place.Groups["in"].Success && UiPlace(place.Groups["app"].Value)
            && place.Groups["verb"].Value != "open")
            // "On the game list, show me where Battlefield 6 is": the list is where to look, not an app (in front).
            (verb, thing) = (place.Groups["verb"].Value, place.Groups["thing"].Value);
        else if (AppLast().Match(t) is { Success: true } last && AppWordOk(last.Groups["app"].Value))
            (app, verb, thing) = (last.Groups["app"].Value, last.Groups["verb"].Value, last.Groups["thing"].Value);
        else if (PointOnly().Match(t) is { Success: true } point)
            (verb, thing) = (point.Groups["verb"].Value, point.Groups["thing"].Value);
        else return null;
        // "Show me where it says Close all": the words on screen are "Close all", not "it says Close all".
        thing = SaysPrefix().Replace(thing, "");
        if (!ThingOk(thing)) return null;
        var args = new JsonObject();
        if (app is not null) args["app"] = app;
        // "press space" in an app is a key, not a button called Space in the browser.
        if (verb is "press" or "hit" && thing.Trim().ToLowerInvariant() is "enter" or "return" or "tab" or "space" or "escape" or "esc" or "backspace" or "delete")
        {
            var keyArgs = new JsonObject { ["keys"] = thing.Trim().ToLowerInvariant() };
            if (app is not null) keyArgs["app"] = app;
            return new QuickCommand("press_keys", keyArgs);
        }
        if (verb is "click" or "press" or "hit" or "tap" or "select" or "open")
        {
            args["control"] = thing;
            // With the app named, a miss is reported plainly; the model only guessed wrong tools here before.
            return new QuickCommand("click_control", args, ModelIfFails: app is null);
        }
        // "show me where the Minecraft folder is" points at it on the desktop, the same as a game in Steam. No file search.
        args["thing"] = thing;
        return new QuickCommand("point_at", args);
    }

    /// <summary>
    /// Profiles and accounts on a "who's playing?" screen (Steam's): "show me the first profile on Steam",
    /// "click the last account", "open Dr. Lee profile", "log into Ryan_Abbott1's account". Counted left to
    /// right in the app, the "Add Account" (+) tile never counted. Done without the model, and a miss is said
    /// plainly with the names that are there (the model once took "Dr. Lee" for a website).
    /// </summary>
    private static QuickCommand? ProfilePick(string t)
    {
        if (ProfileNth().Match(t) is { Success: true } nth && Positions.Parse(nth.Groups["which"].Value) is not null)
        {
            var point = nth.Groups["verb"].Value is var v && (v.StartsWith("show", StringComparison.Ordinal) || v.StartsWith("point", StringComparison.Ordinal)
                || v.StartsWith("where", StringComparison.Ordinal) || v == "highlight" || v == "find");
            var args = new JsonObject { [point ? "thing" : "control"] = nth.Groups["noun"].Value, ["position"] = nth.Groups["which"].Value };
            var app = nth.Groups["app1"].Success ? nth.Groups["app1"].Value : nth.Groups["app2"].Success ? nth.Groups["app2"].Value : null;
            // "On Steam profile, show me the first one": the app is Steam, "profile" says which screen.
            if (app is not null) app = Regex.Replace(app, @"\s+(?:profiles?|accounts?|users?|login|screen|page)$", "").Trim();
            if (app is not null && AppWordOk(app)) args["app"] = app;
            return new QuickCommand(point ? "point_at" : "click_control", args);
        }
        if (ProfileNamed().Match(t) is { Success: true } named)
        {
            // "show me where is my YouTube account": the account on that site, not one called "where is my YouTube"
            var name = Regex.Replace(named.Groups["name"].Value.Trim(), @"^(?:where\s+(?:is|are)\s+|where's\s+)?(?:my\s+|the\s+)?", "");
            // "open my YouTube account" is the site; "open the first profile" was handled above.
            if (name.Length < 2 || Positions.Parse(name) is not null || Positions.Split(name) is not null
                || Jarvis.Core.Desktop.Websites.KnownAddress(name) is not null
                || name is "it" or "that" or "this" or "my" or "the" or "a" or "your" or "his" or "her" or "new" or "another" or "steam")
                return null;
            var point = named.Groups["verb"].Value is var v && (v.StartsWith("show", StringComparison.Ordinal) || v.StartsWith("point", StringComparison.Ordinal)
                || v.StartsWith("where", StringComparison.Ordinal) || v == "highlight" || v == "find");
            var args = new JsonObject { [point ? "thing" : "control"] = $"{name} {named.Groups["noun"].Value}" };
            if (named.Groups["app"].Success && AppWordOk(named.Groups["app"].Value)) args["app"] = named.Groups["app"].Value;
            return new QuickCommand(point ? "point_at" : "click_control", args);
        }
        return null;
    }

    /// <summary>
    /// "Play the video JARVIS say", "open the video called JARVIS say my name", "play JARVIS say video on my desktop":
    /// a video or song on this PC, opened in its own player. Before "play X" (a game) and never a website.
    /// "Play the video" alone is the video that's open (VideoControl); "on YouTube" is YouTube.
    /// </summary>
    private static QuickCommand? PlayFile(string t, string said)
    {
        // "on YouTube" is trimmed off t as a place word, so his own words are checked.
        if (said.Contains("youtube", StringComparison.OrdinalIgnoreCase)) return null;
        var m = PlayFileFirst().Match(t);
        if (!m.Success) m = PlayFileLast().Match(t);
        if (!m.Success) return null;
        var name = Jarvis.Core.Files.MediaFiles.CleanSpoken(m.Groups["name"].Value);
        if (name.Length < 2 || name is "it" or "that" or "this" or "again" or "next" or "one" or "the" or "my" or "a" or "that one" or "this one" or "current" or "same") return null;
        if (Positions.Parse(name) is not null || OrdinalStart().IsMatch(name)) return null; // "play the second video" is a page click
        return new QuickCommand("play_file", new JsonObject { ["name"] = name });
    }

    [GeneratedRegex(@"^(?:play|open|start|watch|put on|run)\s+(?:the\s+|my\s+|that\s+)?(?:video|movie|clip|song|audio|recording|mp4|mp3)(?:\s+file)?\s+(?:called\s+|named\s+)?(?<name>.{2,60}?)$")]
    private static partial Regex PlayFileFirst();

    [GeneratedRegex(@"^(?:play|open|start|watch|put on)\s+(?:the\s+|my\s+)?(?<name>.{2,60}?)\s+(?:video|movie|clip|song|mp4|mp3)(?:\s+file)?(?:\s+(?:on|from|in)\s+(?:the\s+|my\s+)?(?:desktop|downloads|videos|music|pc|computer))?$")]
    private static partial Regex PlayFileLast();

    private const string ProfileVerb = @"show me|show|point at|point to|point me to|highlight|find|where's|where is|click on|click|press|tap|select|pick|choose|open|log into|log in to|login to|login into|log onto|sign into|sign in to|switch to|go into|go to|use|enter";

    [GeneratedRegex(@"^(?:(?:in|on)\s+(?<app1>[a-z0-9][a-z0-9' .-]{1,23}?)\s+)?(?<verb>" + ProfileVerb + @")\s+(?:the\s+|my\s+)?(?<which>" + Positions.Words + @")\s+(?:one\s+)?(?:(?!on\b|in\b)[a-z']+\s+){0,2}?(?<noun>profile|account|user|player|steam profile|steam account)s?(?:\s+(?:on|in)\s+(?<app2>[a-z0-9][a-z0-9' .-]{1,23}))?$")]
    private static partial Regex ProfileNth();

    [GeneratedRegex(@"^(?<verb>" + ProfileVerb + @")\s+(?:the\s+)?(?<name>[\w' .-]{2,40}?)(?:'s)?\s+(?:steam\s+)?(?<noun>profile|account)(?:\s+(?:on|in)\s+(?<app>[a-z0-9][a-z0-9' .-]{1,23}))?$")]
    private static partial Regex ProfileNamed();

    /// <summary>Briefing, health check, learning, Google, and routines: fixed phrases, no model.</summary>
    private static QuickCommand? Assistant(string t)
    {
        static QuickCommand Q(string tool, JsonObject? args = null) => new(tool, args ?? []);
        if (BriefMe().IsMatch(t)) return Q("briefing");
        if (WhatsPlaying().IsMatch(t)) return Q("now_playing");
        // "Where are you?", "show yourself": the small bubble pops out of hiding and says he's here.
        if (IslandLocate().IsMatch(t)) return Q("island_locate");
        if (IslandUndercover().IsMatch(t)) return Q("island_undercover");
        // "Move yourself somewhere else, you're covering the area": the bubble moves off that spot and keeps off it a while
        // (9 Dec: the model moved Steam to the other monitor instead).
        if (IslandMove().IsMatch(t)) return Q("island_move");
        // "Move yourself to the right top side", "sit in the top left corner", "stay put": where the bubble sits
        // (9 Dec: "move all the way to the right side" resized a window called "island").
        if (IslandPlaceWords(t, context: false) is { } placed) return placed;
        // "Make yourself bigger": the bubble's size, a step at a time ("minimal" and "normal" are the style below).
        if (IslandSizeTo().Match(t) is { Success: true } sizeTo)
            return Q("island_size", new JsonObject { ["step"] = sizeTo.Groups["max"].Success ? 9 : sizeTo.Groups["min"].Success ? -9 : 0 });
        if (IslandSize().Match(t) is { Success: true } size) return Q("island_size", new JsonObject { ["step"] = size.Groups["up"].Success ? 1 : -1 });
        if (IslandStyle().Match(t) is { Success: true } style) return Q("island_style", new JsonObject { ["minimal"] = !style.Groups["normal"].Success });
        if (LyricsWords().Match(t) is { Success: true } ly)
            return Q("lyrics", new JsonObject { ["action"] = ly.Groups["off"].Success ? "off" : ly.Groups["on"].Success ? "on" : "show" });
        if (ShelfWords().Match(t) is { Success: true } sh) return Q("shelf", new JsonObject { ["action"] = sh.Groups["clear"].Success ? "clear" : "list" });
        if (NotchPageWords().Match(t) is { Success: true } np && NotchPageName(np.Groups["page"].Value) is { } pageName)
            return Q("notch_page", new JsonObject { ["page"] = pageName });
        if (SwapWords().IsMatch(t)) return Q("swap_windows");
        // "Put them side by side": the two he had side by side (or the two in front), not an answer with nothing done.
        if (SideBySideAgain().IsMatch(t)) return Q("side_by_side");
        if (ClearText().IsMatch(t)) return Q("clear_text");
        if (GoToSearch().IsMatch(t)) return Q("point_at", new JsonObject { ["thing"] = "search" });
        if (AppSearch().Match(t) is { Success: true } inApp && inApp.Groups["q"].Value.Trim() is { Length: >= 2 } query)
            return Q("search_in_app", inApp.Groups["app"].Success
                ? new JsonObject { ["query"] = query, ["app"] = inApp.Groups["app"].Value }
                : new JsonObject { ["query"] = query });
        if (DictateWords().IsMatch(t)) return Q("dictation_start");
        if (SummarizeWords().Match(t) is { Success: true } sum) return Q("summarize_page", sum.Groups["q"].Success ? new JsonObject { ["question"] = sum.Groups["q"].Value } : null);
        if (AboutThis().Match(t) is { Success: true } about)
            return Q("summarize_page", new JsonObject { ["question"] = about.Value });
        // "What are you focused on?" is a question about the screen: look, then answer from what is there. No claim of an action.
        if (Regex.IsMatch(t, @"^(?:(?:what|which)(?:'s| is)?\s+(?:(?:monitor|screen|window|app|program|file|folder|page)\s+)?(?:are you|you're|you are|am i|i am|i'm|is)\s+(?:focused|looking|on|in|using)(?:\s+(?:on|at|in))?(?:\s+right(?:\s+now)?)?|what\s+am\s+i\s+(?:looking|focused)\s+(?:at|on)|what(?:'s| is)\s+(?:on|in front of)\s+(?:my|the)\s+screen(?:\s+right(?:\s+now)?)?|what(?:'s| is)\s+in\s+front)[.!?]?$", RegexOptions.IgnoreCase))
            return new QuickCommand("look_at_screen", new JsonObject { ["question"] = "What is on the screen right now, and which app is in front?" }, ModelIfFails: true);
        if (Regex.IsMatch(t, @"^(?:please\s+)?(?:lock\s+(?:my\s+|the\s+|this\s+)?(?:pc|computer|screen|laptop|desktop|machine)|lock\s+it|lock\s+up)[.!?]?$", RegexOptions.IgnoreCase))
            return Q("lock_pc", new JsonObject());
        if (Reload().IsMatch(t)) return Q("brave_reload");
        if (DoctorWords().IsMatch(t)) return Q("doctor");
        if (LearnedWords().IsMatch(t)) return Q("learning_review");
        if (LearnAccept().Match(t) is { Success: true } yes) return Q("learning_accept", new JsonObject { ["which"] = yes.Groups["which"].Success ? yes.Groups["which"].Value : "all" });
        if (LearnReject().Match(t) is { Success: true } no) return Q("learning_reject", new JsonObject { ["which"] = no.Groups["which"].Success ? no.Groups["which"].Value : "all" });
        if (GoogleConnect().IsMatch(t)) return Q("google_connect");
        if (CalendarWords().Match(t) is { Success: true } cal) return Q("calendar", new JsonObject { ["day"] = cal.Groups["tomorrow"].Success ? "tomorrow" : "today" });
        if (MailWords().IsMatch(t)) return Q("unread_mail");
        if (RoutineList().IsMatch(t)) return Q("routines");
        if (RoutineRemove().Match(t) is { Success: true } stop) return Q("remove_routine", new JsonObject { ["which"] = stop.Groups["which"].Value });
        return null;
    }

    /// <summary>A part of the screen named as where to look ("the game list", "the sign in button"), not an app.</summary>
    private static bool UiPlace(string words) => Regex.IsMatch(words, @"(?:^|\s)(?:button|buttons|field|box|link|menu|bar|icon|tab|page|section|list|panel|sidebar)$");

    private static bool AppWordOk(string app) =>
        AppOk(app) && app is not ("double" or "right" or "left" or "just" or "then" or "now" or "also" or "you" or "me" or "i" or "it" or "can you" or "quickly")
        // "show me where is the sign in button": "button" is the thing, not an app (9 Dec replay)
        && !UiPlace(app)
        && !Regex.IsMatch(app, @"^(?:you did|you didn't|you did not|don't|do not|go back|look|looking|see|take a|it)\b");

    /// <summary>A thing to find by name: not "to do X" (that's a guide), not "the second video" (a position), not "it".</summary>
    private static bool ThingOk(string thing) =>
        // "X and Y" names two things: pointing at one of them silently was the "Share" and "Found it" mistake.
        thing.Length is >= 2 and <= 40 && !thing.Contains(" and ", StringComparison.Ordinal) && !OrdinalStart().IsMatch(thing) && !GuideGoalStart().IsMatch(thing)
        && thing is not ("it" or "that" or "this" or "here" or "there" or "them" or "me" or "it for me" or "that one" or "this one");

    private static bool NameOk(string name) =>
        AppOk(name) && !OrdinalStart().IsMatch(name) && name is not ("it" or "that" or "this" or "them" or "something" or "anything" or "one");

    /// <summary>Lower case and without "Jarvis, please, can you", but keeping dots and "on YouTube".</summary>
    private static string Loose(string text)
    {
        var t = text.ToLowerInvariant().Trim().TrimEnd('.', '!', '?', ' ');
        t = DotWord().Replace(t, ".");
        t = LoosePunctuation().Replace(t, " ");
        t = Spaces().Replace(t, " ").Trim();
        return Lead().Replace(t, "").Trim();
    }

    /// <summary>
    /// "When I say let's begin, open Brave and Claude": a phrase the owner teaches that runs several commands.
    /// Each command must be one JARVIS can run instantly ("open brave"), and none may lean on the conversation
    /// ("open these two"): those go to the model, which knows what "these" were.
    /// </summary>
    public static (string Phrase, IReadOnlyList<string> Commands)? TeachMacro(string text)
    {
        var s = text.Trim().ToLowerInvariant().Replace("\u201c", "\"").Replace("\u201d", "\"");
        var m = MacroWhen().Match(s);
        if (!m.Success) m = MacroMeans().Match(s);
        if (!m.Success) return null;
        var phrase = m.Groups["phrase"].Value.Trim().Trim('"', '\'', ',', '.', ' ');
        var actions = m.Groups["actions"].Value;
        actions = Regex.Replace(actions, @"\b(?:and that's it|that's it|that is it|that's all|okay|ok|alright|got it|do you understand(?: what i'm saying)?|do you remember|understood|please|for me|just)\b", " ");
        actions = Regex.Replace(actions, @"[?!.]+", ",");
        if (phrase.Length < 2 || phrase.Split(' ').Length > 8) return null;
        var parts = Regex.Split(actions, @"\s*(?:,\s*and then|,\s*then|\s+and then|\s+then|,\s*and|\s+and|,)\s*")
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var verb = MacroVerb().Match(phrase) is { Success: true } pv ? pv.Value : "open";
        var commands = new List<string>();
        foreach (var part in parts)
        {
            if (Regex.IsMatch(part, @"\b(?:these|those|them|both|everything|all of them|it|that)\b")) return null; // the model knows what these are
            var cmd = MacroVerb().IsMatch(part) ? part : $"{verb} {part}";
            if (MacroVerb().Match(cmd) is { Success: true } v) verb = v.Value;
            if (Match(cmd) is null) return null; // only commands that run instantly
            commands.Add(cmd);
        }
        return commands.Count == 0 ? null : (phrase, commands);
    }

    [GeneratedRegex(@"when(?:ever)? i (?:say|tell you)\s+[""]?(?<phrase>[^,"".?!]+?)[""]?(?:\s*[,:]\s*|\s+(?=(?:i mean|that means|it means|you |should|need to|have to|please|just|then|go ahead|i want you)\b))(?:(?:i mean|that means|it means|you (?:should|need to|have to|must|can|will)|should|need to|have to|please|just|then|go ahead and|i want you to)\s+)*(?<actions>.+)$")]
    private static partial Regex MacroWhen();

    [GeneratedRegex(@"^(?:(?:so|okay|ok|jarvis|now)[, ]+)*remember(?: that)?[,:]?\s+[""]?(?<phrase>[^,"".?!]+?)[""]?\s+means\s+(?<actions>.+)$")]
    private static partial Regex MacroMeans();

    [GeneratedRegex(@"^(?:open|close|launch|start|minimi[sz]e|maximi[sz]e|focus|play|pause|mute|unmute|turn|set|switch to|go to|show|hide|lock)\b")]
    private static partial Regex MacroVerb();

    /// <summary>
    /// Straight into an app's own features: VS Code files and folders, Steam's library, downloads, friends and
    /// store, and Windows Settings pages. Null for anything else.
    /// </summary>
    private static QuickCommand? Apps(string loose)
    {
        var s = loose.Replace(",", " ");
        s = Spaces().Replace(s, " ").Trim();
        if (SummarizeFile().Match(s) is { Success: true } sf
            && Jarvis.Core.Desktop.AppIntegrations.SpokenFileName(sf.Groups["name"].Value) is { } summarizeName && summarizeName.Contains('.'))
        {
            var args = new JsonObject { ["name"] = summarizeName };
            if (sf.Groups["q"].Success) args["question"] = sf.Groups["q"].Value.Trim();
            return new QuickCommand("summarize_page", args);
        }
        var vs = VsCodeName().IsMatch(s);
        if (vs && VsNewFile().Match(s) is { Success: true } nf)
        {
            var args = new JsonObject { ["action"] = "new_file" };
            if (nf.Groups["name"].Success && Jarvis.Core.Desktop.AppIntegrations.SpokenFileName(VsCodeName().Replace(nf.Groups["name"].Value, "").Trim()) is { } fileName)
                args["name"] = fileName;
            return new QuickCommand("vscode", args);
        }
        if (vs && VsOpen().Match(s) is { Success: true } open)
            return new QuickCommand("vscode", new JsonObject { ["action"] = "open", ["name"] = open.Groups["name"].Value.Trim() });
        if (SteamPlace().Match(s) is { Success: true } place)
        {
            var p = place.Groups["place"].Value switch { "friends list" => "friends", "games" => "library", var x => x };
            return new QuickCommand("steam", new JsonObject { ["place"] = p });
        }
        if (WindowsSettings().Match(s) is { Success: true } ws)
        {
            var page = ws.Groups["page"].Value.Trim();
            var windowsSaid = ws.Groups["win"].Success;
            if ((page.Length > 0 || windowsSaid) && !Regex.IsMatch(page, @"^(?:jarvis|hud|your|steam|discord|vs code|brave|chrome|obs)\b")
                && Jarvis.Core.Desktop.AppIntegrations.SettingsPage(page) is not null)
                return new QuickCommand("windows_settings", new JsonObject { ["page"] = page.Length > 0 ? page : "windows" });
        }
        return null;
    }

    [GeneratedRegex(@"^(?:summari[sz]e|explain|review|read|check|what(?:'s| is) in|what does)\s+(?:this\s+|the\s+|my\s+)?(?<name>[\w-]+(?:\.[\w ]{1,12}|\s+dot\s+\w{1,10}))(?:\s+(?:file|script))?(?:\s+(?:do|say))?(?:\s+(?:in|and|on|from)\s+(?:vs code|vscode|visual studio code))?(?:\s+(?:and\s+)?(?<q>(?:what|why|how|is|does|tell)\b.+))?$")]
    private static partial Regex SummarizeFile();

    [GeneratedRegex(@"\b(?:vs code|vscode|visual studio code|v s code)\b")]
    private static partial Regex VsCodeName();

    [GeneratedRegex(@"^(?:(?:(?:in|on|and)\s+)?(?:the\s+)?(?:vs code|vscode|visual studio code)(?:\s+itself)?(?:\s+the app)?\s+)?(?:make|create|add|start|open)\s+(?:me\s+)?(?:a\s+)?new\s+file(?:\s+in\s+(?:vs code|vscode|visual studio code))?(?:\s+(?:and\s+)?(?:call(?:ed)?|name(?:d)?|make)(?:\s+it)?\s+(?<name>.+))?$")]
    private static partial Regex VsNewFile();

    [GeneratedRegex(@"^(?:open|show me|pull up|bring up)\s+(?:the\s+|my\s+)?(?<name>[\w .-]+?)\s+(?:in|on|with)\s+(?:vs code|vscode|visual studio code)$")]
    private static partial Regex VsOpen();

    [GeneratedRegex(@"^(?:open|show me|go to|take me to|bring up|pull up)\s+(?:my\s+|the\s+)?(?:steam\s+(?<place>library|games|downloads|friends list|friends|store|settings)|(?<place>library|downloads|friends list|friends)\s+(?:in|on)\s+steam)$")]
    private static partial Regex SteamPlace();

    [GeneratedRegex(@"^(?:open|show me|go to|take me to|bring up|pull up)\s+(?:the\s+|my\s+)?(?<win>windows\s+)?(?<page>[\w -]*?)\s*settings?(?:\s+page)?$")]
    private static partial Regex WindowsSettings();

    /// <summary>An app name worth trying: a few words, not a tab, page, video, timer or file.</summary>
    private static bool AppOk(string app) =>
        app.Length is > 0 and < 30 && app.Split(' ').Length <= 3 && (!NotAnApp().IsMatch(app) || Jarvis.Core.Desktop.AppNames.IsAlias(app)); // "note bad" is Notepad misheard

    private static int Position(string word)
    {
        if (Numbers.TryGetValue(word, out var n)) return n;
        var digits = new string(word.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, out var d) && d > 0 ? d : 1;
    }

    /// <summary>Lower case, no punctuation, without "Jarvis", "please", "can you", "in Brave" and the like.</summary>
    /// <summary>"Type this into ChatGPT", "type 'hello' and send it", "in ChatGPT type, this is a test". Words are kept as spoken.</summary>
    private static QuickCommand? TypeInto(string text)
    {
        var raw = text.Trim().TrimEnd('.', '!', '?').Trim();
        raw = Regex.Replace(raw, @"^(?:(?:now|and|ok|okay|so|then|please|jarvis|actually|alright|all right)[,]?\s+)+", "", RegexOptions.IgnoreCase);
        // "type here, this is a test": "here" says where, the rest is the text
        var here = Regex.Match(raw, @"^(?<verb>type|write|enter)\s+(?:in\s+)?here[,:]?\s+(?<text>.+)$", RegexOptions.IgnoreCase);
        if (here.Success && Unquote(here.Groups["text"].Value) is { Length: > 0 } hereWords && !DictateWords().IsMatch(Tidy(raw)))
            return new QuickCommand("type_in_page", new JsonObject { ["text"] = hereWords, ["target"] = "here" });
        var m = TypeAfter().Match(raw);
        if (!m.Success) m = TypeBefore().Match(raw);
        if (!m.Success) return null;
        var words = Unquote(m.Groups["text"].Value);
        if (words.Length == 0 || words.Length > 600) return null;
        if (m.Groups["verb"].Value is "write" or "enter" && !m.Groups["target"].Success) return null; // "write me an email" is a request, not a typing job
        if (words.StartsWith("me ", StringComparison.OrdinalIgnoreCase)) return null;
        var target = m.Groups["target"].Success ? Unquote(m.Groups["target"].Value) : null;
        if (target is not null && (target.Length == 0 || Jarvis.Core.Desktop.Websites.KnownAddress(target) is null && !HereWord().IsMatch(target)))
            return null; // a target JARVIS doesn't know ("type hello in Notepad"): the model decides
        var args = new JsonObject { ["text"] = words };
        if (target is not null) args["target"] = target;
        if (m.Groups["send"].Success) args["send"] = true;
        return new QuickCommand("type_in_page", args);
    }

    /// <summary>"Paste it to ChatGPT with a caption, 'this is a test'": the image and the caption go in together.</summary>
    private static QuickCommand? PasteWithCaption(string text)
    {
        var m = PasteCaption().Match(text.Trim().TrimEnd('.', '!', '?').Trim());
        if (!m.Success) return null;
        var target = Unquote(m.Groups["target"].Value);
        var caption = Unquote(m.Groups["caption"].Value);
        if (target.Length == 0 || caption.Length == 0) return null;
        return new QuickCommand("paste_screenshot", new JsonObject { ["target"] = target, ["message"] = caption });
    }

    private static string Unquote(string s) => s.Trim().Trim('"', '\'', '\u201C', '\u201D', ' ').Trim().TrimEnd('.', '!', '?').Trim();

    private static string Tidy(string text)
    {
        var t = Punctuation().Replace(text.ToLowerInvariant(), " ");
        t = Spaces().Replace(t, " ").Trim();
        t = t.Replace("all everything", "everything").Replace("everything all", "everything"); // "minimize all everything"
        t = Lead().Replace(t, "");
        t = Regex.Replace(t, @"^(\w+) \1\b", "$1");                          // "minimize, minimize Claude": said once
        t = Regex.Replace(t, @"\bmake sure (?:that )?(?:it's|it is|its) (on|in)\b", "put it $1"); // "…and make sure it's on the first monitor"
        t = Trail().Replace(t, "");
        return t.Trim();
    }

    [GeneratedRegex(@"^(?:(?<sassy>be sassy|be more sassy|sassy mode|more sass|be cheeky|sass on|turn (?:the )?sass (?:on|up)|personality on|be funny|have some fun)|(?<light>a little sass|light sass|less sass|tone (?:it|the sass) down|be a bit less sassy)|(?<serious>no sass|sass off|turn (?:the )?sass off|be serious|serious mode|be professional|no jokes|stop joking|personality off|strictly business)|(?<detailed>detailed mode|detail mode|be more detailed|give me more detail|talk more|longer answers|explain more)|(?<brief>brief mode|short mode|keep it short|shorter answers|be brief|less detail)|(?<quiet>quiet mode|be quiet mode|only chime|just chime)|(?<mute>mute yourself|mute jarvis|silent mode|stop talking for now|don't talk|text only)|(?<talk>unmute yourself|unmute jarvis|you can talk again|talk to me again|speak again|voice on|loud mode|normal voice))$")]
    private static partial Regex ModeChange();

    [GeneratedRegex(@"^(?:(?<verb>open|play|show|show me|switch to|go to|pick|choose|select|use|focus|close|shut|click|watch)\s+)?(?:the\s+)?(?:(?<which>" + Ordinal + @"|newest|latest|most recent|oldest|top|bottom)\s+(?:one|1|file|project|item)|(?<which>it|that|that one|this one))$")]
    private static partial Regex FollowUpOne();

    [GeneratedRegex("(?:,\\s*)?(?:\"[^\"]*\"|(?<!\\w)'[^']*'(?!\\w)|\u201C[^\u201D]*\u201D)")]
    private static partial Regex QuotedSpan();

    // "plus" splits only before a command word, so "what's 2 plus 2" stays one question.
    [GeneratedRegex(@"\s*(?:,\s*and then|\s+and then|,\s*then|\s+then|,\s*and|\s+and|,\s*plus|\s+plus(?=\s+(?:open|close|minimi[sz]e|maximi[sz]e|focus|press|hit|type|click|paste|take|show|move|resize|play|pause|mute|undo|switch|go|start|run|send|search|scroll|remove|delete|make|new|turn|set)\b)|,?\s*after that,?|,|\.)\s+")]
    private static partial Regex StepSplit();

    [GeneratedRegex(@"^(?:take|grab|make|get|capture)?\s*(?:a|an|the)?\s*(?:screenshot|screen shot|screen capture|snip|snapshot)(?:\s+of\s+(?:the\s+|my\s+)?(?<what>screen|window|this window|area|part of the screen|monitor (?:1|2|one|two)|(?:first|second) monitor|[\w ]{2,20}?))?(?:\s+and\s+(?:paste|put|drop|send|share|post)\s+it\s+(?:in|into|to|on)\s+(?:the\s+)?(?<target>[\w .'-]{2,30}?))?(?:\s+and\s+(?<send>send|submit|enter)(?:\s+it)?)?$")]
    private static partial Regex Screenshot();

    [GeneratedRegex(@"^(?:(?:paste|drop|send|share|post)\s+(?:it|that|this|the screenshot|the image|the picture|the snip|a screenshot|a screen shot|a shot|the shot)|paste)\s+(?:in|into|to|on)\s+(?:the\s+)?(?<target>[\w .'-]{2,30}?)(?:\s+and\s+(?<send>send|submit|enter)(?:\s+it)?)?$")]
    private static partial Regex PasteShot();

    [GeneratedRegex(@"^(?<verb>type|write|enter|input)[,:]?\s+(?<text>.+?)(?:\s+(?:in|into|on)\s+(?<target>[\w .'-]{2,30}?))?(?:,?\s+and\s+(?<send>send)(?:\s+it)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TypeAfter();

    [GeneratedRegex(@"^(?:in|on|into)\s+(?<target>[\w .'-]{2,30}?)[,\s]+(?<verb>type|write|enter)[,:]?\s+(?<text>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TypeBefore();

    [GeneratedRegex(@"^(?:(?:paste|drop|send|share|post)\s+(?:it|that|this|the screenshot|the image|the picture|the snip|a screenshot|a screen shot|a shot|the shot)|paste)\s+(?:in|into|to|on)\s+(?:the\s+)?(?<target>[\w .'-]{2,30}?)[,\s]+(?:with|and)\s+(?:a\s+|the\s+)?(?:caption|message|text|note)[,:]?\s*(?<caption>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PasteCaption();

    [GeneratedRegex(@"^(?:here|this|this page|this tab|the page|the tab|same|same chat|that chat|there|chat|the chat|this chat)$", RegexOptions.IgnoreCase)]
    private static partial Regex HereWord();

    [GeneratedRegex(@"^(?:show me how|teach me how|walk me through(?: how)?|guide me(?: through)?(?: how)?|show me where(?: is| are)?|point me to)\s+(?:to\s+|i can\s+|i\s+)?(?<goal>.{3,})$")]
    private static partial Regex ShowMeHow();

    [GeneratedRegex(@"^(?:it|it is|it's|that|that is|that's|this|this is|them|they|they are|they're|those|these|those are|these are|there|he|she|he is|she is|one|the one|that one|this one)$")]
    private static partial Regex PronounGoal();

    [GeneratedRegex(@"^(?:(?:let's |lets |let me |i want to |i need to |time to )?(?:start |begin )?(?:a |my )?(?:focus|pomodoro|deep work)(?: session| timer| mode| time)?(?: for (?<n>\d{1,3}) ?(?:minutes?|mins?))?|(?:let's |lets |let me |i need to |time to )?(?:focus|concentrate|lock in) for (?<n>\d{1,3}) ?(?:minutes?|mins?))$")]
    private static partial Regex FocusSession();

    [GeneratedRegex(@"^(?:do it|do it for me|you do it|click it|click it for me|press it|press it for me|go ahead|go ahead and do it)$")]
    private static partial Regex GuideDoIt();

    [GeneratedRegex(@"^(?:please\s+)?open\s+(?:it|that|this|them|that one|this one)$")]
    private static partial Regex GuideOpen();

    [GeneratedRegex(@"^(?:(?:close|focus|open|minimi[sz]e|maximi[sz]e|that's|that is|it's|it is|yeah|yes|so|and)\s+)?(?:not bad|not good)$|^(?:close|focus|open|minimi[sz]e|maximi[sz]e)\s+(?:good|bad|fine|great|nice|cool)$")]
    private static partial Regex Remark();

    // "Done. Now what's next?" and "Okay, what's next?" are the same question as "next": the guide moves on, the model doesn't improvise.
    [GeneratedRegex(@"^(?:(?:done|ok|okay|yes|right|got it|now|and)\s+)*(?:next|next step|skip|skip it|skip this step|what's next|what is next|what's the next step|what is the next step)$")]
    private static partial Regex GuideNextStep();

    [GeneratedRegex(@"\b(tabs?|page|video|videos|music|song|timers?|guide|link|result|me|how|everything|all|this one|that one|not bad|not good|good|bad|fine|okay|great|nice|cool)\b")]
    private static partial Regex NotAnApp();

    [GeneratedRegex(@"^(?<verb>minimi[sz]e|maximi[sz]e|restore|close|focus|switch to|bring up|go to)\s+(?:on\s+)?(?:the\s+)?(?<app>[\w' .-]+?)(?:\s+(?:window|app))?$")]
    private static partial Regex WindowVerb();

    [GeneratedRegex(@"^(?:please\s+)?(?:press|hit|head)\s+(?<keys>enter|return|tab|escape|esc|backspace|delete|space|f\d{1,2}|(?:ctrl|control|shift|alt)(?:\s+(?:shift|alt|ctrl|control|[a-z0-9]|f\d{1,2}|enter|tab|space|escape|backspace|delete))+)(?:\s+(?:in|on|to|into)\s+(?:the\s+)?(?<app>[\w' .-]{1,30}?))?$")]
    private static partial Regex PressKeys();

    /// <summary>"minimize everything", "minimize every app you see", "minimize all windows": no single app named.</summary>
    [GeneratedRegex(@"^(?:please\s+|jarvis[\s,]+)*(?:minimi[sz]e|hide)\s+(?:all(?:\s+(?:the\s+)?(?:apps?|windows?|programs?))?|everything|every\s+(?:app|window|program|thing)s?)(?:\s+(?:you\s+see|open|on\s+(?:the\s+)?screen|that'?s\s+open))?[.!?]?$", RegexOptions.IgnoreCase)]
    private static partial Regex MinimizeAllWords();

    /// <summary>"close all the applications", "close everything", "close all the apps that are running right now".</summary>
    [GeneratedRegex(@"^(?:please\s+|jarvis[\s,]+)*(?:close|quit|exit)\s+(?:all(?:\s+(?:of\s+)?(?:the\s+|my\s+)?(?:apps?|applications?|windows?|programs?))?|everything|every\s+(?:app|application|window|program)s?)(?:\s+(?:that\s+are|that'?s|which\s+are|you\s+see|open|opened|running|on\s+(?:the\s+)?screen|right\s+now|now))*[.!?]?$", RegexOptions.IgnoreCase)]
    private static partial Regex CloseAllWords();

    [GeneratedRegex(@"^(?:delete|clear|erase|remove|wipe|get rid of)\s+(?:all\s+(?:of\s+)?)?(?:my|the)\s+(?:(?<n>[\w' -]{2,30}?)\s+note|notes?)(?:\s+(?:that\s+)?i\s+(?:have|made|wrote))?$")]
    private static partial Regex DeleteNotes();

    [GeneratedRegex(@"^(?:move|put|send|throw|drag|make|keep|have)\s+(?:the\s+)?(?<app>[\w' .-]+?)(?:\s+window)?\s+(?:back\s+)?(?:to|on|onto)\s+(?:the\s+)?(?:(?<mon>first|second|third|main|other|left|right|1|2|3)\s+(?:monitor|screen|display)|(?:monitor|screen|display)\s+(?<mon>1|2|3|one|two|three))$")]
    private static partial Regex MoveApp();

    [GeneratedRegex(@"^(?:(?<pause>pause|stop(?=\s))|(?:play|resume|continue|unpause))(?:\s+(?:it|(?:the |this |that |my )?(?:youtube )?(?:video|vid)|(?:the )?youtube(?: video)?))?$")]
    private static partial Regex VideoControl();

    [GeneratedRegex(@"^(?:(?:pause|play|resume)\s+(?:the\s+)?(?:music|song|spotify|track)|(?<next>next|skip)(?:\s+(?:this\s+|the\s+)?(?:song|track))?|(?<next>next song|skip this song)|(?<prev>previous|last)\s+(?:song|track))$")]
    private static partial Regex MusicControl();

    [GeneratedRegex(@"^(?:what(?:'s| is)\s+(?:the|my)\s+(?:volume|sound level)(?:\s+(?:at|now|right now))?|how loud is (?:it|the (?:volume|sound|pc))|(?:current\s+)?volume level|current volume|what volume is it(?: at)?|check (?:the|my) volume)$")]
    private static partial Regex VolumeAsk();

    /// <summary>A timer with its length (and a name, when he gave one), or null.</summary>
    private static QuickCommand? TimerFor(string t)
    {
        var m = TimerWords().Match(t);
        if (!m.Success) return null;
        static double? Number(string word) => word.Trim() switch
        {
            "a" or "an" or "one" => 1, "two" or "too" => 2, "three" => 3, "four" => 4, "five" => 5, "six" => 6, "seven" => 7, "eight" => 8, "nine" => 9,
            "ten" => 10, "eleven" => 11, "twelve" => 12, "fifteen" => 15, "twenty" => 20, "twenty five" => 25, "thirty" => 30, "forty" => 40,
            "forty five" => 45, "fifty" => 50, "sixty" => 60, "ninety" => 90, "half an" or "half a" => 0.5,
            var d when double.TryParse(d, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) => v,
            _ => null,
        };
        static double Unit(string unit) => unit.StartsWith('s') ? 1 : unit.StartsWith('h') ? 3600 : 60;
        if (Number(m.Groups["n"].Value) is not { } n) return null;
        var seconds = n * Unit(m.Groups["unit"].Value);
        if (m.Groups["n2"].Success && Number(m.Groups["n2"].Value) is { } n2) seconds += n2 * Unit(m.Groups["unit2"].Value);
        if (seconds is < 1 or > 86400) return null;
        var args = new JsonObject { ["seconds"] = (int)Math.Round(seconds) };
        if (m.Groups["label"].Success && m.Groups["label"].Value.Trim() is { Length: >= 2 } label) args["label"] = label;
        return new QuickCommand("set_timer", args);
    }

    [GeneratedRegex(@"^(?:cancel|stop|delete|remove|kill|clear)\s+(?:(?<all>all (?:the |my )?(?:timers|reminders|alarms)|every timer)|(?:the|my|that)\s+(?:(?<what>[\w ]{2,30}?)\s+)?(?:timer|reminder|countdown|alarm)(?:\s+for\s+(?:the\s+)?(?<what>[\w ]{2,30}))?)$")]
    private static partial Regex CancelTimer();

    private const string TimerNumber = @"\d{1,4}(?:\.\d)?|a|an|one|two|too|three|four|five|six|seven|eight|nine|ten|eleven|twelve|fifteen|twenty(?: five)?|thirty|forty(?: five)?|fifty|sixty|ninety|half an|half a";
    private const string TimerUnit = @"seconds?|secs?|minutes?|mins?|hours?|hrs?";

    [GeneratedRegex(@"^(?:(?:set|start|make|put on|give me|create)\s+(?:a\s+|an\s+|the\s+|my\s+)?(?:timer|countdown|alarm)\s+(?:for\s+|of\s+|to\s+)?(?<n>" + TimerNumber + @")\s*(?<unit>" + TimerUnit + @")(?:\s+(?:and\s+)?(?<n2>" + TimerNumber + @")\s*(?<unit2>" + TimerUnit + @"))?(?:\s+(?:for|called|named|to)\s+(?:the\s+|my\s+)?(?<label>.{2,40}))?|(?:set|start|make|put on|give me|create)\s+(?:a\s+|an\s+)?(?<n>" + TimerNumber + @")\s*(?<unit>second|minute|hour|sec|min)s?\s+(?:timer|countdown)(?:\s+(?:for|called|named|to)\s+(?:the\s+|my\s+)?(?<label>.{2,40}))?|(?:timer|countdown)\s+(?:for\s+)?(?<n>" + TimerNumber + @")\s*(?<unit>" + TimerUnit + @")|remind me in\s+(?<n>" + TimerNumber + @")\s*(?<unit>" + TimerUnit + @")(?:\s+(?:to|about)\s+(?<label>.{2,40}))?)$")]
    private static partial Regex TimerWords();

    [GeneratedRegex(@"^(?:(?:turn\s+)?(?:the\s+)?volume\s+(?<dir>up|down)|turn it\s+(?<dir>up|down)|make it\s+(?<dir>louder|quieter)|(?<dir>louder|quieter)|(?:set\s+)?(?:the\s+)?volume\s+(?:to\s+)?(?<level>\d{1,3})(?:\s*(?:percent|%))?|(?<mute>mute|unmute)(?:\s+(?:the\s+)?(?:sound|volume|audio|pc|computer))?)$")]
    private static partial Regex Volume();

    [GeneratedRegex(@"[^\w\s']")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(?:(?:and|ok|okay|hey|jarvis|brave|braves|in braves?|on braves?|please|now|so|then|can you|could you|would you|will you|can you please|could you please|i want you to|i need you to|i'd like you to|i would like you to|you need to|you have to|you've got to|you gotta|you should|i want you|go ahead and|try to|try and|make sure to|make sure you|don't search just|do not search just|actually go back and|go back and|just|actually|no|nope|wait|sorry|oh|alright|all right)\s+)+")]
    private static partial Regex Lead();

    [GeneratedRegex(@"(?:\s+(?:please|for me|now|right now|there|over there|jarvis|in brave|on brave|in the browser|on the page|on youtube|in youtube|on screen|on the screen))+$")]
    private static partial Regex Trail();

    [GeneratedRegex(@"(?:^|[.,!?]\s*|\s)(?:i mean|i meant|no wait|wait no|sorry i meant)[,.]?\s+", RegexOptions.IgnoreCase)]
    private static partial Regex SelfCorrection();

    [GeneratedRegex(@"^(?<head>.+?)(?:\s*,\s*(?:or\s+|no\s*,?\s+)?|\s+or\s+|\s+no\s*,?\s+)(?<fix>[^,.!?]+?)\s*,?\s*i mean[.!?]*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingMean();

    private const string VsCode = @"(?:vs ?code|v ?s ?code|visual studio code|visual studio|bs code)";

    [GeneratedRegex(@"^(?:(?:in|on|with|inside)\s+(?<vs1>" + VsCode + @")\s+)?(?:open|load|show|bring up|pull up)\s+(?:up\s+)?(?:the\s+|my\s+)?(?:(?:directory|directly|direct|folder|project|repo|workspace)\s+(?:called\s+|named\s+|for\s+|of\s+)?(?<name>[\w .-]{2,40}?)|(?<name>[\w .-]{2,40}?)\s+(?:directory|directly|direct|folder|project|repo|workspace))(?:\s+(?:in|on|with|into|inside|using)\s+(?<vs2>" + VsCode + @"))?$")]
    private static partial Regex OpenInVsCode();

    private const string Shell = @"(?:power ?shell(?: (?:7|seven|core))?|pwsh|windows terminal|terminal|command prompt|cmd|command line)";

    [GeneratedRegex(@"^(?:(?:in|on|with|inside)\s+(?:a\s+|the\s+|new\s+)*(?<t1>" + Shell + @")\s+)?(?:open|load|show|bring up|pull up|go to|cd into|cd to)\s+(?:up\s+)?(?:the\s+|my\s+)?(?:(?:directory|directly|direct|folder|project|repo)\s+(?:called\s+|named\s+|for\s+|of\s+)?(?<name>[\w .-]{2,40}?)|(?<name>[\w .-]{2,40}?)\s+(?:directory|directly|direct|folder|project|repo))(?:\s+(?:in|on|with|into|inside|using|from)\s+(?:a\s+|the\s+|new\s+)*(?<t2>" + Shell + @")(?:\s+(?:window|tab))?)?$")]
    private static partial Regex OpenInTerminal();

    [GeneratedRegex(@"^(?:open|start|launch|bring up|pull up|run)\s+(?:up\s+)?(?:a\s+|the\s+|new\s+)*(?<t3>" + Shell + @")(?:\s+(?:window|tab))?\s+(?:in|at|for|on|inside|from|to)\s+(?:the\s+|my\s+)?(?<name>[\w .-]{2,40}?)(?:\s+(?:directory|directly|direct|folder|project|repo))?$")]
    private static partial Regex OpenTerminalIn();

    [GeneratedRegex(@"^(?:(?:an?|the)\s+)?(?:monitor|screen|display|left|right|top|bottom|first|second|third|other|main|this|that|background|admin|administrator|elevated)\b")]
    private static partial Regex NotAFolder();

    [GeneratedRegex(@"^(?:what|which)\s+(?:app|application|window|program)\s+(?:am i|i'?m|i m|i am|is)\s+(?:using|focused on)(?:\s+right now)?$|^what\s+(?:am i|i'?m|i m|i am)\s+(?:focused|focusing)(?:\s+on)?(?:\s+right now)?(?:\s+on)?$|^what(?:'s|\s+is|\s+s)\s+(?:in front|focused)(?:\s+right now)?$")]
    private static partial Regex FrontQuestion();

    [GeneratedRegex(@"^(?:please\s+)?(?:fix yourself|fix your(?:self|\s+own)?\s+(?:errors|bugs|problems|issues|code|mistakes)|check (?:yourself|your (?:own )?(?:logs|code)) for (?:errors|bugs|problems|issues|mistakes)|find (?:your|the) (?:own )?(?:errors|bugs|problems|issues|mistakes)|what'?s wrong with you|what is wrong with you|look (?:at|through|into) your (?:own )?(?:logs|errors|code|mistakes)|debug yourself|repair yourself|heal yourself|correct yourself|check your (?:own )?(?:logs|errors|mistakes)|go fix yourself|figure out (?:what'?s|what is) wrong with you)$")]
    private static partial Regex FixYourself();

    [GeneratedRegex(@"\b(?:send|give|pass|hand|forward)\s+(?:it|them|these|those|this|that|the (?:errors|problems|bugs|issues|fix|fixes|mistakes))\s+(?:over\s+)?to\s+(?<who>claude(?: code)?|cloud(?: code)?|codex)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SendToFixer();

    [GeneratedRegex(@"^(?:(?:can|could|would|will) you\s+|please\s+|jarvis[, ]+|hey jarvis[, ]+|i need you to\s+|i want you to\s+)*(?:write|make|create|code|build|generate|program)\s+(?:me\s+)?(?:a |an |some |the )?(?:[\w#+.-]+\s+){0,3}(?:script|program|code|function|class|module|app|application|website|web ?page|html page|batch file|macro|algorithm|calculator|game in [\w#+]+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WriteCodeAsk();

    [GeneratedRegex(@"^(?:stop|stop talking|stop it|okay stop|quiet|be quiet|shh+|hush|shut up|never ?mind|cancel|cancel that|forget it|skip|skip it|enough)$")]
    private static partial Regex Stop();

    [GeneratedRegex(@"(?:^|\s)(?:(?:just|please|ok|okay|no|um|uh)\s+)*(?:wait|hold on|hang on|never ?mind|scratch that)(?:\s+(?:a|one)\s+(?:sec(?:ond)?|minute|moment))?(?:\s+(?:please|jarvis|sir))?\s*$")]
    private static partial Regex Hold();

    [GeneratedRegex(@"^(?:okay\s+)?(?:stand ?by|stand bye|start by|stand by please|go to sleep|that's all|that is all|that's it|that's it for now|we're done|we are done|goodbye|bye|stop listening|go to standby)$")]
    private static partial Regex StandBy();

    [GeneratedRegex(@"^(?:go back(?: to (?:the )?(?:top|main|start)(?: menu)?)?|back|back to (?:the )?(?:top|main|start)(?: menu)?|(?:the )?(?:top|main) menu|stop showing(?: me| it)?|stop (?:the )?(?:guide|guiding)|end (?:the )?guide|exit (?:the )?guide|close (?:the )?guide|hide (?:the )?guide|hide that|close that|that's enough)$")]
    private static partial Regex GuideExit();

    [GeneratedRegex(@"^(?:(?:open|go to|switch to|show|show me|take me to|jump to|move to|select)\s+)?(?:the\s+)?(?<which>" + Ordinal + @"|next|previous)\s+tab$|^(?:open\s+|switch to\s+|go to\s+)?tab\s+(?:number\s+)?(?<which>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten)$")]
    private static partial Regex TabSwitch();

    [GeneratedRegex(@"^close\s+(?:the\s+)?(?<which>" + Ordinal + @"|this|current|the current)\s+tab$|^close\s+tab\s+(?:number\s+)?(?<which>\d{1,2})$")]
    private static partial Regex TabClose();

    [GeneratedRegex(@"^(?:(?:on|in)\s+the\s+(?<area>left|right)(?:\s+(?:side|panel|sidebar|list))?(?:\s+(?:of|in|on|through|under|by|with|where|for)\s+(?:the\s+)?[\w ]{2,30}?)?\s+)?(?:scroll|go|move)\s+(?<dir>down|up)(?:\s+(?<how>a little bit|a little|a bit|slightly|a lot|more))?(?:\s+(?<times>twice|(?:two|three|four|five|2|3|4|5) times))?(?:\s+(?:on|in)\s+(?:the\s+)?(?:(?<area>left|right)(?:\s+(?:side|panel|sidebar))?|(?<side>sidebar|side bar|chats|chat list|history|menu)))?(?:\s+(?:i want|i'd like|i wanna|so i can|to see|show me|i need)\b.*)?$")]
    private static partial Regex Scroll();

    [GeneratedRegex(@"^(?:(?:in|on)\s+)?(?<app>[a-z][\w]*(?: [a-z][\w]*)?)\s+(?<rest>(?:(?:on|in)\s+the\s+(?:left|right)|scroll|go|move|jump)\b.*)$|^(?<rest>(?:scroll|go)\s+(?:up|down)\b.*?)\s+(?:in|and|on)\s+(?<app>[a-z][\w]*(?: [a-z][\w]*)?)$")]
    private static partial Regex ScrollApp();

    [GeneratedRegex(@"^(?:the|a|it|this|that|page|just|now|and|also|then|please|you|me|i|let's|lets|let us|can you|could you|the page|this page|the left|the right|left|right|side|sidebar|up|down)$")]
    private static partial Regex NotScrollApp();

    [GeneratedRegex(@"\b(?:in|on)\s+(?:the\s+)?braves?\b|^(?:and\s+)?braves?\b|\bbrave'?s\b")]
    private static partial Regex NamesBrave();

    [GeneratedRegex(@"^(?:(?:on|in)\s+the\s+(?<area>left|right)(?:\s+(?:side|panel|sidebar|list))?\s+)?(?:(?:just|now|then|and|also)\s+)*(?:scroll|go|jump|move|head)\s+(?:back\s+)?(?:up\s+|down\s+|all the way\s+)?(?:up\s+|down\s+)?to\s+the\s+(?<dir>top|bottom)(?:\s+of\s+the\s+(?:page|list))?(?:\s+(?:on|in)\s+the\s+(?<area>left|right)(?:\s+(?:side|panel|sidebar|list))?)?$")]
    private static partial Regex ScrollEnd();

    [GeneratedRegex(@"^(?:click|click on|open|play|watch|tap|press|select|go to|pick)\s+(?:on\s+)?(?:the\s+)?(?<which>" + Ordinal + @")\s+(?<kind>video|videos|result|results|search result|search results|link|links|button|buttons)$")]
    private static partial Regex ClickNth();

    [GeneratedRegex(@"^(?:open|make|create|start|add)\s+(?:a\s+|another\s+|the\s+)?new\s+tab$")]
    private static partial Regex NewTab();

    [GeneratedRegex(@"^(?:(?:open|go to|switch to|switch over to|switch back to|change to|flip to|bring up|pull up|show me|take me to|jump to|go back to|back to|get me)\s+)?(?:up\s+)?(?:(?:a|another|the|my|that|this)\s+)?(?:(?:new|fresh|brand new)\s+)?(?<site>[a-z0-9][a-z0-9.-]{1,24}(?: [a-z0-9.-]{2,12})?)\s+(?:tab|website tab|site tab)(?:\s+in\s+brave)?$|^(?:open|load)\s+(?:up\s+)?(?<site>[a-z0-9][a-z0-9.-]{1,24}(?: [a-z0-9.-]{2,12})?)\s+in\s+(?:a\s+)?new\s+tab$")]
    private static partial Regex SiteTab();

    [GeneratedRegex(@"^(?:close|shut|get rid of|kill)\s+(?:the|my|that|this)\s+(?<site>[a-z0-9][a-z0-9.-]{1,24}(?: [a-z0-9.-]{2,12})?)\s+tab(?:\s+in\s+brave)?$")]
    private static partial Regex CloseSiteTab();

    [GeneratedRegex(@"^(?:how many tabs(?: are| do i have)?(?: open| opened)?(?: in brave| on brave| right now| now)?|what tabs(?: are| do i have)?(?: open| opened)?(?: in brave| right now| now)?|(?:list|show me|read)(?: me)? (?:my|the|all)?(?: open)? tabs(?: in brave)?|which tab am i on|what tab am i on)$")]
    private static partial Regex TabsQuestion();

    [GeneratedRegex(@"^(?:(?:do|can) you see (?:the |a |an |that |this )?(?<thing>.{3,90}?)(?: (?:on|in) (?:the |my |this )?(?:screen|page|brave|window))?|there(?:'s| is) (?:a |one |an |this )?(?<thing>.{3,90}?) (?:do you see it|can you see it|where is it(?: show (?:it to )?me)?|show it to me|show me where it is|show me it))$")]
    private static partial Regex SeeQuestion();

    [GeneratedRegex(@"^(?:look at (?:it|this|that|the screen|my screen|the screenshot)|have a look(?: at it)?|take a look(?: at it)?|check it|see it)$")]
    private static partial Regex LookOnly();

    /// <summary>
    /// A box he asks about anywhere in what he said (by voice the words come out every which way, 9 Dec: "In price, do you
    /// see the little box near Great's posting?", "I'm looking for a small box, do you see it?", "Show me where the
    /// clickable box is near principle of biology on the right side"): pointed at, never a guide. "Click the box near X"
    /// and "type in the box" are left to the click and typing rules.
    /// </summary>
    private static QuickCommand? BoxAsk(string text)
    {
        var lower = text.ToLowerInvariant().Replace('’', '\'');
        if (Regex.IsMatch(lower, @"\b(?:click|press|tap|type|tick|untick|uncheck|toggle|enter|write|paste|drag|delete|remove)\b(?!\s?box)|\bcheck\b(?!\s?box)|\bselect\b(?!able)"))
            return null;
        var said = RelativeThing.Find(text);
        // "That's not the clickable box", "the other box", "wrong box": the next box on screen.
        if (Regex.IsMatch(lower, @"\b(?:that's|that is|it's|it is|this is|this isn't|that isn't)\s+(?:not\s+)?(?:it|the|that|this|a)\b.*\bbox\b|\b(?:next|other|another|different|wrong)\s+(?:\w+\s+)?box\b")
            && (said is null || RelativeThing.Parse(said) is { NoAnchor: true }) && Regex.IsMatch(lower, @"\b(?:not|isn't|next|other|another|different|wrong)\b"))
            return new QuickCommand("point_at", new JsonObject { ["thing"] = said ?? "box", ["next"] = true });
        if (said is null) return null;
        var whole = Regex.Replace(Regex.Replace(lower, @"[^\w\s']", " "), @"\s+", " ").Trim();
        whole = Regex.Replace(whole, @"^(?:(?:jarvis|okay|ok|so|now|and|um|uh|hey|in brave|on brave|brave)\s+)+", "");
        var asks = Regex.IsMatch(whole, @"\b(?:see|show|where|look|looking|find|point|spot|locate|there's|there is|is there|which|highlight|got)\b|^is\b")
                   || RelativeThing.Parse(whole) is not null;
        if (!asks) return null;
        var args = new JsonObject { ["thing"] = said };
        if (NamesBrave().IsMatch(lower)) args["app"] = "Brave";
        return new QuickCommand("point_at", args);
    }

    /// <summary>
    /// "Read me the ones not checked", "which items are unchecked", "and not checked, can you read me the bullet points?"
    /// (9 Dec: the conversation made up three bullet points without looking): the boxes on screen, read by their labels.
    /// </summary>
    private static QuickCommand? BoxList(string text)
    {
        var b = Regex.Replace(Regex.Replace(text.ToLowerInvariant().Replace('’', '\''), @"[^\w\s']", " "), @"\s+", " ").Trim();
        var negative = Regex.Match(b, @"\b(?:not (?:checked|ticked|marked(?: as done)?|done|completed|complete|finished)|unchecked|unticked|undone|incomplete|unfinished|still to do|left to do)\b");
        var positive = Regex.Match(b, @"\b(?:checked|ticked|marked as done|completed|finished)\b");
        if (!negative.Success && !positive.Success) return null;
        var asksToRead = Regex.IsMatch(b, @"\b(?:read|tell|list|say|which|what|bullet|bullets)\b");
        var listNoun = Regex.IsMatch(b, @"\b(?:bullet points?|bullets|items|boxes|checkboxes|check boxes|ones|to ?dos?|todos|tasks|things|list|checklist|assignments)\b");
        if (!asksToRead || !negative.Success && !listNoun) return null;
        // "Is the box near Grades posting checked?": one box, by its words, is pointed at instead (and its state said).
        if (RelativeThing.Find(text) is { } one && RelativeThing.Parse(one) is { NoAnchor: false }) return null;
        var args = new JsonObject { ["state"] = negative.Success ? "unchecked" : "checked" };
        if (NamesBrave().IsMatch(b)) args["app"] = "Brave";
        return new QuickCommand("list_boxes", args);
    }

    [GeneratedRegex(@"\bread\b(?:\s+(?:me|out|off|us))?\s+(?:all\s+)?(?:the\s+|those\s+|these\s+)?bullet(?:s| points?)?\b")]
    private static partial Regex ReadBullets();

    /// <summary>
    /// "Do you see the box near Grades posting?", "there's a small box between A and B, where is it? show it to me": a
    /// question about the screen, answered by showing it (9 Dec: the conversation said "I don't see a box").
    /// </summary>
    private static QuickCommand? SeeAsk(string t) =>
        SeeQuestion().Match(t) is { Success: true } see && see.Groups["thing"].Value.Trim() is { Length: >= 3 } seen
        && seen is not ("it" or "that" or "this" or "anything" or "me" or "what i see" or "my screen" or "the screen" or "anything wrong")
            ? new QuickCommand("point_at", new JsonObject { ["thing"] = seen }) : null;

    [GeneratedRegex(@"^(?:open|go to|switch to|show me|take me to)\s+(?:the\s+)?(?:(?:tab\s+(?:next to (?:it|this(?: one)?)\s+)?(?:on|to) the (?:(?<prev>left)|right))|(?:(?<prev>previous)|next) tab|tab (?:after|before(?<prev>)) (?:it|this(?: one)?))$")]
    private static partial Regex NeighbourTab();

    [GeneratedRegex(@"^(?:switch|switch back|change|flip|jump back|go back)\s+to\s+(?:the\s+|my\s+)?(?<name>[a-z0-9][\w .'-]{1,30}?)\s+tab(?:\s+in\s+brave)?$")]
    private static partial Regex SwitchNamedTab();

    [GeneratedRegex(@"^(?:search\s+(?<site>youtube|google|amazon|github|reddit|maps)\s+for\s+(?<q>.+)|(?:search|look up|google)\s+(?:for\s+)?(?<q>.+?)(?:\s+(?:on|in)\s+(?<site>youtube|google|amazon|github|reddit|maps))?|(?:open\s+|go to\s+)?(?<site>youtube|amazon|reddit)\s+and\s+search\s+(?:for\s+)?(?<q>.+))$")]
    private static partial Regex Search();

    [GeneratedRegex(@"^(?:open|go to|take me to|pull up|visit|load)\s+(?:up\s+)?(?:the\s+)?(?:website\s+|site\s+)?(?<host>[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,6})$")]
    private static partial Regex OpenSite();

    [GeneratedRegex(@"^[a-z0-9-]+(?:\.[a-z0-9-]+)*\.(?:com|net|org|io|ai|co|gov|edu|tv|me|app|dev|uk|kw|us|gg)$")]
    private static partial Regex Domain();

    [GeneratedRegex(@"^(?:open|launch|run|fire up|load up|pull up)\s+(?:up\s+)?(?:the\s+|my\s+)?(?<name>[\w' -]{2,30}?)(?:\s+(?:app|application|program))?$")]
    private static partial Regex OpenThing();

    [GeneratedRegex(@"^(?:play|launch the game|start the game)\s+(?:the\s+game\s+)?(?<name>[\w' -]{2,30}?)$")]
    private static partial Regex PlayGame();

    [GeneratedRegex(@"^(?:open|launch|start|run|play)\s+(?:the\s+game\s+)?(?<name>[\w' -]{2,30}?)\s+(?:from|on|in|through|via|using|with)\s+(?:the\s+)?(?<store>steam|epic(?: games)?(?: launcher| store)?|xbox(?: app)?|game pass|battle ?net|ea app|origin|ubisoft(?: connect)?|(?:an)?other launcher|a different launcher)$")]
    private static partial Regex GameFromStore();

    [GeneratedRegex(@"\b(files?|folders?|downloads|documents|desktop|pictures|photos|videos?|music|songs?|pdf|docs?|document|recent|newest|latest|last|screenshot|clipboard|hud|dashboard|settings|preset|layout|work|mode|new)\b")]
    private static partial Regex FileWords();

    [GeneratedRegex(@"^(?:" + Ordinal + @"|next|previous)\b")]
    private static partial Regex OrdinalStart();

    private const string PointVerb = @"show me where(?: is| are)?|show me where's|where is|where's|where are|highlight|point at|point to|point me to";

    [GeneratedRegex(@"^(?<in>in |on )?(?<app>[a-z0-9][a-z0-9' .-]{1,23}?) (?<verb>" + PointVerb + @"|click|press|hit|tap|select|open)\s+(?:the\s+)?(?<thing>.{2,40}?)(?:\s+(?:is|are))?$")]
    private static partial Regex AppFirst();

    [GeneratedRegex(@"^(?<verb>" + PointVerb + @"|click|press|hit|tap|select)\s+(?:the\s+)?(?<thing>.{2,40}?)(?:\s+(?:is|are))?\s+(?:in|on)\s+(?<app>[a-z0-9][a-z0-9' .-]{1,23})$")]
    private static partial Regex AppLast();

    [GeneratedRegex(@"^(?<verb>show me where(?: is| are)?|show me where's|highlight|point at|point to|point me to)\s+(?:the\s+)?(?<thing>.{2,40}?)(?:\s+(?:is|are))?$")]
    private static partial Regex PointOnly();

    private const string PickWord = "first|second|third|fourth|1st|2nd|3rd|4th|one|two|three|four|left|right|main|other";

    [GeneratedRegex(@"\b(?:" + PickWord + @")\s*,\s*(?:(?:no|i mean|sorry|wait)\s*,?\s*)?(?<b>" + PickWord + @")\s+(?<noun>monitors?|screens?|displays?|tabs?|ones?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PickedAgain();

    [GeneratedRegex(@"^(?:click|press|hit|tap)(?: on)?\s+(?:the\s+)?(?<thing>.{2,40}?)(?:\s+(?:button|tab|link))?$")]
    private static partial Regex PlainClick();

    [GeneratedRegex(@"^(?:(?:it|that|where it)\s+says|the\s+(?:words?|text)|(?:button|link)\s+(?:that\s+)?says)\s+")]
    private static partial Regex SaysPrefix();

    [GeneratedRegex(@"^(?:remember[,:]?\s+)?(?:whenever|when|if)\s+i\s+say\s+(?<heard>.{2,40}?)[,\s]+(?:that is|that's|it is|it's|i mean|i'm saying|it means|that means|means|is)\s+(?<meant>.{2,40})$", RegexOptions.IgnoreCase)]
    private static partial Regex TeachWord();

    [GeneratedRegex(@"^(?:please\s+)?remember(?:\s+that)?[,:]?\s+(?<fact>(?!(?:to|me)\b).{3,160})$", RegexOptions.IgnoreCase)]
    private static partial Regex RememberFact();

    [GeneratedRegex(@"^(?:focus|go to|switch to|jump to)\s+(?:(?:my|the)\s+)?(?:desktop\s+)?(?:(?<mon>first|second|third|other|left|right|main|1|2|3|one|two|too|three)\s+(?:monitor|screen|display)|(?:monitor|screen|display)\s+(?<mon>first|second|third|other|left|right|main|1|2|3|one|two|too|three))$")]
    private static partial Regex FocusMonitor();

    [GeneratedRegex(@"^(?:(?:i didn't say that|i did not say that|i never said that|that's not what i said|that is not what i said|i didn't ask for that|i did not ask for that|i didn't ask you to do that|i didn't tell you to do that|why did you do that|that's wrong|no that's wrong)(?:\s+(?:no|please))?\s*$|(?:(?:i didn't say that|i did not say that|i never said that|that's not what i said|that is not what i said|i didn't ask for that|i did not ask for that|i didn't ask you to do that|i didn't tell you to do that|why did you do that|that's wrong|no that's wrong|no|wrong)\s+)?(?:undo|undo that|undo it|undo the last (?:one|thing|change)|put it back|put them back|put that back|go back to how it was|change it back|revert|revert that|actually no|no no|no undo that|no put it back|actually undo that|take that back|bring it back|bring that back|bring back the tab|bring the tab back|reopen it|reopen that|reopen the tab|open it again|open that again))$")]
    private static partial Regex UndoWords();

    [GeneratedRegex(@"^(?:stop typing|stop dictation|stop dictating|end dictation|done typing|i'm done typing|finish typing|that's all for typing|dictation off|stop writing)$")]
    private static partial Regex StopDictation();

    [GeneratedRegex(@"^(?:what(?:'s| is)? (?:this|the) (?:song|track|music)(?: called)?|what song is (?:this|playing|that)|what(?:'s| is) playing(?: right now| now)?|what am i listening to|who sings this|who(?:'s| is) singing|name (?:this|that) song|what song is on)$")]
    private static partial Regex WhatsPlaying();

    [GeneratedRegex(@"^(?:(?<normal>normal (?:island|notch)|make (?:the |your )?(?:island|notch) (?:normal|normal size)|(?:island|notch) back to normal|minimal (?:mode )?off)|minimal (?:island|notch)|minimal mode|minimal (?:mode )?on|make (?:the |your )?(?:island|notch) minimal)$")]
    private static partial Regex IslandStyle();

    private const string BubbleNoun = @"(?:yourself|the island|your island|the notch|the bubble|your bubble|the mini hud|your mini hud|the little guy|the small guy|the dot|the small bubble)";

    [GeneratedRegex(@"^(?:make\s+" + BubbleNoun + @"\s+(?:a\s+(?:little\s+|bit\s+|little\s+bit\s+)?)?(?:(?<up>bigger|larger|more visible)|smaller|less big)|(?:(?<up>bigger)|smaller)\s+(?:island|bubble|notch|mini hud)|grow|shrink|" + BubbleNoun + @"\s+(?:is\s+)?(?:too\s+(?:small|tiny)(?<up>)|too\s+big))$")]
    private static partial Regex IslandSize();

    [GeneratedRegex(@"^(?:make\s+" + BubbleNoun + @"\s+(?:(?<min>tiny|really small|super small|as small as (?:you can|possible)|the smallest)|(?<max>huge|really big|super big|as big as (?:you can|possible)|the biggest)|(?:normal|regular|default)(?: size)?)|" + BubbleNoun + @"\s+(?:back\s+)?to\s+(?:normal|default|regular)\s+size|(?:normal|default)\s+(?:bubble|island)\s+size)$")]
    private static partial Regex IslandSizeTo();

    [GeneratedRegex(@"^(?:where\s+(?:are|r)\s+you(?:\s+at)?|where\s+(?:did|have)\s+you\s+go(?:ne)?|where'd\s+you\s+go|where(?:\s+is|'s)\s+(?:the\s+)?(?:island|notch|bubble|mini hud|little guy|small bubble)|wheres\s+(?:the\s+)?(?:island|notch|bubble|mini hud)|show\s+yourself|come\s+out(?:\s+come\s+out)?(?:\s+wherever\s+you\s+are)?|come\s+back(?:\s+out)?|pop\s+(?:up|out)|i\s+can't\s+find\s+you|i\s+can\s+not\s+find\s+you|i\s+lost\s+you|i\s+miss\s+you)$")]
    private static partial Regex IslandLocate();

    [GeneratedRegex(@"^(?:go\s+undercover|undercover(?:\s+mode)?|hide\s+yourself|go\s+hide|tuck\s+(?:yourself\s+)?(?:in|away)|get\s+out\s+of\s+my\s+way|move\s+out\s+of\s+my\s+way)$")]
    private static partial Regex IslandUndercover();

    private const string MoveSelf = @"(?:move yourself(?: somewhere else| away| out of the way| over| a bit| from there| from here)?|move (?:the |your )?(?:island|bubble|mini hud|dot|little guy)(?: somewhere else| away| out of the way)?|move (?:out of the way|away|over)|(?:you're|you are) (?:covering|blocking|hiding|in front of|on top of|over) (?:something|the area|it|that|this|my (?:stuff|work|screen|tabs?)|the (?:button|tab|tabs|thing|text|screen|menu|area)|everything)|(?:you're|you are) in (?:my|the) way(?: there)?|get off (?:it|that|my screen|the tabs?)|go somewhere else|find (?:a|another) (?:spot|place))";

    [GeneratedRegex(@"^" + MoveSelf + @"(?:\s+" + MoveSelf + @")*$")]
    private static partial Regex IslandMove();

    /// <summary>
    /// After an island command (moved, placed, resized, found): the short follow-ups that mean him. "Still covering",
    /// "further", "move" → move further off; "move all the way to the right side", "put it in the top right" → there;
    /// "stay there" → pinned; "go back" → where he was; "smaller" stays the size's (Comparative). Null otherwise.
    /// </summary>
    public static QuickCommand? IslandFollowUp(string text, bool afterSize = false)
    {
        var t = Tidy(text);
        if (t.Length == 0) return null;
        if (IslandPlaceWords(t, context: true) is { } placed) return placed;
        if (IslandMoveWords(t, afterSize) is { } moved) return moved;
        if (IslandMove().IsMatch(t)) return new QuickCommand("island_move", []);
        if (IslandBack().IsMatch(t)) return new QuickCommand("island_place", new JsonObject { ["spot"] = IslandPlace.Arg(PlaceSpot.Back) });
        if (IslandSizeWords().Match(t) is { Success: true } size) return new QuickCommand("island_size", new JsonObject { ["step"] = size.Groups["up"].Success ? 1 : -1 });
        return null;
    }

    private static QuickCommand? IslandMoveWords(string t, bool afterSize)
    {
        if (IslandStillCovering().IsMatch(t)) return new QuickCommand("island_move", []);
        if (!afterSize && IslandFurther().IsMatch(t)) return new QuickCommand("island_move", []);
        return null;
    }

    /// <summary>"Move yourself to the top right", "go to the left side", "stay put", "find your own spot" (context: no "yourself" needed).</summary>
    private static QuickCommand? IslandPlaceWords(string t, bool context)
    {
        t = Regex.Replace(t, @"\s+(?:buddy|mate|dude|bro|sir|my friend|jarvis)$", ""); // "…to the corner on the left, buddy"
        static QuickCommand Place(PlaceSpot spot) => new("island_place", new JsonObject { ["spot"] = IslandPlace.Arg(spot) });
        if (IslandStay().IsMatch(t) || context && IslandStayAfter().IsMatch(t)) return Place(PlaceSpot.Here);
        if (IslandAuto().IsMatch(t)) return Place(PlaceSpot.Auto);
        if (IslandGo().Match(t) is not { Success: true } m) return null;
        if (IslandPlace.Parse(m.Groups["where"].Value) is not { } spot) return null;
        var self = m.Groups["self"].Success ? m.Groups["self"].Value : "";
        var verb = m.Groups["verb"].Value;
        var where = m.Groups["where"].Value;
        var sitVerb = verb is "sit" or "stay" or "hang" or "dock" or "park" or "live" or "rest" or "perch";
        var goSide = verb is "go" or "head" && Regex.IsMatch(where, @"\b(?:side|corner|edge)\b");
        var mine = self.Length > 0 && self != "it";
        if (self == "it" && !context) return null;          // "put it on the right side" is a window, unless he was just moved
        if (!mine && !context && !(sitVerb || goSide) ) return null;
        if (spot == PlaceSpot.Bottom && !mine && !context) return null;
        return Place(spot);
    }

    [GeneratedRegex(@"^(?<verb>move|put|take|bring|send|get|place|park|stick|slide|glide|jump|go|sit|stay|hang|dock|pop|live|rest|head|perch|shift|scoot|shuffle|hop|nudge|drift|float|budge|relocate|reposition)\s+(?:(?<self>yourself|your self|it|the island|your island|the bubble|your bubble|the mini hud|your mini hud|the dot|the little guy|the small guy|the small bubble|the notch|your notch)\s+)?(?:(?:all|the|way|over|up|back|down|straight|just|right|please)\s+)*?(?:(?:to|in|into|on|onto|at|toward|towards|by|over to|up to|down to|in to)\s+)?(?<where>(?:(?:the|my|your|very|far|top|upper|bottom|lower|left|right|middle|center|centre|hand|most|side|corner|edge|part|end|a|bit|little|slightly|touch|tad|more|of|on|screen|monitor|display|to|up|down)\b\s*)+)$")]
    private static partial Regex IslandGo();

    [GeneratedRegex(@"^(?:stay put|stay (?:right )?(?:there|here) (?:island|bubble)|(?:you|yourself) stay (?:put|there|here)|don't move (?:from there|anymore|around)|stop moving(?: around)?|keep still|stay still|park (?:yourself|it) (?:there|here)|stay where you are|that's (?:a )?good (?:spot|place)(?: stay there)?)$")]
    private static partial Regex IslandStay();

    [GeneratedRegex(@"^(?:stay|stay there|stay here|right there|stay right there|leave it there|keep it there|keep it here|that's good stay there|good stay there|perfect stay there|perfect|that's perfect|that's good|good|don't move)$")]
    private static partial Regex IslandStayAfter();

    [GeneratedRegex(@"^(?:(?:go|move|put yourself)\s+)?(?:wherever you (?:want|like)|find (?:your own|a good|a clear|your) (?:spot|place)|choose (?:your own|a) (?:spot|place)(?: yourself)?|pick (?:your own|a) (?:spot|place)(?: yourself)?|be smart(?: again| about it)?|(?:go )?back to (?:your|the) (?:own |usual |smart )?(?:spot|place|home)|smart (?:mode|spot)(?: on)?)$")]
    private static partial Regex IslandAuto();

    [GeneratedRegex(@"^(?:(?:no|nope|still|yes|yeah|ok|okay|so|and|but|well|dude|bro|man)\s+)*(?:(?:you're|you are|it's|it is|that's|that is|you still|still)\s+)?(?:still\s+)?(?:covering|blocking|hiding|in (?:my|the) way|on top of (?:it|that|something|the \w+|my \w+)|over (?:it|that|the \w+|my \w+)|there|in front(?: of it)?)(?:\s+(?:it|something|stuff|that|this|things|the \w+|my \w+|everything|the screen|my screen))?(?:\s+(?:still|again|too|man|dude|bro))?$")]
    private static partial Regex IslandStillCovering();

    [GeneratedRegex(@"^(?:further|farther|more|a (?:bit|little|little bit) more|keep going|even (?:further|farther|more)|further away|farther away|further still|move (?:further|farther|more|again|it|over|away|on|along|somewhere else)(?: away| please| again)?|not enough|that's not enough|not far enough|not there(?: either)?|no not there|not there either|somewhere else|go away|go somewhere else|move|still|nope still|not good|go further|go farther|go away from there|get out of there)$")]
    private static partial Regex IslandFurther();

    [GeneratedRegex(@"^(?:go back|back|go back where you were|back where you were|go back to where you were|go back there|put yourself back|move back|undo that move|bring yourself back|come back here)$")]
    private static partial Regex IslandBack();

    [GeneratedRegex(@"^(?:make (?:the size|it|your size|yourself) (?:a (?:bit |little )?)?(?:(?<up>bigger|larger)|smaller)|(?:(?<up>bigger)|smaller) size|size (?:(?<up>up)|down))$")]
    private static partial Regex IslandSizeWords();

    [GeneratedRegex(@"^(?:(?<on>turn on (?:the )?lyrics|lyrics on|enable lyrics)|(?<off>turn off (?:the )?lyrics|lyrics off|hide (?:the )?lyrics|disable lyrics|no lyrics)|show (?:me )?(?:the )?lyrics|(?:open|pull up) (?:the )?lyrics|what are the lyrics|sing along)$")]
    private static partial Regex LyricsWords();

    [GeneratedRegex(@"^(?:(?<clear>clear (?:the |my )?shelf|empty (?:the |my )?shelf|clear (?:the )?shelf files)|what(?:'s| is) on (?:the |my )?shelf|show (?:me )?(?:the |my )?shelf|open (?:the |my )?shelf)$")]
    private static partial Regex ShelfWords();

    [GeneratedRegex(@"^(?:open|show|pull up|show me)\s+(?:the\s+)?(?:notch|island|dynamic island)(?:\s+(?:on|with)\s+(?:the\s+|my\s+)?(?<page>music|now playing|lyrics|today|calendar|timers|shelf|clipboard|notes))?$|^show (?:me )?(?:my |the )?(?<page>now playing|today page|today|notch timers|notch notes)$")]
    private static partial Regex NotchPageWords();

    private static string? NotchPageName(string spoken) => spoken.Trim() switch
    {
        "" => "today",
        "music" or "now playing" => "music",
        "lyrics" => "lyrics",
        "today" or "today page" or "calendar" => "today",
        "timers" or "notch timers" => "timers",
        "shelf" => "shelf",
        "clipboard" => "clipboard",
        "notes" or "notch notes" => "notes",
        _ => null,
    };

    [GeneratedRegex(@"^(?:delete|clear|erase|remove)(?:\s+(?:that|this|it|the text|what you typed|what i said|the message|the box|the text box|the message box|the search box|the search bar|the field|everything|all of it|all))?(?:\s+(?:in|from)\s+(?:the\s+)?(?:box|chat|chatgpt|message box|search box|search bar))?$")]
    private static partial Regex ClearText();

    [GeneratedRegex(@"^(?:go to|open|click|click on|show me|take me to|use)\s+(?:the\s+)?search(?:\s+(?:bar|box|field))?$")]
    private static partial Regex GoToSearch();

    [GeneratedRegex(@"^(?:(?:in|on|use)\s+(?:the\s+)?search\s+(?:bar|box|field)\s+(?:search|type|look)(?:\s+up)?(?:\s+for)?\s+(?<q>.+)|(?:search|look)(?:\s+up)?(?:\s+for)?\s+(?<q>.+?)\s+in\s+(?:the\s+)?(?:search\s+(?:bar|box)|my\s+library|library|this\s+app|the\s+app|(?<app>steam|discord|spotify)(?:\s+library)?))$")]
    private static partial Regex AppSearch();

    [GeneratedRegex(@"^(?:swap them|swap|swap sides|switch sides|swap the windows|swap windows|flip them|flip it|flip the windows|switch them around|swap them around|(?:switch|swap|change) (?:the )?(?:positions?|places|spots)(?: between them| of them)?)$")]
    private static partial Regex SwapWords();

    [GeneratedRegex(@"^(?:(?:put|make|place|set|bring|have)\s+(?:them|these|those|both|both of them|them both|the two|the two windows|the windows)\s+(?:back\s+)?side by side(?:\s+again)?|side by side(?:\s+again)?)$")]
    private static partial Regex SideBySideAgain();

    [GeneratedRegex(@"^(?:type what i say|type what i'm saying|type what i tell you|type everything i say|write what i say|write down what i say|dictate|dictation|start dictation|dictation mode|take dictation|type for me|start typing for me|start typing|type after me)(?:\s+(?:here|in here|in this|into this|in there|in this box|in the box|in chatgpt|in steam|for me|now))*$")]
    private static partial Regex DictateWords();

    [GeneratedRegex(@"^(?:what's this (?:page|video|article|site) about|what is this (?:page|video|article|site) about|summari[sz]e (?:this|the) (?:page|video|article|tab|site)|summari[sz]e it|give me (?:a |the )?summary(?: of (?:this|the) (?:page|video|article))?|tl ?dr|what does this (?:page|video|article) say about (?<q>.{3,60})|what is (?:the|this) video saying)$")]
    private static partial Regex SummarizeWords();

    /// <summary>A question about what's in the app in front: "what do you see on this file", "explain this code", "what's wrong with this script".</summary>
    [GeneratedRegex(@"^(?:what(?:'s| is)?(?: do you| can you)? see (?:on|in) (?:this|the|my) (?:file|code|script|page|document|doc|window|app|terminal|output)|what(?:'s| is) (?:in|on) (?:this|the|my) (?:file|code|script|document|doc|window|terminal|output)|summari[sz]e (?:this|the|my) (?:file|code|script|document|doc|window|app|terminal|output|function|class|chat|conversation|thread|email|message)|explain (?:this|the|my) (?:file|code|script|function|class|error|output|document|window)|what does (?:this|the) (?:file|code|script|function|class|error|output) (?:do|say|mean)|what(?:'s| is) wrong with (?:this|the|my) (?:file|code|script|function|class|output)|review (?:this|the|my) (?:file|code|script)|read (?:me )?(?:this|the) (?:file|code|script|document|error|output)(?: to me)?|is (?:this|the|my) (?:code|script|file) (?:ok|okay|right|correct|good))$")]
    private static partial Regex AboutThis();

    [GeneratedRegex(@"^(?:reload|refresh)(?:\s+(?:the|this|my))?(?:\s+(?:page|tab|website|site|web page))?$")]
    private static partial Regex Reload();

    [GeneratedRegex(@"\s+(?:tab|in a new tab|in new tab|website|site|page|web page)$")]
    private static partial Regex SiteSuffix();

    [GeneratedRegex(@"^(?:(?:ok|okay|perfect|great|nice|cool|awesome|got it|good|alright|that's it|that is it|that's all|all right)\s+)?(?:thank you|thank you so much|thanks|thanks a lot|thanks so much|thank you very much|cheers)(?:\s+(?:jarvis|sir|buddy|man))?(?:\s+(?:that's it|that is it|that's all|that is all))?$")]
    private static partial Regex Thanks();

    [GeneratedRegex(@"^(?:to|i|how|you|we)\b")]
    private static partial Regex GuideGoalStart();

    [GeneratedRegex(@"^(?:good morning|morning briefing|my briefing|brief me|give me (?:my |the |a )?(?:morning )?briefing|daily briefing|what's my day (?:look|looking) like|how does my day look|what does my day look like)$")]
    private static partial Regex BriefMe();

    [GeneratedRegex(@"^(?:run (?:a |the )?(?:health )?check|health check|check yourself|run diagnostics|diagnose yourself|are you okay|are you ok|are you working|is everything working|self check|doctor|run (?:the )?doctor|system check)$")]
    private static partial Regex DoctorWords();

    [GeneratedRegex(@"^(?:tell me )?(?:what (?:have|did) you (?:learn|learned|learnt|notice|noticed)|what you (?:learned|learnt|noticed)|any suggestions|show me what you (?:learned|learnt)|what can you learn)(?: from me| today| so far| lately| about me)?$")]
    private static partial Regex LearnedWords();

    [GeneratedRegex(@"^(?:(?:yes )?learn (?:them|it|those|all|all of them|everything|them all)|(?:yes )?accept(?: (?:them|all|all of them|it|them all|everything))?|(?:learn|accept) (?:number |numbers )?(?<which>(?:\d+|one|two|three|four|five|first|second|third|fourth|fifth)(?:(?: and | |, ?)(?:\d+|one|two|three|four|five|first|second|third|fourth|fifth))*))$")]
    private static partial Regex LearnAccept();

    [GeneratedRegex(@"^(?:don't learn (?:them|it|those|any of them)|reject (?:them|all|all of them|it)|skip (?:them|all of them)|forget (?:the )?suggestions|(?:reject|don't learn) (?:number |numbers )?(?<which>(?:\d+|one|two|three|four|five|first|second|third|fourth|fifth)(?:(?: and | |, ?)(?:\d+|one|two|three|four|five|first|second|third|fourth|fifth))*))$")]
    private static partial Regex LearnReject();

    [GeneratedRegex(@"^(?:connect|link|sign in to|log in to|set up) (?:my )?(?:google|gmail|google account|google calendar|calendar|email)(?: account)?$")]
    private static partial Regex GoogleConnect();

    [GeneratedRegex(@"^(?:what's on my calendar|what is on my calendar|what's on my schedule|what is my schedule|my schedule|my calendar|check my calendar|do i have anything|do i have any meetings|any meetings|what meetings do i have)(?: for)?(?: (?:today|(?<tomorrow>tomorrow)))?$")]
    private static partial Regex CalendarWords();

    [GeneratedRegex(@"^(?:any new emails?|any new mail|do i have (?:any )?(?:new |unread )?(?:emails?|mail)|check my (?:email|emails|mail|inbox)|read my (?:emails?|mail)|unread emails?|what's in my inbox|new emails?)$")]
    private static partial Regex MailWords();

    [GeneratedRegex(@"^(?:what are you watching|what are you keeping an eye on|list (?:my )?(?:routines|watches|daily reminders)|my routines|my daily reminders|what (?:are my|do i have for) daily reminders)$")]
    private static partial Regex RoutineList();

    [GeneratedRegex(@"^(?:stop watching|don't watch|stop the daily reminder(?: to| for| about)?|cancel (?:the |my )?daily reminder(?: to| for| about)?|remove (?:the |my )?(?:daily reminder|watch|routine)(?: to| for| about| on)?)\s+(?<which>.{2,40})$")]
    private static partial Regex RoutineRemove();

    [GeneratedRegex(@"^(?:make|set|resize|turn)\s+(?:the\s+)?(?<app>[\w' -]+?)(?:\s+window)?\s+(?:(?:a|even|little|bit|lot|much|more|slightly|way)\s+)*(?<size>smaller|bigger|larger|normal size|normal|regular size|default size|half (?:the )?screen|half size|left half|right half|full screen|fullscreen)$|^(?<size>shrink|enlarge)\s+(?:the\s+)?(?<app>[\w' -]+?)(?:\s+window)?$|^(?:put|snap|move)\s+(?:the\s+)?(?<app>[\w' -]+?)(?:\s+window)?\s+(?:on|to)\s+the\s+(?<size>left half|right half)(?:\s+of\s+the\s+screen)?$|^(?<size>center|centre)\s+(?:the\s+)?(?<app>[\w' -]+?)(?:\s+window)?(?:\s+(?:on|in)\s+(?:the|my)\s+(?:screen|monitor))?$|^(?:put|move|place|bring)\s+(?:the\s+)?(?<app>[\w' -]+?)(?:\s+window)?\s+(?:(?:a\s+)?(?:little\s+)?(?:bit\s+)?(?:to\s+the\s+(?:left|right)\s+)?(?:to\s+(?<size>center|centre)\s+it|(?:on|in|to|into)\s+the\s+(?<size>center|centre|middle)(?:\s+of\s+(?:the|my)\s+(?:screen|monitor))?))$")]
    private static partial Regex Resize();

    [GeneratedRegex(@"^(?:youtube|google|amazon|github|reddit|maps)$")]
    private static partial Regex SearchSites();

    [GeneratedRegex(@"\s+dot\s+(?=[a-z]{2,6}\b)")]
    private static partial Regex DotWord();

    [GeneratedRegex(@"[^\w\s'.-]|(?<!\w)\.|\.(?!\w)")]
    private static partial Regex LoosePunctuation();
}
