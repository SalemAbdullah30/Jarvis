using System.Text.RegularExpressions;
using Jarvis.Core.Chat;

namespace Jarvis.Core.Server;

/// <summary>What the room mic heard, judged: is it for JARVIS, the request without his name, and why (for the log).</summary>
public sealed record Heard(bool ForJarvis, string Request, string Why);

/// <summary>
/// "Am I being addressed?" The server's mic is in a room with family and friends, and no wake word is needed
/// (owner's rule, whiteboard 19 Dec), so every sentence is judged on its own:
/// <list type="bullet">
/// <item>His name anywhere ("Jarvis, …", "…, Jarvis") always counts.</item>
/// <item>Once he has recorded his voice, any other voice (a friend, the TV) is never taken as an order.</item>
/// <item>A request said to him counts: an order ("open Steam"), a polite one ("can you open Steam on my second
/// monitor?"), or a question about something JARVIS looks after ("is my PC on?", "what time is it?").</item>
/// <item>During a conversation with him (follow_up_seconds after each reply) anything goes, chat included, unless
/// it's a long stretch about someone else.</item>
/// <item>Everything else (talk between people, "do you want tea?", statements) is dropped silently.</item>
/// </list>
/// Ambiguous means no. Nothing he hears is kept.
/// </summary>
public sealed partial class ListenGate(string mode, TimeSpan followUp)
{
    private DateTime _openUntil = DateTime.MinValue;

    public bool Open(DateTime now) => now < _openUntil;

    /// <summary>After he answers, keep listening for a follow-up without the name.</summary>
    public void KeepOpen(DateTime now) => _openUntil = followUp > TimeSpan.Zero ? now + followUp : DateTime.MinValue;

    public void Close() => _openUntil = DateTime.MinValue;

    /// <summary>After he did something. In a conversation opened with the wake word he goes on listening; without one he goes quiet, so talk between people carries on without him.</summary>
    public void Acted(DateTime now) { if (mode == "wake") KeepOpen(now); else Close(); }

    private DateTime _didUntil = DateTime.MinValue;

    /// <summary>
    /// He just did something here: for two minutes "bring it back" or "undo that" is for him, name or no name. Without that, such
    /// words are people talking to each other.
    /// </summary>
    public void Did(DateTime now) => _didUntil = now + ContextResolver.Fresh;

    /// <param name="ownerVoice">True: his voice. False: another voice. Null: no voiceprint yet (or too short to tell).</param>
    /// <param name="open">He was already listening when the sentence began, whatever the clock says by the time it's understood.</param>
    /// <param name="woke">The sentence began with the wake word, heard by the wake word model.</param>
    public Heard Judge(string transcript, DateTime now, bool? ownerVoice = null, bool open = false, bool woke = false)
    {
        var text = transcript.Trim();
        if (text.Length == 0) return new Heard(false, "", "nothing heard");
        if (mode == "off") return new Heard(false, "", "muted");
        if (ownerVoice == false) return new Heard(false, "", "not the owner's voice");
        if (woke) return new Heard(true, RoomAudio.AfterWake(text), "wake word");
        if (NamedRegex().IsMatch(text)) return new Heard(true, StripName(text), "named");
        if (Overheard.Likely(text)) return new Heard(false, text, "talk about someone else");
        if (open || Open(now)) return new Heard(true, text, "follow-up");
        if (mode is "name" or "wake") return new Heard(false, text, "no name");
        if (now < _didUntil && ContextOrders.ParseAll(text).Any(o => o.NeedsContext)) return new Heard(true, text, "about what he just did");
        if (IsRequest(text)) return new Heard(true, text, "a request");
        return new Heard(false, text, "not said to JARVIS");
    }

    /// <summary>
    /// An order or a question meant for him: after lead-ins ("okay", "please", "can you", "I need you to"), it starts
    /// with a verb he acts on; or it asks about something only he looks after (the PC, the server, the time, a game).
    /// "Do you want some tea?", "I opened Steam yesterday" and "the weather is nice" don't count.
    /// </summary>
    public static bool IsRequest(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"[^\w\s']", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        var route = ServerRouter.Route(text);
        if (route is ServerAct.WakePc or ServerAct.PcStatus or ServerAct.ServerStatus || DesktopCommands.Parse(text) is not null || Jarvis.Core.Automations.AutomationDialog.AsksForCheck(text) || Jarvis.Core.Vision.VisionTalk.Parse(text) is not null) return true;
        var rest = LeadIn().Replace(t, "");
        if (rest.Length == 0) return false;
        if (Verb().IsMatch(rest)) return true;
        return TalkKind.IsQuestion(text) && TalkKind.AsksToDo(text) && !ToSomeoneElse().IsMatch(t);
    }

    /// <summary>"Jarvis, open Steam" → "Open Steam"; "open Steam, Jarvis." → "Open Steam."; "Jarvis?" → "".</summary>
    public static string StripName(string text)
    {
        var trimmed = text.Trim();
        var rest = Jarvis.Core.Speech.WakeWords.StripLeading(trimmed);
        if (rest.Length == trimmed.Length) rest = Trailing().Replace(trimmed, "$1");
        rest = rest.Trim().Trim(',', ' ');
        if (rest is "." or "?" or "!") return "";
        return rest.Length > 0 ? char.ToUpperInvariant(rest[0]) + rest[1..] : rest;
    }

    /// <summary>"Stand by", "that's all", "thanks Jarvis, that's it": the end of a conversation.</summary>
    public static bool EndsListening(string text) => Ending().IsMatch(text.Trim());

    [GeneratedRegex(@"\bj[ae]rv[iu]s\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamedRegex();

    // Not in "switch back to Jarvis": there it's where he wants to go. With a comma it's his name again.
    [GeneratedRegex(@"(?:\s*,[\s,]*|(?<!\b(?:back|(?:switch|change|go|turn|move|return|take|bring)\b.{0,25})\s+(?:to|onto))\s+)(?:hey\s+)?j[ae]rv[iu]s\s*([.!?]?)$", RegexOptions.IgnoreCase)]
    private static partial Regex Trailing();

    [GeneratedRegex(@"^(?:(?:ok(?:ay)?|thanks?|thank you)[\s,]*)?(?:jarvis[\s,]*)?(?:stand\s*by|that'?s (?:all|it)|we'?re done|go to sleep|never ?mind|nevermind)(?:[\s,]+(?:jarvis|thanks|thank you|sir))*[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Ending();

    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay|so|um|uh|now|alright|all right|actually|please|just|quickly|go ahead and|i need you to|i want you to|i'd like you to|i would like you to|(?:can|could|would|will) you(?: please)?|would you mind|do me a favou?r and)\s+)+")]
    private static partial Regex LeadIn();

    /// <summary>Verbs he acts on, first in the sentence. "Play", "check" and "show" are in; "go", "get", "do", "have" are not (too common between people).</summary>
    [GeneratedRegex(@"^(?:open|close|minimi[sz]e|maximi[sz]e|restore|focus|switch to|move|put|bring up|launch|start|run|play|pause|resume|stop|skip|mute|unmute|scroll|click|press|type|paste|send|search for|search|look up|google|show me|show|take a screenshot|screenshot|set a|set the|turn (?:on|off|up|down)|turn the|wake|boot|shut down|restart|lock|check|read me|read out|summari[sz]e|remind me|tell me|what's on|volume|next|previous|snap|tidy|arrange|install|update|download|connect|disconnect)\b")]
    private static partial Regex Verb();

    [GeneratedRegex(@"\b(?:he|she|him|her|they|them|mom|mum|dad|bro|habibi|babe|honey|guys)\b")]
    private static partial Regex ToSomeoneElse();
}
