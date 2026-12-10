using System.Text.RegularExpressions;

namespace Jarvis.Core.Hud;

/// <summary>
/// Where the owner told the small bubble to sit: "move yourself to the top right", "go to the left side", "the right
/// top side", "a bit to the left", "back to the middle", "find your own spot". <see cref="Here"/> is "stay put" (pinned
/// where he is); <see cref="Auto"/> hands the choice back to him (smart again); <see cref="Bottom"/> is a place he
/// can't sit (the taskbar is there), said so plainly. <see cref="Back"/> is where he was before the last move ("go back").
/// </summary>
public enum PlaceSpot { Auto, Here, Middle, Top, TopLeft, TopRight, Left, LeftTop, LeftBottom, Right, RightTop, RightBottom, NudgeLeft, NudgeRight, Bottom, Back }

/// <summary>The spot chosen for a place request: where on the rail, what it costs there, and whether he shifted off a corner.</summary>
public readonly record struct PlaceChoice(double S, double Cost, bool Shifted);

/// <summary>
/// The words for a place and the spot on his monitor's rail that fits them best. Within the place asked for he still
/// picks the clearest spot (the right side is long: he sits where nothing is under him), and a top corner with a
/// window's close button under it becomes the side just below that corner, said so ("not on your close button").
/// </summary>
public static partial class IslandPlace
{
    /// <summary>How long an explicit place holds: he doesn't wander off it on his own for this long.</summary>
    public static readonly TimeSpan PinFor = TimeSpan.FromMinutes(30);

    /// <summary>The names that mean the small bubble itself, not an app window ("island", "yourself", "the bubble").</summary>
    public static bool NamesIsland(string? app) => (app ?? "").Trim().ToLowerInvariant().TrimEnd('.') is "island" or "the island" or "your island"
        or "yourself" or "you" or "bubble" or "the bubble" or "your bubble" or "mini hud" or "the mini hud" or "notch" or "the notch" or "small bubble"
        or "the small bubble" or "the dot" or "jarvis island" or "jarvis bubble" or "self";

    /// <summary>The spot for the words that name a place ("the right top side", "top left corner", "a bit to the left"), or null.</summary>
    public static PlaceSpot? Parse(string words)
    {
        var t = Regex.Replace(words.ToLowerInvariant().Replace('-', ' '), @"[^\w\s']", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0) return null;
        if (AutoWords().IsMatch(t)) return PlaceSpot.Auto;
        var left = Regex.IsMatch(t, @"\bleft\b");
        var right = Regex.IsMatch(t, @"\bright\b");
        var top = Regex.IsMatch(t, @"\b(?:top|upper|up)\b");
        var bottom = Regex.IsMatch(t, @"\b(?:bottom|lower|down|low)\b");
        var side = Regex.IsMatch(t, @"\b(?:side|edge|wall)\b");
        var corner = Regex.IsMatch(t, @"\bcorner\b");
        var middle = Regex.IsMatch(t, @"\b(?:middle|center|centre)\b");
        if (left && right) return null;
        if ((left || right) && !side && !corner && !top && !bottom && Regex.IsMatch(t, @"\b(?:a bit|a little|little bit|slightly|a touch|bit more|little more|a tad)\b"))
            return left ? PlaceSpot.NudgeLeft : PlaceSpot.NudgeRight;
        if (left || right)
        {
            if (bottom) return left ? PlaceSpot.LeftBottom : PlaceSpot.RightBottom;
            if (corner) return left ? PlaceSpot.TopLeft : PlaceSpot.TopRight;
            if (top) return side ? (left ? PlaceSpot.LeftTop : PlaceSpot.RightTop) : (left ? PlaceSpot.TopLeft : PlaceSpot.TopRight);
            return left ? PlaceSpot.Left : PlaceSpot.Right;
        }
        if (bottom) return PlaceSpot.Bottom;
        if (middle) return PlaceSpot.Middle;
        if (top) return PlaceSpot.Top;
        return null;
    }

    /// <summary>The tool argument for a spot ("right_top"), and back.</summary>
    public static string Arg(PlaceSpot spot) => spot switch
    {
        PlaceSpot.TopLeft => "top_left",
        PlaceSpot.TopRight => "top_right",
        PlaceSpot.LeftTop => "left_top",
        PlaceSpot.LeftBottom => "left_bottom",
        PlaceSpot.RightTop => "right_top",
        PlaceSpot.RightBottom => "right_bottom",
        PlaceSpot.NudgeLeft => "nudge_left",
        PlaceSpot.NudgeRight => "nudge_right",
        _ => spot.ToString().ToLowerInvariant(),
    };

    /// <summary>Every argument the island_place tool takes.</summary>
    public static readonly string[] Args = Enum.GetValues<PlaceSpot>().Where(s => s != PlaceSpot.Bottom).Select(Arg).ToArray();

    public static PlaceSpot? FromArg(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return null;
        var a = arg.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        foreach (var spot in Enum.GetValues<PlaceSpot>())
            if (Arg(spot) == a) return spot;
        return Parse(arg);
    }

    /// <summary>The place in words, for what he says.</summary>
    public static string Name(PlaceSpot spot) => spot switch
    {
        PlaceSpot.Middle => "the middle of the top",
        PlaceSpot.Top => "the top edge",
        PlaceSpot.TopLeft => "the top-left corner",
        PlaceSpot.TopRight => "the top-right corner",
        PlaceSpot.Left => "the left side",
        PlaceSpot.LeftTop => "the left side, up top",
        PlaceSpot.LeftBottom => "the left side, down low",
        PlaceSpot.Right => "the right side",
        PlaceSpot.RightTop => "the right side, up top",
        PlaceSpot.RightBottom => "the right side, down low",
        PlaceSpot.NudgeLeft => "a little to the left",
        PlaceSpot.NudgeRight => "a little to the right",
        PlaceSpot.Here => "right here",
        PlaceSpot.Back => "where I was",
        _ => "wherever is clear",
    };

    /// <summary>What he says once he's there.</summary>
    public static string Say(PlaceSpot spot, bool shifted, bool busy) => spot switch
    {
        PlaceSpot.Auto => "I'll find my own spot, then. Clear of your work.",
        PlaceSpot.Here => "Staying put.",
        PlaceSpot.Back => "Back where I was.",
        PlaceSpot.Bottom => "I can't sit on the bottom: that's the taskbar's. I'm on the sides or the top.",
        _ when shifted => spot == PlaceSpot.TopLeft
            ? "Top left, down the side a little, so I'm not on the buttons up there."
            : "Top right, just under the corner, so I'm not on your close button.",
        _ when busy => $"{In(spot)} {Name(spot)}. It's busy there; say \"move\" if I'm in the way.",
        PlaceSpot.NudgeLeft or PlaceSpot.NudgeRight => "There.",
        PlaceSpot.Middle => "In the middle, up top.",
        _ => $"{In(spot)} {Name(spot)}.",
    };

    private static string In(PlaceSpot spot) => spot is PlaceSpot.TopLeft or PlaceSpot.TopRight or PlaceSpot.Middle ? "In" : "On";

    /// <summary>
    /// The clearest spot on the rail for the place asked for. Within the place the cost is the usual one (ink, a
    /// window's buttons, clicks), measured from where in that place he'd ideally be (the middle of a side, the top of
    /// "the right top side"). A top corner that sits on a window's buttons shifts to the side just below it.
    /// </summary>
    public static PlaceChoice Choose(SpotScene scene, PlaceSpot spot)
    {
        var rail = scene.Rail;
        var radius = scene.Radius;
        if (spot is PlaceSpot.TopLeft or PlaceSpot.TopRight)
        {
            var left = spot == PlaceSpot.TopLeft;
            var cornerS = rail.CornerS(left);
            var corner = SmartSpot.Cost(scene with { HomeS = cornerS, HereS = cornerS }, cornerS);
            if (corner <= SmartSpot.UndercoverAbove) return new(cornerS, corner, false);
            // A window's buttons in the corner (always), or the corner busy and the side just under it clearer (9 Dec live
            // test: the top-left corner sat on Claude's sidebar buttons, cost 9.4): just under the corner instead.
            var under = Choose(scene, left ? PlaceSpot.LeftTop : PlaceSpot.RightTop);
            return corner >= SmartSpot.KeepClearCost || under.Cost < corner - SmartSpot.Better ? under with { Shifted = true } : new(cornerS, corner, false);
        }
        var (spots, aim) = Spots(rail, spot, radius, scene.HereS);
        if (spots.Count == 0) return new(scene.HereS, SmartSpot.Cost(scene, scene.HereS), false);
        var aimed = scene with { HomeS = aim, HereS = aim };
        var (bestS, best) = (spots[0], double.MaxValue);
        foreach (var s in spots)
        {
            var c = SmartSpot.Cost(aimed, s);
            if (c < best) (bestS, best) = (s, c);
        }
        // The cost without the "far from the ideal spot" part: is it busy where he went?
        var plain = SmartSpot.Cost(scene with { HomeS = bestS, HereS = bestS }, bestS);
        return new(bestS, plain, false);
    }

    /// <summary>The spots that count as the place asked for, and the one he'd ideally take.</summary>
    public static (List<double> Spots, double Aim) Spots(IslandRail rail, PlaceSpot spot, int radius, double hereS)
    {
        var (l, t, r, b) = rail.Edges;
        var all = SmartSpot.Candidates(rail, radius);
        var corner = BubbleShape.CornerFor(radius);
        var sideTop = t + corner + radius + 4;      // the highest a bubble sits on a side, just under the corner
        var sideBottom = b - radius - 6;
        var third = (sideBottom - sideTop) / 3;
        List<double> Side(bool left, double from, double to) => all.Where(s => rail.SpotAt(s) == (left ? IslandSpot.Left : IslandSpot.Right))
            .Where(s => rail.At(s).Y >= from - 0.5 && rail.At(s).Y <= to + 0.5).ToList();
        List<double> Top() => all.Where(s => rail.SpotAt(s) == IslandSpot.Top).ToList();
        switch (spot)
        {
            case PlaceSpot.Middle:
                var mid = rail.TopS((l + r) / 2);
                return ([mid], mid);
            case PlaceSpot.Top:
                return (Top(), rail.TopS((l + r) / 2));
            case PlaceSpot.Left or PlaceSpot.Right:
            {
                var left = spot == PlaceSpot.Left;
                return (Side(left, sideTop, sideBottom), rail.SideS(left, (sideTop + sideBottom) / 2));
            }
            case PlaceSpot.LeftTop or PlaceSpot.RightTop:
            {
                var left = spot == PlaceSpot.LeftTop;
                return (Side(left, sideTop, sideTop + third), rail.SideS(left, sideTop));
            }
            case PlaceSpot.LeftBottom or PlaceSpot.RightBottom:
            {
                var left = spot == PlaceSpot.LeftBottom;
                return (Side(left, sideBottom - third, sideBottom), rail.SideS(left, sideBottom));
            }
            case PlaceSpot.NudgeLeft or PlaceSpot.NudgeRight:
            {
                var sign = spot == PlaceSpot.NudgeRight ? 1 : -1;
                if (rail.SpotAt(hereS) != IslandSpot.Top)
                    return Spots(rail, sign > 0 ? PlaceSpot.Right : PlaceSpot.Left, radius, hereS);
                var step = Math.Max(160, (rail.TopEnd - rail.TopStart) * 0.12);
                var to = Math.Clamp(hereS + sign * step, rail.TopStart + radius, rail.TopEnd - radius);
                return ([to], to);
            }
            default:
                return ([], hereS);
        }
    }

    [GeneratedRegex(@"\b(?:wherever you (?:want|like)|your own (?:spot|place)|where(?:ever)? (?:it's|it is) clear|be smart|smart again|on your own|choose (?:a|your) (?:spot|place)|pick (?:a|your) (?:spot|place)|anywhere)\b")]
    private static partial Regex AutoWords();
}
