using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// A reply that says something was (or will be) done on the PC: "Opening Brave.", "Clicking the first profile.",
/// "Arranged it.", "I'll move to the right top, sir." A conversation reply has no tools, so it can't have done any of
/// that: such a reply goes to the tools instead of being spoken (9 Dec: "I need you to move yourself all the way to the
/// right top side" got "I'll move to the right top, sir." and nothing moved). And "then do it" after a reply that only
/// promised is the promised request again, not a new one.
/// </summary>
public static partial class Promises
{
    /// <summary>True when the reply says an action is happening or done ("Opening Brave.", "Arranged it.", "Done, sir.").</summary>
    public static bool ClaimsDone(string reply)
    {
        var t = Opening().Replace(Normalize(reply), "");
        return t.Length > 0 && (Doing().IsMatch(t) || Done().IsMatch(t));
    }

    /// <summary>True when the reply only promised ("I'll resize them for you", "Let me do that now") without saying it's done.</summary>
    public static bool Promised(string reply)
    {
        var t = Opening().Replace(Normalize(reply), "");
        return Will().IsMatch(t);
    }

    /// <summary>The reply without the sentences that only promise to do something.</summary>
    public static string WithoutPromises(string reply) =>
        string.Join(" ", Regex.Split(reply.Trim(), @"(?<=[.!?…])\s+").Where(s => !Promised(s))).Trim();

    /// <summary>"Then do it", "do it", "go ahead", "you didn't do it": the last request again, with tools this time.</summary>
    public static bool IsDoIt(string text) => DoIt().IsMatch(Normalize(text));

    private static string Normalize(string text)
    {
        var t = text.ToLowerInvariant().Replace('’', '\'').Replace('‘', '\'');
        t = Regex.Replace(t, @"[^\w\s']", " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    private const string Verbs = "call|use|look|read|find|open|close|launch|start|play|pause|resume|click|press|move|resize|minimi[sz]e|maximi[sz]e|switch|scroll|type|send|paste|search|show|point|arrange|tidy|delete|remove|mute|unmute|set|turn|take|save|create|copy|focus|restart|update|install|download|bring|put|check|fix|run|handle|change|clear|drag|swap|center|organi[sz]e|sort|do it|do that";

    [GeneratedRegex(@"^(?:(?:yes|yeah|of course|certainly|sure|right away|absolutely|very well|understood|okay|ok|alright|all right|on it)\s*(?:sir\s*)?)+")]
    private static partial Regex Opening();

    [GeneratedRegex(@"^(?:opening|closing|launching|starting|playing|pausing|resuming|clicking|pressing|moving|resizing|minimi[sz]ing|maximi[sz]ing|switching|scrolling|typing|sending|pasting|searching|pointing|arranging|tidying|deleting|removing|muting|unmuting|turning|saving|creating|copying|focusing|restarting|updating|installing|downloading|bringing|putting|centering|organi[sz]ing|sorting|swapping|clearing)\b")]
    private static partial Regex Doing();

    [GeneratedRegex(@"^(?:done|arranged|moved|opened|closed|fixed|tidied|played|launched|clicked|minimi[sz]ed|maximi[sz]ed|switched|scrolled|typed|sent|pasted|deleted|removed|saved|created|started|resized|muted|unmuted|centered|organi[sz]ed|sorted|swapped|cleared|focused|paused)\b(?! (?:by|on|in) your)")]
    private static partial Regex Done();

    [GeneratedRegex(@"\b(?:i'll|i will|i'm going to|i am going to|let me|i'll now|i shall|allow me to)\s+(?:now\s+|just\s+|go ahead and\s+|quickly\s+)?(?:" + Verbs + @")\b(?!\s+(?:here|by|ready|happy|glad|waiting))")]
    private static partial Regex Will();

    [GeneratedRegex(@"^(?:(?:then|so|well|ok|okay|yes|yeah|yep|alright|all right|please|now|jarvis|just)\s+)*(?:do it|do that|go ahead|go on|go for it|make it happen|do it then|do it now|do it already|then do it|so do it|please do|yes please|yes do it|why didn't you do it|you didn't do it|you didn't do that|you didn't do anything|you didn't move|you did not do it|you did not move|you didn't|so do it then|well do it|do as i said|do what i said|do what i asked)(?:\s+(?:then|now|please|already|jarvis))*$")]
    private static partial Regex DoIt();
}
