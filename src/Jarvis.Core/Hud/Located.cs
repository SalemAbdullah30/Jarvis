using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Hud;

/// <summary>How the owner reached for the island while he was undercover.</summary>
public enum Reach { None, Pushed, Hunted }

/// <summary>
/// Tells when the owner is reaching for the island while he's tucked into the edge: the pointer pushed into the edge
/// right at his line and held there a moment (the edge stops the pointer, so it's an easy, deliberate move), or the
/// pointer sweeping round the screen's edges looking for him. Passing over his line on the way to a tab does neither.
/// </summary>
public sealed partial class SeekDetector
{
    /// <summary>How long the pointer has to stay pushed into the edge at his line.</summary>
    public const double PushMs = 450;

    /// <summary>Within this many pixels of the screen's edge counts as pushed into it.</summary>
    public const double EdgeBand = 3;

    /// <summary>How far along the edge from his line still counts as at his line.</summary>
    public const double NearAlong = 50;

    /// <summary>Looking for him: this much pointer travel, touching this many different edges and corners, within the window.</summary>
    public const double HuntDistance = 4000, HuntWindowMs = 6000, EdgeZone = 40;

    public const int HuntZones = 3;

    private readonly PointerTrail _trail = new();
    private readonly Queue<(double Ms, int Zone)> _zones = new();
    private double _pushSince = double.NaN;

    /// <summary>
    /// One pointer reading. <paramref name="screen"/> is the monitor he's on; <paramref name="line"/> is where his line
    /// is drawn on its edge.
    /// </summary>
    public Reach Step(double x, double y, double ms, ScreenRect screen, ScreenRect line)
    {
        _trail.Add(x, y, ms, HuntWindowMs);
        if (Zone(x, y, screen) is { } zone) _zones.Enqueue((ms, zone));
        while (_zones.Count > 0 && ms - _zones.Peek().Ms > HuntWindowMs) _zones.Dequeue();

        if (Pushed(x, y, screen, line))
        {
            if (double.IsNaN(_pushSince)) _pushSince = ms;
            if (ms - _pushSince >= PushMs) { Reset(); return Reach.Pushed; }
        }
        else _pushSince = double.NaN;

        if (_trail.Distance >= HuntDistance && _zones.Select(z => z.Zone).Distinct().Count() >= HuntZones)
        {
            Reset();
            return Reach.Hunted;
        }
        return Reach.None;
    }

    public void Reset()
    {
        _trail.Clear();
        _zones.Clear();
        _pushSince = double.NaN;
    }

    /// <summary>Pushed into the edge his line is on, at the line (a corner line: pushed into that corner).</summary>
    public static bool Pushed(double x, double y, ScreenRect screen, ScreenRect line)
    {
        var top = y <= screen.Top + EdgeBand && line.Top <= screen.Top + 1;
        var left = x <= screen.Left + EdgeBand && line.Left <= screen.Left + 1;
        var right = x >= screen.Right - 1 - EdgeBand && line.Right >= screen.Right - 1;
        if (top && x >= line.Left - NearAlong && x <= line.Right + NearAlong) return true;
        if ((left || right) && y >= line.Top - NearAlong && y <= line.Bottom + NearAlong) return true;
        return false;
    }

    /// <summary>Which edge or corner of the screen the pointer is at (0-7), or null in the middle.</summary>
    public static int? Zone(double x, double y, ScreenRect s)
    {
        var l = x < s.Left + EdgeZone;
        var r = x >= s.Right - EdgeZone;
        var t = y < s.Top + EdgeZone;
        var b = y >= s.Bottom - EdgeZone;
        return (t, b, l, r) switch
        {
            (true, _, true, _) => 0,
            (true, _, _, true) => 1,
            (_, true, true, _) => 2,
            (_, true, _, true) => 3,
            (true, _, _, _) => 4,
            (_, true, _, _) => 5,
            (_, _, true, _) => 6,
            (_, _, _, true) => 7,
            _ => null,
        };
    }
}

/// <summary>What the owner wants when he answers "the bigger HUD, or the small me?"</summary>
public enum LocatedAnswer { BigHud, StaySmall, JustLooking, Hide }

/// <summary>
/// What the island says when the owner finds him (reaches for him while he's undercover, or asks "where are you?"),
/// and how the answer is read. The first time in a while it's the owner's own line, word for word in spirit; after
/// that, shorter takes on it, so it doesn't get old.
/// </summary>
public static partial class Located
{
    /// <summary>The owner's line (9 Dec).</summary>
    public const string Full =
        "Don't worry, I'm here. What do you want from me? The bigger HUD, the smaller version of me, or were you just looking for me? "
        + "If you miss me, just say the word and I'll pop up for you. And don't worry, I won't cover whatever you're working on.";

    private static readonly string[] Short =
    [
        "Right here, sir. The big HUD, the small me, or just checking on me?",
        "Don't worry, I'm here. Want the bigger HUD, or is the small me enough?",
        "Found me. HUD, small me, or did you just miss me?",
        "I'm here. Say the word and I'll pop up. I won't cover your work.",
    ];

    /// <summary>The full line when he hasn't said it for a while, otherwise a short one.</summary>
    public static string Line(bool longAgo, Random random) => longAgo ? Full : Short[random.Next(Short.Length)];

    /// <summary>The full line comes back after this long.</summary>
    public static readonly TimeSpan FullAgain = TimeSpan.FromMinutes(30);

    /// <summary>The choices on his card.</summary>
    public static readonly IReadOnlyList<string> Chips = ["Open the HUD", "Stay small", "Hide again"];

    /// <summary>What a chip on his card means.</summary>
    public static LocatedAnswer? Chip(string chip) => chip switch
    {
        "Open the HUD" => LocatedAnswer.BigHud,
        "Stay small" => LocatedAnswer.StaySmall,
        "Hide again" => LocatedAnswer.Hide,
        _ => null,
    };

    /// <summary>What he says back.</summary>
    public static string Reply(LocatedAnswer answer) => answer switch
    {
        LocatedAnswer.BigHud => "Here's the big HUD.",
        LocatedAnswer.StaySmall => "Small it is. I'll keep out of your way.",
        LocatedAnswer.Hide => "Going undercover. Say \"where are you\" when you miss me.",
        _ => "Missed me? I'm right here, sir.",
    };

    /// <summary>
    /// A short answer to his question ("the bigger one", "stay small", "just looking", "go hide"). Null for anything
    /// longer or different, so a new request goes on as usual.
    /// </summary>
    public static LocatedAnswer? Answer(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"[^\w' ]+", " ").Trim();
        t = Regex.Replace(t, @"^(?:(?:jarvis|um|uh|oh|well|yeah|yes|no|okay|ok|hey|so|please)\s+)+", "");
        t = Regex.Replace(t, @"\s+(?:please|jarvis|sir|thanks|thank you)$", "").Trim();
        if (t.Length == 0 || t.Split(' ').Length > 9) return null;
        if (BigWords().IsMatch(t)) return LocatedAnswer.BigHud;
        if (HideWords().IsMatch(t)) return LocatedAnswer.Hide;
        if (SmallWords().IsMatch(t)) return LocatedAnswer.StaySmall;
        if (LookingWords().IsMatch(t)) return LocatedAnswer.JustLooking;
        return null;
    }

    [GeneratedRegex(@"^(?:(?:i want |give me |open |show me |show |the |a )*(?:bigger|big|full|large|larger|main)(?: one| version| hud| dashboard)*|(?:open |show me |show |give me )?(?:the )?(?:big )?(?:hud|dashboard)|bigger hud)$")]
    private static partial Regex BigWords();

    [GeneratedRegex(@"^(?:(?:the |stay |keep |you |be )*(?:small|smaller|little|mini)(?: one| version| me| you| version of you| is fine| please)*|stay(?: there| like that)?|you're fine|you are fine|that's fine|that's it|nothing|nothing thanks|never mind|nevermind)$")]
    private static partial Regex SmallWords();

    [GeneratedRegex(@"^(?:hide|go hide|hide again|hide yourself|go undercover|undercover|disappear|go away|get out of (?:my|the) way)(?: again| please)*$")]
    private static partial Regex HideWords();

    [GeneratedRegex(@"^(?:i was |i'm |just |i am )*(?:looking for you|checking(?: on you)?|looking|i miss(?:ed)? you|miss(?:ed)? you|i just missed you|just checking|where you were|making sure you're there)$")]
    private static partial Regex LookingWords();
}
