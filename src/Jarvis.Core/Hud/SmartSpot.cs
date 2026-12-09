using Jarvis.Core.Desktop;

namespace Jarvis.Core.Hud;

/// <summary>
/// Where the owner has been working lately, near the edges of the screen: his clicks (and, much more faintly, where
/// the pointer went). Each mark fades over a few seconds. Clicking next to the island means he's working there, so the
/// island should go; the pointer merely passing by, or coming to rest on him, is not a reason to move.
/// </summary>
public sealed class PointerHeat
{
    /// <summary>How long a mark takes to fade to a third (milliseconds).</summary>
    public const double FadeMs = 6000;

    /// <summary>A click weighs this much; a pointer sample weighs <see cref="Pass"/>.</summary>
    public const double Click = 8, Pass = 0.1;

    private readonly (double X, double Y, double Ms, double Weight)[] _marks = new (double, double, double, double)[256];
    private int _next, _count;

    public void Add(double x, double y, double ms, double weight)
    {
        _marks[_next] = (x, y, ms, weight);
        _next = (_next + 1) % _marks.Length;
        _count = Math.Min(_count + 1, _marks.Length);
    }

    /// <summary>The heat inside a box right now.</summary>
    public double In(ScreenRect box, double nowMs)
    {
        var heat = 0.0;
        for (var i = 0; i < _count; i++)
        {
            var (x, y, ms, w) = _marks[i];
            var age = nowMs - ms;
            if (age < 0 || age > FadeMs * 4) continue;
            if (x < box.Left || x >= box.Right || y < box.Top || y >= box.Bottom) continue;
            heat += w * Math.Exp(-age / FadeMs);
        }
        return heat;
    }

    public void Clear() => _next = _count = 0;
}

/// <summary>What the island should do after a look at the screen.</summary>
public enum SpotMove { Stay, Move, Undercover }

/// <summary>The choice: stay, glide to S on the rail, or tuck into the edge at S. Cost is what S costs; Here what staying costs.</summary>
public readonly record struct SpotChoice(SpotMove Move, double S, double Cost, double Here);

/// <summary>
/// Everything one look needs: his monitor's rail, his size, the ink along the edges, the windows (so wallpaper counts
/// for less than a window's contents), the places that must never be covered (a window's minimize, maximize and close
/// buttons), the heat of the owner's clicks, and where home and here are.
/// </summary>
public sealed record SpotScene(
    IslandRail Rail,
    int Radius,
    Func<ScreenRect, double> InkPercent,
    IReadOnlyList<ScreenRect> Windows,
    IReadOnlyList<ScreenRect> KeepClear,
    PointerHeat Heat,
    double NowMs,
    double HomeS,
    double HereS,
    bool Undercover);

/// <summary>
/// The smart part of the small bubble: where on his monitor's edge he covers the least. The same idea as the keep-clear
/// rule Android uses for a picture-in-picture window: stay put while nothing important is under him; otherwise go to
/// the clear spot nearest to where he belongs; when nowhere is clear, tuck into the edge (undercover) and come back
/// when a spot frees up. A spot's cost is the ink under him and round him (in percent), plus a lot for a window's
/// caption buttons, plus the heat of recent clicks, plus a little for being far from home and from where he is.
/// </summary>
public static class SmartSpot
{
    /// <summary>Under this, where he is counts as clear: he stays (9 Dec: 2.5 let him sit over Steam's menu; "you're covering the area").</summary>
    public const double ClearBelow = 1.5;

    /// <summary>A spot has to be this much cheaper than where he is before he bothers to move.</summary>
    public const double Better = 1.0;

    /// <summary>When even the best spot costs more than this, he goes undercover.</summary>
    public const double UndercoverAbove = 7;

    /// <summary>Undercover, a spot this cheap brings him back out (lower than <see cref="UndercoverAbove"/>, so he doesn't flicker).</summary>
    public const double ComeOutBelow = 4;

    /// <summary>A window's caption buttons: never.</summary>
    public const double KeepClearCost = 50;

    /// <summary>How much click heat counts, and how far round him it's felt (at 100% scaling).</summary>
    public const double HeatWeight = 0.35, HeatReach = 80;

    /// <summary>Per 1000 pixels along the rail: away from home, and away from where he is now.</summary>
    public const double HomeWeight = 0.6, TravelWeight = 0.4;

    /// <summary>Wallpaper behind no window counts for this much of its ink (busy photos aren't work).</summary>
    public const double DesktopShare = 0.25;

    /// <summary>The air he keeps round himself: something right next to him counts as under him.</summary>
    public static int Air(int radius) => Math.Max(6, (int)Math.Round(radius * 0.3));

    /// <summary>How far apart the spots he considers are, along the rail.</summary>
    public const double Step = 24;

    /// <summary>The box the resting bubble takes at s on the rail.</summary>
    public static ScreenRect Footprint(IslandRail rail, double s, int radius)
    {
        var spot = rail.SpotAt(s);
        var (w, h) = BubbleShape.Resting(spot, radius);
        var (l, t, r, b) = rail.Edges;
        var p = rail.At(s);
        var along = BubbleShape.IsSide(spot) ? p.Y : p.X;
        var box = BubbleShape.Box(spot, l, t, r, b, along, w, h, BubbleShape.CornerFor(radius));
        return new ScreenRect((int)Math.Round(box.Left), (int)Math.Round(box.Top), (int)Math.Round(box.Right), (int)Math.Round(box.Bottom));
    }

    /// <summary>The spots he considers: both top corners, along the top edge, and down both sides.</summary>
    public static List<double> Candidates(IslandRail rail, int radius)
    {
        var list = new List<double> { rail.CornerS(true), rail.CornerS(false) };
        for (var s = rail.TopStart + radius; s <= rail.TopEnd - radius; s += Step) list.Add(s);
        var (_, t, _, b) = rail.Edges;
        var corner = BubbleShape.CornerFor(radius);
        for (var y = t + corner + radius + 4; y <= b - radius - 6; y += Step)
        {
            list.Add(rail.SideS(true, y));
            list.Add(rail.SideS(false, y));
        }
        return list;
    }

    /// <summary>What sitting at s costs.</summary>
    public static double Cost(SpotScene scene, double s)
    {
        var box = Footprint(scene.Rail, s, scene.Radius);
        var air = Air(scene.Radius);
        var zone = Grow(box, air);
        var ink = scene.InkPercent(zone);
        var cx = (zone.Left + zone.Right) / 2;
        var cy = (zone.Top + zone.Bottom) / 2;
        if (!scene.Windows.Any(w => cx >= w.Left && cx < w.Right && cy >= w.Top && cy < w.Bottom)) ink *= DesktopShare;
        var keep = scene.KeepClear.Any(k => Overlaps(zone, k)) ? KeepClearCost : 0;
        var reach = (int)Math.Round(HeatReach * scene.Radius / (double)BubbleShape.Radius);
        var heat = scene.Heat.In(Grow(box, reach), scene.NowMs) * HeatWeight;
        var home = Math.Abs(s - scene.HomeS) / 1000 * HomeWeight;
        var travel = Math.Abs(s - scene.HereS) / 1000 * TravelWeight;
        return ink + keep + heat + home + travel;
    }

    /// <summary>
    /// One look: stay, move to a clearer spot (home first, when home is clear), or go undercover at the least bad spot
    /// when none is clear. Undercover, he comes back out once a spot is clear enough.
    /// </summary>
    public static SpotChoice Choose(SpotScene scene)
    {
        var here = Cost(scene, scene.HereS);
        var home = Cost(scene, scene.HomeS);
        var (bestS, best) = (scene.HomeS, home);
        foreach (var s in Candidates(scene.Rail, scene.Radius))
        {
            var c = Cost(scene, s);
            if (c < best) (bestS, best) = (s, c);
        }
        if (here < best) (bestS, best) = (scene.HereS, here);

        if (scene.Undercover)
        {
            // Home first when it's clear again; otherwise the best spot, once it's clear enough to be worth it.
            if (home <= ComeOutBelow) return new(SpotMove.Move, scene.HomeS, home, here);
            if (best <= ComeOutBelow) return new(SpotMove.Move, bestS, best, here);
            // Still nowhere: keep the line where it covers least.
            return Math.Abs(bestS - scene.HereS) > 0.5 && best < here - Better
                ? new(SpotMove.Undercover, bestS, best, here)
                : new(SpotMove.Stay, scene.HereS, here, here);
        }
        if (best > UndercoverAbove && here > UndercoverAbove) return new(SpotMove.Undercover, bestS, best, here);
        var away = Math.Abs(scene.HereS - scene.HomeS) > 0.5;
        if (away && home <= ClearBelow) return new(SpotMove.Move, scene.HomeS, home, here);
        if (here <= ClearBelow) return new(SpotMove.Stay, scene.HereS, here, here);
        if (best <= here - Better) return new(SpotMove.Move, bestS, best, here);
        return new(SpotMove.Stay, scene.HereS, here, here);
    }

    /// <summary>The caption buttons (minimize, maximize, close) of a window whose title bar runs along this monitor's top.</summary>
    public static ScreenRect? CaptionButtons(ScreenRect window, ScreenRect monitor, int reserve, int depth)
    {
        if (window.Top > monitor.Top + depth || window.Bottom <= monitor.Top || window.Right <= monitor.Left || window.Left >= monitor.Right) return null;
        var right = Math.Min(window.Right, monitor.Right);
        var top = Math.Max(window.Top, monitor.Top);
        return new ScreenRect(right - reserve, top, right, top + depth);
    }

    /// <summary>How long a glide along the edge takes for this distance: quick for a hop, never a slow crawl.</summary>
    public static double GlideMs(double distance) => Math.Clamp(240 + Math.Abs(distance) * 0.16, 240, 620);

    private static ScreenRect Grow(ScreenRect r, int by) => new(r.Left - by, r.Top - by, r.Right + by, r.Bottom + by);

    private static bool Overlaps(ScreenRect a, ScreenRect b) =>
        Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left) && Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Top, b.Top);
}
