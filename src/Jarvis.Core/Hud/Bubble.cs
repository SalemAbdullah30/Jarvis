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
    /// <summary>The resting bubble's radius on the top edge or a side: a small dot of a half circle.</summary>
    public const int Radius = 22;

    /// <summary>The quarter circle's radius in a corner.</summary>
    public const int CornerRadius = 32;

    public static bool IsCorner(IslandSpot spot) => spot is IslandSpot.TopLeft or IslandSpot.TopRight;

    public static bool IsSide(IslandSpot spot) => spot is IslandSpot.Left or IslandSpot.Right;

    /// <summary>The resting bubble's frame: a half circle on an edge, a quarter circle in a corner.</summary>
    public static (int W, int H) Resting(IslandSpot spot, int radius = Radius) => spot switch
    {
        IslandSpot.TopLeft or IslandSpot.TopRight => (CornerRadius * radius / Radius, CornerRadius * radius / Radius),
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
    public static ScreenRectD Box(IslandSpot spot, double left, double top, double right, double bottom, double along, int w, int h)
    {
        var y = Math.Clamp(along - h / 2.0, top + CornerRadius, Math.Max(top + CornerRadius, bottom - h - 6));
        return spot switch
        {
            IslandSpot.TopLeft => new(left, top, w, h),
            IslandSpot.TopRight => new(right - w, top, w, h),
            IslandSpot.Left => new(left, y, w, h),
            IslandSpot.Right => new(right - w, y, w, h),
            _ => new(Math.Clamp(along - w / 2.0, left, Math.Max(left, right - w)), top, w, h),
        };
    }

    /// <summary>
    /// The magnet: while he's idle and the pointer comes close beside him (along his edge, where your tabs and
    /// buttons are), he slides away from it, like two magnets pushing apart. Coming at him straight from inside the
    /// screen (from below on the top edge) doesn't push him, so he can still be clicked. Returns where he goes: the spot
    /// and his new centre along it (x on the top edge, y on a side), or null to stay.
    /// </summary>
    public static (IslandSpot Spot, double Along)? PushAway(IslandSpot spot, ScreenRectD box, double px, double py,
        double left, double top, double right, double bottom, double reach = 64, double gap = 200)
    {
        if (px >= box.Left && px < box.Right && py >= box.Top && py < box.Bottom) return null; // on him: he's being used
        switch (spot)
        {
            case IslandSpot.Top:
            {
                if (py > box.Bottom + 24 || px < box.Left - reach || px > box.Right + reach) return null;
                if (px >= box.Left && px < box.Right) return null; // from below: reaching for him
                var cx = (box.Left + box.Right) / 2;
                var lo = left + CornerRadius + box.Width / 2 + 6;
                var hi = right - CornerRadius - box.Width / 2 - 6;
                var away = px < cx ? px + gap + box.Width / 2 : px - gap - box.Width / 2;
                var other = px < cx ? px - gap - box.Width / 2 : px + gap + box.Width / 2;
                if (away >= lo && away <= hi) return (IslandSpot.Top, away);
                if (other >= lo && other <= hi) return (IslandSpot.Top, other);
                return null;
            }
            case IslandSpot.Left or IslandSpot.Right:
            {
                var inner = spot == IslandSpot.Left ? box.Right : box.Left;
                var outside = spot == IslandSpot.Left ? px > inner + 24 : px < inner - 24;
                if (outside || py < box.Top - reach || py > box.Bottom + reach) return null;
                if (py >= box.Top && py < box.Bottom) return null; // from inside the screen: reaching for him
                var cy = (box.Top + box.Bottom) / 2;
                var lo = top + CornerRadius + box.Height / 2 + 6;
                var hi = bottom - box.Height / 2 - 6;
                var away = py < cy ? py + gap + box.Height / 2 : py - gap - box.Height / 2;
                var other = py < cy ? py - gap - box.Height / 2 : py + gap + box.Height / 2;
                if (away >= lo && away <= hi) return (spot, away);
                if (other >= lo && other <= hi) return (spot, other);
                return null;
            }
            case IslandSpot.TopLeft or IslandSpot.TopRight:
            {
                if (px < box.Left - reach || px > box.Right + reach || py > box.Bottom + reach) return null;
                var beside = spot == IslandSpot.TopLeft ? px > box.Right : px < box.Left;
                var under = py > box.Bottom;
                if (beside && under) return null; // straight in from the screen: reaching for him
                if (beside)
                {
                    // along the top toward him (a tab, a menu): down the side out of the way
                    var side = spot == IslandSpot.TopLeft ? IslandSpot.Left : IslandSpot.Right;
                    return (side, top + CornerRadius + gap + Radius);
                }
                // down the side toward him: along the top out of the way
                var x = spot == IslandSpot.TopLeft ? left + CornerRadius + gap + Radius : right - CornerRadius - gap - Radius;
                return (IslandSpot.Top, x);
            }
            default:
                return null;
        }
    }
}

/// <summary>A rectangle in screen pixels, with fractions (the glide moves in fractions).</summary>
public readonly record struct ScreenRectD(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}
