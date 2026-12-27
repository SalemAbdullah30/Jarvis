using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

public enum VideoVerb { Show, Stop, Switch, Full, Small }

/// <param name="Role">The camera he named (CameraRole); null: he didn't say, or "the other one".</param>
/// <param name="Both">He wants both at once.</param>
/// <param name="Tv">On the TV, he said: a window on this computer, not the app.</param>
public sealed record VideoOrder(VideoVerb Verb, string? Role = null, bool Both = false, bool Tv = false);

/// <summary>
/// Wanting to see through a camera himself, moving, until he closes it. Not one picture (<see cref="PictureTalk"/>), not being told what's there (<see cref="VisionTalk"/>)
/// and not JARVIS keeping an eye on something (<see cref="LiveTalk"/>). Read by what the sentence is made of, not by whole sentences: something that moves (live, stream, feed,
/// video, a camera turned on), something a camera sees (his desk, himself, a camera), and nothing that belongs to films, files or the web.
/// </summary>
public static partial class VideoTalk
{
    /// <param name="watching">He has a live picture open in the app, so "close it", "the other one" and "now my desk" are about that.</param>
    public static VideoOrder? Parse(string request, bool watching = false)
    {
        if (!OnTv().IsMatch(request.ToLowerInvariant())) return Read(request, watching);
        return Read(OnTv().Replace(request.ToLowerInvariant(), " "), false) is { Verb: VideoVerb.Show } show ? show with { Tv = true } : null;
    }

    private static VideoOrder? Read(string request, bool watching)
    {
        if (request.Length is 0 or > 300) return null;
        var s = request.Any(c => c is >= '\u0600' and <= '\u06FF') ? Arabic(request) : request;
        s = Spaces().Replace(NotWord().Replace(s.ToLowerInvariant().Replace('’', '\'').Replace('-', ' '), " "), " ").Trim();
        s = Same().Replace(Heard().Replace(s, "live"), "realtime");
        s = Lead().Replace(s, "");
        // "Not a picture" says what he wants by what he doesn't.
        var moving = NoPhoto().IsMatch(s);
        s = Trim(NoPhoto().Replace(s, " "));
        s = Trim(Going().Replace(s, "see ")); // "see what's happening on my desk": he wants to look himself
        // Where he'll see it isn't what's to be seen: "to me" is no camera on him, "on my phone screen" is no screen.
        s = Trim(Place().Replace(ToMe().Replace(s, m => m.Groups["v"].Value + " "), " "));
        if (s.Length == 0) return null;

        var (desk, me, cam) = (Desk().IsMatch(s), Me().IsMatch(s), Cam().IsMatch(s));
        var both = Both().IsMatch(s) || desk && me;
        var role = both ? null : desk ? CameraRole.Desk : me ? CameraRole.User : null;
        var subject = desk || me || cam;
        var strong = Strong().IsMatch(s) || moving;

        if (watching)
        {
            if (Enough().IsMatch(s) || Ends().IsMatch(s) && (strong || cam || subject || Weak().IsMatch(s))) return new(VideoVerb.Stop, role);
            if (Big().IsMatch(s)) return new(VideoVerb.Full);
            if (Little().IsMatch(s)) return new(VideoVerb.Small);
        }
        else if (Ends().IsMatch(s)) return Strong().IsMatch(s) && !Watcher().IsMatch(s) && !Foreign().IsMatch(s) ? new(VideoVerb.Stop, role) : null;
        if (Ends().IsMatch(s) || Asks().IsMatch(s) || Watcher().IsMatch(s) || Lives().IsMatch(s) || Foreign().IsMatch(s)) return null;

        if (watching && Turns().IsMatch(s) && (subject || Other().IsMatch(s)) && !Photo().IsMatch(s)) return new(VideoVerb.Switch, role);

        if (Photo().IsMatch(s) && !strong || Takes().IsMatch(s)) return null;
        var wants = Wants().IsMatch(s);
        if (subject && strong && (wants || s.Split(' ').Length <= 8 && !Tells().IsMatch(s))) return new(VideoVerb.Show, role, both);
        if (subject && wants && (cam && !Turns2().IsMatch(s) || Weak().IsMatch(s))) return new(VideoVerb.Show, role, both);
        // "Show me a live video", "I wanna live": nothing else in it.
        if (Strong().IsMatch(s) && Trim(Filler().Replace(s, " ")).Length == 0) return new(VideoVerb.Show);
        return null;
    }

    private static string Trim(string s) => Spaces().Replace(s, " ").Trim();

    private static string Arabic(string request)
    {
        var s = VisionArabic.Gloss(request);
        foreach (var (from, to) in new[] { (@"(?:ال)?مباشره?|لايف", "live"), (@"(?:ال)?(?:بث|ستريم)", "stream"), (@"(?:ال)?فيديو", "video"), ("(?:و?ا?ر[يو]ني|فرجني|خلني|ابي|ابغي|اريد|عاوز|بدي)", "show me"), ("اعرض", "show"), ("(?:وقف|اوقف|خلاص)", "stop"), (@"نفسي", "myself"), ("(?:علي|في|من|ل)", "") })
            s = Regex.Replace(s, @"(?<!\p{L})" + from + @"(?!\p{L})", $" {to} ");
        return s.Replace("play", "start", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"[^\w\s']")] private static partial Regex NotWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    /// <summary>What speech-to-text makes of "live video".</summary>
    [GeneratedRegex(@"\b(?:life|lives|alive|lie)(?= (?:video|videos|stream|feed|camera|cam|view|footage|picture)\b)|\b(?:live|life) ?(?=stream)")] private static partial Regex Heard();
    [GeneratedRegex(@"\b(?:in )?real ?time\b")] private static partial Regex Same();
    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay|please|jarvis|now|and|so|then|well|just|yes|no|can you|could you|will you|would you|i said|i mean|i meant|i want you to|you can)\s+)+")] private static partial Regex Lead();
    [GeneratedRegex(@"\b(?:and |but )?(?:(?:it's |that's |i (?:do not|don't|didn't) (?:want|need|ask for|mean) |i said )?(?:not|no|rather than|instead of|without)(?: (?:just|only|a|an|the|one|single|still|another|any|taking))*|i (?:do not|don't|didn't) (?:want|need|ask for|mean)(?: (?:just|only|a|an|the|one|single|still|another|any))*) (?:photo|picture|pic|snapshot|image|screenshot)s?\b")] private static partial Regex NoPhoto();
    [GeneratedRegex(@"\b(?:see|watch) (?:what's|what is) (?:happening|going on)\b")] private static partial Regex Going();
    [GeneratedRegex(@"\b(?:on|to|onto) (?:my |the |this |that )?(?:big |main |smart )?(?:tv|television|tele|monitor)\b")] private static partial Regex OnTv();
    [GeneratedRegex(@"\b(?:on|to|in|into|onto|inside|at|over|through) (?:my |the |this |your )?(?:jarvis )?(?:i ?phone|phone|mobile|app|application|screen)(?: (?:app|screen))?\b|\bhere\b")] private static partial Regex Place();
    [GeneratedRegex(@"\b(?:to|for|with) me\b|\b(?<v>show|give|send|let|get|bring) me\b")] private static partial Regex ToMe();

    [GeneratedRegex(@"\b(?:live|livestream|stream|streams|streaming|feed|realtime|continuous|continuously|non ?stop|moving|preview)\b|\bkeep (?:it |that |the \w+ (?:\w+ )?|my \w+ (?:\w+ )?)?(?:running|open|on|going)\b")] private static partial Regex Strong();
    [GeneratedRegex(@"\b(?:video|videos|footage)\b")] private static partial Regex Weak();
    [GeneratedRegex(@"\b(?:web ?)?cam(?:era)?s?\b|\b(?:brio|logitech|lifecam)\b")] private static partial Regex Cam();
    [GeneratedRegex(@"\b(?:desk|desktop|table|workbench|lifecam|microsoft)\b")] private static partial Regex Desk();
    [GeneratedRegex(@"\b(?:me|myself|my (?:face|room)|logitech|brio|(?:front|user|face|other side of the) cam(?:era)?)\b")] private static partial Regex Me();
    [GeneratedRegex(@"\b(?:both|two|all)(?: of)?(?: my| the| your)? (?:web ?)?(?:cam(?:era)?|view|feed|stream)s\b")] private static partial Regex Both();
    [GeneratedRegex(@"\b(?:photo|photograph|picture|pic|snapshot|image|selfie|screen ?shot)s?\b")] private static partial Regex Photo();
    [GeneratedRegex(@"\b(?:take|snap|capture|grab|shoot|record|film)\b")] private static partial Regex Takes();
    [GeneratedRegex(@"\b(?:show|see|view|watch|open|start|begin|launch|run|turn on|turn (?:\w+ ){1,4}on|switch on|put|pull up|bring up|bring|play|display|enable|activate|give|get|have|want|wanna|need|like|let|set up|connect|stream|go|look at)\b")] private static partial Regex Wants();

    /// <summary>He wants to know something: that's looked at and answered, in words.</summary>
    [GeneratedRegex(@"^(?:how|why|when|where|who|which|what|what's|is|are|am|was|were|does|do(?! it)|did|has|have you|should|if)\b|\b(?:tell|describe|explain|identify|analy[sz]e|recogni[sz]e|read|count|check|what|what's|how many|is there|are there)\b")] private static partial Regex Asks();
    /// <summary>A remark: "the camera feed was broken".</summary>
    [GeneratedRegex(@"\b(?:is|was|were|are|has|had|broke|broken|works?|worked|stopped|yesterday|earlier)\b")] private static partial Regex Tells();
    /// <summary>JARVIS is to keep looking, not he.</summary>
    [GeneratedRegex(@"\b(?:live|vision) (?:vision|mode)\b|\b(?:keep|continue|carry on|go on|start|stop) (?:looking|watching|observing|seeing)\b|^(?:watch|observe|monitor|look at) (?:me|both|my|the)\b(?!.*\b(?:live|stream|feed|video)\b)|\bkeep an eye\b")] private static partial Regex Watcher();
    /// <summary>"I live in Kuwait".</summary>
    [GeneratedRegex(@"\b(?:i|we|you|they|he|she|who|people|to) (?:\w+ )?live (?:in|near|at|with|by|here|there|alone|for)\b")] private static partial Regex Lives();
    [GeneratedRegex(@"\b(?:youtube|netflix|movie|film|music|song|game|match|score|news|concert|channel|tutorial|episode|series|twitch|tiktok|instagram|website|site|google|internet|online|search|browser|firefox|tab|file|files|folder|downloads?|recording|recorded|wallpaper|settings|call|meeting|zoom|football|sports?|weather|traffic|radio|podcast|server|container|logs?|sounds?|audio|voice|email|calendar|price|buy|remind|timer)\b|\b(?:an?|the) (?:app|application|program) called\b")] private static partial Regex Foreign();

    [GeneratedRegex(@"^(?:stop|close|end|quit|exit|turn off|switch off|shut|hide|kill|cut|cancel|leave|dismiss|disable|finish|pause|turn (?:\w+ ){1,4}off|don't show|get rid of|enough of)\b|\boff$")] private static partial Regex Ends();
    [GeneratedRegex(@"^(?:stop|close|end|quit|exit|turn|switch|shut|hide|cancel|dismiss|enough|that's|thats)(?: (?:it|that|this|now|please|off|down|streaming|showing|enough|all|thanks|thank you|jarvis))*$|^(?:i'm|i am) (?:done|finished)(?: (?:watching|looking|with (?:it|that|this)))?$|^(?:i've|i have) seen enough$|^no more$")] private static partial Regex Enough();
    [GeneratedRegex(@"^(?:make it |go |put it |open it |show it |in )?(?:to |in |into |on )*(?:full ?screen|bigger|larger)(?: (?:please|now|mode))*$|^fill the screen$")] private static partial Regex Big();
    [GeneratedRegex(@"^(?:exit|leave|close|no|not|stop|end|get out of) (?:the )?full ?screen(?: mode)?$|^(?:make it |go )?(?:smaller|small)(?: again)?$")] private static partial Regex Little();
    [GeneratedRegex(@"\b(?:switch|change|flip|swap|toggle|go|move|use|turn|show|see|now|other|next|back|give|put|want)\b")] private static partial Regex Turns();
    /// <summary>Choosing the camera for his next questions, with nothing open.</summary>
    [GeneratedRegex(@"^(?:switch|change|flip|swap|toggle|use|go|move)\b(?! on\b)")] private static partial Regex Turns2();
    [GeneratedRegex(@"\bother (?:one|camera|side|view|cam)\b|\bnext (?:one|camera|cam)\b|^(?:switch|flip|swap|toggle|change)(?: (?:it|them|back|over|sides|views?))*$")] private static partial Regex Other();
    [GeneratedRegex(@"\b(?:live|livestream|stream|streams|streaming|feed|realtime|continuous|continuously|moving|preview|videos?|footage|a|an|the|my|me|i|i'd|it|that|this|some|want|wanna|need|like|would|to|for|of|see|show|give|get|open|start|begin|play|go|going|turn|put|pull|bring|up|on|now|please|view|watch|again|let|let's|have|something|just|real|really|in|jarvis|keep|running|run|display|launch|enable|activate|instead)\b")] private static partial Regex Filler();
}
