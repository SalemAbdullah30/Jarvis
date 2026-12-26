using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

public enum PictureVerb
{
    /// <summary>Take it (or have it already) and put it where he can see it.</summary>
    Show,
    /// <summary>Only take it: "take a screenshot".</summary>
    Take,
    /// <summary>Put the pictures on the screen away.</summary>
    Close,
}

public enum PictureSource
{
    Camera,
    /// <summary>What's on the computer's own screen.</summary>
    Screen,
    /// <summary>The one there is already: "show me that screenshot", "send it to my phone".</summary>
    Last,
}

public enum PicturePlace { Tv, Phone }

/// <param name="Roles">The cameras he named (CameraRole); empty: he didn't say which.</param>
/// <param name="To">Where he wants to see it; null: he didn't say.</param>
/// <param name="Tell">He also wants to be told what's in it.</param>
/// <param name="Live">Moving, not one picture.</param>
public sealed record PictureOrder(PictureVerb Verb, PictureSource Source, IReadOnlyList<string> Roles, PicturePlace? To, bool Tell, bool Live);

/// <summary>
/// Being shown a picture, as opposed to being told what's in it (<see cref="VisionTalk"/>). What decides is which device makes the picture: a camera, a photo
/// or a person means a camera, also when "desk" was heard as "desktop"; a screenshot means the computer's own screen.
/// </summary>
public static partial class PictureTalk
{
    /// <param name="recent">There's a picture from the last minutes that "it" can be.</param>
    public static PictureOrder? Parse(string request, bool recent = false)
    {
        var s = Spaces().Replace(NotWord().Replace(request.ToLowerInvariant().Replace('’', '\''), " "), " ").Trim();
        if (s.Length is 0 or > 300 || Lesson().IsMatch(s) || Stored().IsMatch(s)) return null;
        PicturePlace? to = OnPhone().IsMatch(s) ? PicturePlace.Phone : OnTv().IsMatch(s) ? PicturePlace.Tv : null;
        // Where it's to be seen isn't what it's of: "on the TV monitor" is no screenshot, "to me" is no photo of him.
        var of = Spaces().Replace(ToMe().Replace(OnTv().Replace(OnPhone().Replace(s, " "), " "), " "), " ").Trim();

        if (Away().IsMatch(of)) return new(PictureVerb.Close, PictureSource.Last, [], null, false, false);

        var (camera, photo, shot) = (Cam().IsMatch(of), Photo().IsMatch(of), Shot().IsMatch(of));
        var (take, show) = (Take().IsMatch(s), Show().IsMatch(s));
        var tell = Tell().IsMatch(s);

        if (!take && !camera && show && recent && (ThatOne().IsMatch(of) || to is not null && It().IsMatch(of) || ShowIt().IsMatch(s))) return new(PictureVerb.Show, PictureSource.Last, [], to, tell, false);
        if (!take && (!show || !camera && ThatOne().IsMatch(of))) return null; // "that screenshot", and there is none

        PictureSource source;
        if (camera) source = PictureSource.Camera;
        else if (shot || photo && OfScreen().IsMatch(of)) source = PictureSource.Screen;
        else if (photo && (take || OfHere().IsMatch(of))) source = PictureSource.Camera;
        else if (show && to == PicturePlace.Phone && OwnScreen().IsMatch(of)) source = PictureSource.Screen;
        else return null;
        // "Take a picture and tell me what's on my desk": the answer is the point, and that's looking.
        if (!show && to is null && tell) return null;

        if (source == PictureSource.Screen) return new(show || to is not null ? PictureVerb.Show : PictureVerb.Take, source, [], to, tell, false);
        var (desk, me) = (Desk().IsMatch(of), Me().IsMatch(of));
        IReadOnlyList<string> roles = Both().IsMatch(of) || desk && me ? [CameraRole.User, CameraRole.Desk] : desk ? [CameraRole.Desk] : me ? [CameraRole.User] : [];
        return new(PictureVerb.Show, source, roles, to, tell, !take && !photo && Moving().IsMatch(s));
    }

    /// <summary>"Take a photo of my desk" + "show it to me on the TV" is one order: the second part is about the picture of the first.</summary>
    public static IReadOnlyList<string> Join(IReadOnlyList<string> steps)
    {
        var all = new List<string>();
        foreach (var s in steps)
            if (all.Count > 0 && Parse(all[^1]) is { Verb: not PictureVerb.Close, Source: not PictureSource.Last, To: null } && Parse(s, true) is { Source: PictureSource.Last, Verb: PictureVerb.Show }) all[^1] += " and " + s;
            else all.Add(s);
        return all;
    }

    [GeneratedRegex(@"[^\w\s']")] private static partial Regex NotWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    /// <summary>Asking about it, or not wanting it.</summary>
    [GeneratedRegex(@"^(?:how|why|when|where|who|is|are|does|do(?! it)|did|should|don't|never)\b|\bhow to\b")] private static partial Regex Lesson();
    /// <summary>Pictures that are files, or somebody else's.</summary>
    [GeneratedRegex(@"\b(?:folder|file|files|album|gallery|wallpaper|downloads?|downloaded|google|internet|online|website|shop|price|buy)\b|\b(?:settings|roll|app)\b")] private static partial Regex Stored();
    [GeneratedRegex(@"\b(?:on|to|onto|at|in) (?:my |the |this )?(?:i ?phone|phone|mobile|cell ?phone)\b|\b(?:send|text) (?:it |them |that |this )?(?:to )?me\b")] private static partial Regex OnPhone();
    [GeneratedRegex(@"\b(?:on|to|onto) (?:my |the |this |that )?(?:big |main |smart )?(?:tv|television|tele|monitor|screen|display)(?: (?:monitor|screen|display))?\b")] private static partial Regex OnTv();
    [GeneratedRegex(@"\b(?:to|for|with) me\b|\b(?:show|give|send|let|get|take|tell|bring) me\b")] private static partial Regex ToMe();
    [GeneratedRegex(@"\b(?:web)?cam(?:era)?s?\b|\b(?:brio|logitech|lifecam)\b")] private static partial Regex Cam();
    [GeneratedRegex(@"\b(?:photo|photograph|picture|pic|snapshot|image|selfie)s?\b")] private static partial Regex Photo();
    [GeneratedRegex(@"\bscreen ?(?:shot|grab|capture)s?\b|\bcapture (?:my |the |this )?(?:screen|desktop|window)\b")] private static partial Regex Shot();
    [GeneratedRegex(@"\b(?:of|from) (?:my |the |this |what's on (?:my |the )?)?(?:ubuntu |linux |computer |server )?(?:screen|monitor|window|computer|ubuntu|linux|server)\b|\b(?:ubuntu|linux|computer) (?:desktop|screen)\b")] private static partial Regex OfScreen();
    [GeneratedRegex(@"\b(?:of|at) (?:me|myself|us|both|this|that|it|here|what|whatever|(?:my|the) (?:[a-z]+ )?(?:desk|desktop|table|face|hands?|room|shirt|outfit|hair))\b")] private static partial Regex OfHere();
    [GeneratedRegex(@"\b(?:my|the|this) (?:ubuntu |linux |server |computer |server's |computer's )*(?:screen|desktop)\b")] private static partial Regex OwnScreen();
    [GeneratedRegex(@"\b(?:take|snap|capture|grab|shoot|make|get)\b(?! (?:me|you|us) (?:to|out)\b)")] private static partial Regex Take();
    [GeneratedRegex(@"\b(?:show|display|send|put|see it|let me see|pull up|bring up|open|start|turn on|text me|view)\b")] private static partial Regex Show();
    [GeneratedRegex(@"\b(?:tell|describe|explain|what do you see|what can you see|what's (?:on|in)|what is (?:on|in)|what i'm|how many|read)\b")] private static partial Regex Tell();
    [GeneratedRegex(@"\b(?:show|send|put|display|open)(?: me)? (?:it|that|this|them|those|these)\b")] private static partial Regex It();
    /// <summary>"Put it where it was before" and "open it" are about a window or a file, however recent the photo; "show it to me" isn't.</summary>
    [GeneratedRegex(@"\b(?:show|send|display)(?: me)? (?:it|that|this|them|those|these)(?: (?:to|for) (?:me|us))?(?: (?:again|please|now|bigger|side)\b.*)?$")] private static partial Regex ShowIt();
    [GeneratedRegex(@"\b(?:that|the|this|last|those|these|the last|same) (?:last |same )?(?:photo|picture|pic|snapshot|image|screen ?shot)s?\b(?! of)")] private static partial Regex ThatOne();
    [GeneratedRegex(@"\b(?:desk|desktop|table|workbench|lifecam|microsoft|objects?)\b")] private static partial Regex Desk();
    [GeneratedRegex(@"\b(?:me|myself|selfie|my (?:face|hands?|shirt|outfit|hair)|logitech|brio|front|user|face)\b")] private static partial Regex Me();
    [GeneratedRegex(@"\b(?:both|two|all)(?: of)?(?: my| the| your)? (?:web)?(?:cam(?:era)?|photo|picture|view)s\b|\bboth of them\b")] private static partial Regex Both();
    [GeneratedRegex(@"\b(?:live|stream|streaming|feed|preview|previews|video|open|start|turn on|keep)\b|\b(?:web)?cam(?:era)?s\b")] private static partial Regex Moving();
    [GeneratedRegex(@"^(?:(?:can|could|would|will) you |please |ok(?:ay)? |now |jarvis )*(?:close|hide|remove|dismiss|clear|take (?:down|away|off)|put away|get rid of|stop showing)\b(?!.*\b(?:tab|browser|window)\b).*\b(?:photo|picture|pic|snapshot|image|screen ?shot|preview|(?:web)?cam(?:era)?|camera view)s?\b")] private static partial Regex Away();
}
