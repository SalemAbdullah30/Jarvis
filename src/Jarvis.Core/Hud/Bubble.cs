namespace Jarvis.Core.Hud;

/// <summary>Where on his monitor's edge he sits: along the top, in a top corner, or on a side.</summary>
public enum IslandSpot { Top, TopLeft, TopRight, Left, Right, Bottom }

/// <summary>
/// The "corner bubble" look. Resting, he's a half circle on the edge he's on, and a quarter circle that fills a top
/// corner, flush against both edges (6 Dec: bent round the corner he left a gap there). Opened, he's a card hanging
/// flat from that edge: square where he meets the screen's edge, round everywhere else, text always level. Nothing
/// is ever bent.
/// </summary>
public static class BubbleShape
{
    /// <summary>
    /// The resting bubble's radius on the top edge or a side, at 100% display scaling (9 Dec: 28 was too small to find;
    /// 40 reads at a glance on a 1440p screen). Scaled by the monitor's DPI and by mini_hud.size.
    /// </summary>
    public const int Radius = 40;

    /// <summary>The quarter circle's radius in a corner (1.4 times the edge bubble's, so it looks the same size).</summary>
    public const int CornerRadius = 56;

    /// <summary>The smallest and largest bubble the owner can pick (mini_hud.size, "make yourself bigger").</summary>
    public const int MinSize = 24, MaxSize = 72;

    /// <summary>The bubble's radius on a monitor: the chosen size (at 100%) times the monitor's scaling.</summary>
    public static int Scaled(int size, double scale) => (int)Math.Round(Math.Clamp(size, MinSize, MaxSize) * Math.Clamp(scale, 0.5, 4));

    /// <summary>The corner's quarter circle for an edge bubble of this radius.</summary>
    public static int CornerFor(int radius) => (int)Math.Round(radius * (double)CornerRadius / Radius);

    public static bool IsCorner(IslandSpot spot) => spot is IslandSpot.TopLeft or IslandSpot.TopRight;

    public static bool IsSide(IslandSpot spot) => spot is IslandSpot.Left or IslandSpot.Right;

    /// <summary>The resting bubble's frame: a half circle on an edge, a quarter circle in a corner.</summary>
    public static (int W, int H) Resting(IslandSpot spot, int radius = Radius) => spot switch
    {
        IslandSpot.TopLeft or IslandSpot.TopRight => (CornerFor(radius), CornerFor(radius)),
        IslandSpot.Left or IslandSpot.Right => (radius, 2 * radius),
        _ => (2 * radius, radius),
    };

    /// <summary>Which sides of the frame lie on the screen's edge (left, top, right, bottom).</summary>
    public static (bool L, bool T, bool R, bool B) Flush(IslandSpot spot) => spot switch
    {
        IslandSpot.Top => (false, true, false, false),
        IslandSpot.TopLeft => (true, true, false, false),
        IslandSpot.TopRight => (false, true, true, false),
        IslandSpot.Left => (true, false, false, false),
        IslandSpot.Right => (false, false, true, false),
        IslandSpot.Bottom => (false, false, false, true),
        _ => (false, false, false, false),
    };

    /// <summary>
    /// Signed distance from (x, y) to the body's outline (negative inside). The body is a rounded rectangle carried on
    /// past every side that lies on the screen's edge, so those corners are square and flush; a radius as big as the
    /// frame gives the half or quarter circle.
    /// </summary>
    public static double Distance(double x, double y, double w, double h, IslandSpot spot, double radius)
    {
        var (fl, ft, fr, fb) = Flush(spot);
        var x0 = fl ? -w : 0;
        var x1 = fr ? 2 * w : w;
        var y0 = ft ? -h : 0;
        var y1 = fb ? 2 * h : h;
        var bw = x1 - x0;
        var bh = y1 - y0;
        var r = Math.Min(radius, Math.Min(bw, bh) / 2);
        var qx = Math.Abs(x - x0 - bw / 2) - (bw / 2 - r);
        var qy = Math.Abs(y - y0 - bh / 2) - (bh / 2 - r);
        return Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    /// <summary>How far (x, y) is from the nearest side that lies on the screen's edge (where no glowing rim belongs).</summary>
    public static double FromEdge(double x, double y, double w, double h, IslandSpot spot)
    {
        var (fl, ft, fr, fb) = Flush(spot);
        var d = double.MaxValue;
        if (fl) d = Math.Min(d, x);
        if (ft) d = Math.Min(d, y);
        if (fr) d = Math.Min(d, w - x);
        if (fb) d = Math.Min(d, h - y);
        return d;
    }

    /// <summary>Where the ring sits in the resting bubble: in the round part, away from the edge.</summary>
    public static (double X, double Y) Core(IslandSpot spot, double w, double h) => spot switch
    {
        IslandSpot.TopLeft => (w * 0.38, h * 0.38),
        IslandSpot.TopRight => (w * 0.62, h * 0.38),
        IslandSpot.Left => (w * 0.42, h / 2),
        IslandSpot.Right => (w * 0.58, h / 2),
        IslandSpot.Bottom => (w / 2, h * 0.58),
        _ => (w / 2, h * 0.44),
    };

    /// <summary>
    /// The screen box for a frame this size at this spot of a monitor (its top edge, the work area's sides and bottom):
    /// flush against the edge or the corner. <paramref name="along"/> is his centre along a side (y); unused elsewhere.
    /// </summary>
    public static ScreenRectD Box(IslandSpot spot, double left, double top, double right, double bottom, double along, int w, int h, int corner = CornerRadius)
    {
        var y = Math.Clamp(along - h / 2.0, top + corner, Math.Max(top + corner, bottom - h - 6));
        return spot switch
        {
            IslandSpot.TopLeft => new(left, top, w, h),
            IslandSpot.TopRight => new(right - w, top, w, h),
            IslandSpot.Left => new(left, y, w, h),
            IslandSpot.Right => new(right - w, y, w, h),
            _ => new(Math.Clamp(along - w / 2.0, left, Math.Max(left, right - w)), top, w, h),
        };
    }
}

/// <summary>A rectangle in screen pixels, with fractions (the glide moves in fractions).</summary>
public readonly record struct ScreenRectD(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>"Make yourself bigger / smaller / tiny / normal size": the bubble's next size, and what he says about it.</summary>
public static class IslandSizes
{
    /// <summary>How much one "bigger" or "smaller" changes the radius (at 100% scaling).</summary>
    public const int Step = 8;

    /// <summary>The size after a step: ±1 or ±2 a step each way, ±3 and beyond all the way, 0 back to the default.</summary>
    public static int Next(int size, int step, int normal) => step switch
    {
        0 => Math.Clamp(normal, BubbleShape.MinSize, BubbleShape.MaxSize),
        >= 3 => BubbleShape.MaxSize,
        <= -3 => BubbleShape.MinSize,
        _ => Math.Clamp(size + step * Step, BubbleShape.MinSize, BubbleShape.MaxSize),
    };

    /// <summary>What he says: done, or that he's already as big or as small as he gets (9 Dec: "Smaller it is." at the limit).</summary>
    public static string Say(int before, int after, int step) => step switch
    {
        0 => "Back to my normal size.",
        > 0 when after == before => "That's as big as I get, sir.",
        < 0 when after == before => "That's as small as I get.",
        >= 3 => "As big as I get.",
        <= -3 => "Tiny it is.",
        > 0 => "Bigger it is.",
        _ => "Smaller it is.",
    };
}
