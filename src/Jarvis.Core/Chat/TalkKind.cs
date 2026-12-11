using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// Is this conversation ("how are you", "we have so much work to do", "what do you think of…") or something
/// to do on the PC? Conversation goes to the model with no tools at all: it can't misfire a tool, it isn't
/// mistaken for a false claim, and it's quicker. Conservative: anything that names a PC thing, starts with
/// an action word, or answers a question JARVIS asked goes the usual way. If the model still decides it's an
/// action, it replies ACTION and the request goes the usual way after all.
/// </summary>
public static partial class TalkKind
{
    /// <summary>The word the model replies with when a "conversation" was really a request to do something.</summary>
    public const string ActionMarker = "ACTION";

    public static bool IsChat(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"[^\w\s']", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        t = Regex.Replace(t, @"^(?:(?:jarvis|hey|hi jarvis|okay|ok|so|well|now|and|um|uh)\s+)+", "");
        // "Yes, play that", "actually move it to the second", "I need you to move yourself…", "then do it": the lead-in
        // isn't the request (9 Dec: all four were answered as conversation, two with a claim nothing was done).
        t = Lead().Replace(t, "");
        if (t.Length == 0) return false;
        if (Answer().IsMatch(t)) return false;
        // teaching him something ("when I say…", "remember…") is for the tools, even with no PC word in it
        if (Teaching().IsMatch(t)) return false;      // "yes", "the second one": an answer to his question, with tools
        // "Do you want to fight?", "can you help me with some code?": a question to him, not an order,
        // unless it names something on the PC ("can you open Steam" still has "open" in PcWords' reach below).
        var asking = QuestionToHim().IsMatch(t);
        if (!asking && FirstWordAction().IsMatch(t)) return false;
        if (asking && ActionAfterQuestion().IsMatch(t)) return false;
        if (PcWords().IsMatch(t)) return false;
        return true;
    }

    /// <summary>
    /// Whether the words ask for anything to be done at all: an action word anywhere, or a PC thing named. "Like, he's
    /// not." (half a sentence caught from the room) doesn't, so a reply that claims it did something is wrong, not a request.
    /// </summary>
    public static bool AsksToDo(string text)
    {
        var t = Regex.Replace(Regex.Replace(text.ToLowerInvariant(), @"[^\w\s']", " "), @"\s+", " ").Trim();
        return AnyAction().IsMatch(t) || PcWords().IsMatch(t);
    }

    /// <summary>A question to him that wants an answer, not an action ("what should I play on Steam?").</summary>
    public static bool IsQuestion(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        return t.EndsWith('?') || Regex.IsMatch(t, @"^(?:what|which|who|why|how|when|where|should i|do you|would you recommend|can you recommend|any ideas)\b");
    }

    [GeneratedRegex(@"\b(?:open|close|minimi[sz]e|maximi[sz]e|restore|focus|switch|move|put|bring|launch|start|run|play|pause|resume|stop|skip|mute|unmute|scroll|click|press|hit|tap|type|write|paste|send|search|find|google|show|take|make|set|turn|go|delete|clear|erase|remove|undo|swap|copy|reload|refresh|lock|restart|kill|check|read|remind|add|create|rename|install|download|save|update|push|pull|drag|snap|shift|slide|arrange|rearrange|tidy|organi[sz]e|resize|shrink|reopen|relaunch|minimi[sz]e|maximi[sz]e|highlight|launch|fix)\b")]
    private static partial Regex AnyAction();

    /// <summary>Whether the model said this was really an action ("ACTION", maybe with a full stop).</summary>
    public static bool SaysAction(string reply) => reply.Trim().TrimEnd('.', '!').Equals(ActionMarker, StringComparison.OrdinalIgnoreCase)
                                                   || reply.TrimStart().StartsWith(ActionMarker + ":", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\bwhen(?:ever)? i (?:say|tell you)\b|\bremember\b|\bfrom now on\b|\bnext time i\b")]
    private static partial Regex Teaching();

    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|no|nope|nah|sure|ok|okay|accept|reject|confirm|cancel|do it|go ahead|that one|this one|the (?:first|second|third|last|other) one|first|second|third|both|neither|correct|right)$")]
    private static partial Regex Answer();

    [GeneratedRegex(@"^(?:(?:do|does|did|can|could|would|will|should|are|is|have|has)\s+(?:you|i|we|there)\b|(?:does|did|can|could|would|will|should|are|is|have|has)\s+(?:it|that|this)\b)")]
    private static partial Regex QuestionToHim();

    /// <summary>Words before the request that aren't part of it.</summary>
    [GeneratedRegex(@"^(?:(?:yes|yeah|yep|yup|no|nope|nah|actually|alright|all right|please|then|just|so|now|okay|ok|well|i need you to|i want you to|i'd like you to|i would like you to|you need to|you have to|you've got to|you gotta|you should|go ahead and|try to|try and|make sure you|make sure to)\s+)+")]
    private static partial Regex Lead();

    /// <summary>"Can you open…", "could you close…": a polite command, not a chat.</summary>
    [GeneratedRegex(@"^(?:can|could|would|will)\s+you\s+(?:please\s+)?(?:open|close|minimi[sz]e|maximi[sz]e|restore|focus|switch|move|put|bring|launch|start|play|pause|resume|stop|skip|mute|unmute|scroll|click|press|type|write|paste|send|search|find|look up|show|take|make|set|turn|go|delete|clear|remove|undo|swap|copy|reload|refresh|lock|restart|kill|check|read|summari[sz]e|remind|remember|add|create|rename|run|install|download|save)\b")]
    private static partial Regex ActionAfterQuestion();

    [GeneratedRegex(@"^(?:open|close|minimi[sz]e|maximi[sz]e|restore|focus|switch|move|put|bring|launch|start|run|play|pause|resume|stop|skip|mute|unmute|scroll|click|press|tap|type|write|enter|paste|send|search|find|look|google|show|take|make|set|turn|get|give|go|do|try|fix|change|resize|increase|decrease|enable|disable|pin|hide|zoom|record|join|leave|call|text|message|reply|install|uninstall|update|download|save|load|connect|disconnect|delete|clear|erase|remove|undo|redo|swap|copy|reload|refresh|lock|shut|restart|kill|end|check|read|summari[sz]e|translate|remind|remember|forget|learn|teach|cancel|halt|quit|exit|add|create|rename|push|pull|drag|snap|shift|slide|center|centre|arrange|rearrange|tidy|organi[sz]e|sort|shrink|grow|expand|collapse|reopen|relaunch|stay|park|dock|place|highlight|point)\b")]
    private static partial Regex FirstWordAction();

    [GeneratedRegex(@"\b(?:window|windows|tab|tabs|brave|chrome|edge|firefox|browser|steam|discord|youtube|chatgpt|chat gpt|spotify|obs|explorer|folder|folders|file|files|downloads|desktop|monitor|screen|screenshot|app|apps|program|game|games|ram|cpu|gpu|memory usage|disk|drive|storage|battery|volume|sound|mic|microphone|speaker|wifi|wi fi|internet|bluetooth|timer|timers|alarm|remind|reminder|weather|forecast|calendar|meeting|email|emails|mail|inbox|gmail|briefing|news|task manager|settings|hud|dashboard|dictation|this page|this video|this site|website|url|link|click|scroll|type|minimi[sz]e|maximi[sz]e|undo|what's open|what is open|running|what time|time is it|today's date|what day|terminal|powershell|notepad|claude|vs code|visual studio|cursor|library|store|download|install|update|show me|where is|where's|point at|highlight|left side|right side|to the top|to the bottom|go to the top|go to the bottom|box|boxes|checkbox|checkboxes|check box|tick box|bullet|bullets|bullet points?|checked|unchecked|ticked|unticked|do you see|can you see|did you see|read me|read out|on the page|on my screen|on the screen)\b")]
    private static partial Regex PcWords();
}
