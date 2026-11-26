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
        if (t.Length == 0) return false;
        if (Answer().IsMatch(t)) return false;      // "yes", "the second one": an answer to his question, with tools
        if (FirstWordAction().IsMatch(t)) return false;
        if (PcWords().IsMatch(t)) return false;
        return true;
    }

    /// <summary>Whether the model said this was really an action ("ACTION", maybe with a full stop).</summary>
    public static bool SaysAction(string reply) => reply.Trim().TrimEnd('.', '!').Equals(ActionMarker, StringComparison.OrdinalIgnoreCase)
                                                   || reply.TrimStart().StartsWith(ActionMarker + ":", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|no|nope|nah|sure|ok|okay|accept|reject|confirm|cancel|do it|go ahead|that one|this one|the (?:first|second|third|last|other) one|first|second|third|both|neither|correct|right)$")]
    private static partial Regex Answer();

    [GeneratedRegex(@"^(?:open|close|minimi[sz]e|maximi[sz]e|restore|focus|switch|move|put|bring|launch|start|run|play|pause|resume|stop|skip|mute|unmute|scroll|click|press|tap|type|write|enter|paste|send|search|find|look|google|show|take|make|set|turn|get|give|go|do|try|fix|change|resize|increase|decrease|enable|disable|pin|hide|zoom|record|join|leave|call|text|message|reply|install|uninstall|update|download|save|load|connect|disconnect|delete|clear|erase|remove|undo|redo|swap|copy|reload|refresh|lock|shut|restart|kill|end|check|read|summari[sz]e|translate|remind|remember|forget|learn|teach|cancel|halt|quit|exit|add|create|rename)\b")]
    private static partial Regex FirstWordAction();

    [GeneratedRegex(@"\b(?:window|windows|tab|tabs|brave|chrome|edge|firefox|browser|steam|discord|youtube|chatgpt|chat gpt|spotify|obs|explorer|folder|folders|file|files|downloads|desktop|monitor|screen|screenshot|app|apps|program|game|games|ram|cpu|gpu|memory usage|disk|drive|storage|battery|volume|sound|mic|microphone|speaker|wifi|wi fi|internet|bluetooth|timer|timers|alarm|remind|reminder|weather|forecast|calendar|meeting|email|emails|mail|inbox|gmail|briefing|news|task manager|settings|hud|dashboard|dictation|this page|this video|this site|website|url|link|click|scroll|type|minimi[sz]e|maximi[sz]e|undo|what's open|what is open|running|what time|time is it|today's date|what day|terminal|powershell|notepad|claude|code|vs code|cursor|library|store|download|install|update|show me|where is|where's|point at|highlight)\b")]
    private static partial Regex PcWords();
}
