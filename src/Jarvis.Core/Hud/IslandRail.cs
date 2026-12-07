using Jarvis.Core.Desktop;

namespace Jarvis.Core.Hud;

/// <summary>
/// The rail a docked island runs on: up the left side of its monitor, round the top-left corner, along the top edge,
/// round the top-right corner and down the right side. A spot on it is a distance (s) from the bottom of the left
/// side. His body follows the rail, so in a corner it bends round it, and pushed toward another monitor he wraps
/// round the corner and slides down the side instead of crossing. Everything stays inside his own monitor.
/// </summary>
public sealed class IslandRail
{
    /// <summary>How tightly the rail turns in a corner for the small orb and the pill. A thicker card turns wider (<see cref="For"/>).</summary>
    public const double Radius = 96;

    /// <summary>The gap he keeps from the bottom end of a side.</summary>
    public const int Margin = 6;

    private readonly double _l, _t, _r, _b, _rad, _side, _arc, _top;

    /// <summary>The rail of a monitor: its top edge (he hangs from it like a notch) and the sides of its work area.</summary>
    public IslandRail(MonitorInfo on, double radius = Radius) : this(on.Work.Left, on.Bounds.Top, on.Work.Right, on.Work.Bottom, radius)
    {
    }

    public IslandRail(double left, double top, double right, double bottom, double radius = Radius)
    {
        (_l, _t, _r, _b, _rad) = (left, top, right, bottom, radius);
        _side = Math.Max(0, _b - (_t + _rad));
        _arc = Math.PI * _rad / 2;
        _top = Math.Max(0, (_r - _rad) - (_l + _rad));
    }

    /// <summary>
    /// The rail to draw a body this thick along: the corner turns wider than he is thick, so a tall card bends round it
    /// instead of tearing. The small orb and the pill use the usual rail.
    /// </summary>
    public static IslandRail For(MonitorInfo on, int thickness) => new(on, Math.Max(Radius, thickness * 1.5));

    /// <summary>How tightly this rail turns in a corner.</summary>
    public double CornerRadius => _rad;

    /// <summary>
    /// The same spot on this rail as <paramref name="s"/> on <paramref name="other"/> (of the same monitor): where it
    /// touches the screen's edge there. Straight stretches keep the exact spot; in a corner it keeps the angle.
    /// </summary>
    public double From(IslandRail other, double s)
    {
        if (Math.Abs(other._rad - _rad) < 0.001) return s;
        var p = other.At(s);
        return Local(p.X, p.Y).U;
    }

    /// <summary>The whole rail, end to end.</summary>
    public double Length => 2 * _side + 2 * _arc + _top;

    /// <summary>Where the straight top edge starts and ends.</summary>
    public double TopStart => _side + _arc;

    public double TopEnd => _side + _arc + _top;

    /// <summary>The spot on the top edge at this x.</summary>
    public double TopS(double x) => TopStart + (x - (_l + _rad));

    /// <summary>
    /// The point on the screen's edge at s, the way the rail runs there (a unit vector toward bigger s), and the way
    /// into the screen (a unit vector). Past either end it carries straight on.
    /// </summary>
    public (double X, double Y, double Tx, double Ty, double Nx, double Ny) At(double s)
    {
        if (s < _side) return (_l, _b - s, 0, -1, 1, 0);
        if (s < TopStart)
        {
            var a = Math.PI + (s - _side) / _rad;
            var (c, sn) = (Math.Cos(a), Math.Sin(a));
            return (_l + _rad + _rad * c, _t + _rad + _rad * sn, -sn, c, -c, -sn);
        }
        if (s <= TopEnd) return (_l + _rad + (s - TopStart), _t, 1, 0, 0, 1);
        if (s < TopEnd + _arc)
        {
            var a = 1.5 * Math.PI + (s - TopEnd) / _rad;
            var (c, sn) = (Math.Cos(a), Math.Sin(a));
            return (_r - _rad + _rad * c, _t + _rad + _rad * sn, -sn, c, -c, -sn);
        }
        return (_r, _t + _rad + (s - TopEnd - _arc), 0, 1, -1, 0);
    }

    /// <summary>The screen point <paramref name="depth"/> pixels in from the edge at s.</summary>
    public (double X, double Y) Inside(double s, double depth)
    {
        var p = At(s);
        return (p.X + p.Nx * depth, p.Y + p.Ny * depth);
    }

    /// <summary>
    /// A screen point in rail terms: U is the spot on the rail it's beside, V how far in from the edge it is
    /// (negative outside the rail, like the rounded-off bit of a corner). The opposite of <see cref="Inside"/>.
    /// </summary>
    public (double U, double V) Local(double x, double y)
    {
        var cl = _l + _rad;
        var cr = _r - _rad;
        var cy = _t + _rad;
        if (y < cy && x < cl) return Corner(x - cl, y - cy, Math.PI, _side);
        if (y < cy && x > cr) return Corner(x - cr, y - cy, 1.5 * Math.PI, TopEnd);
        var top = (U: TopStart + (x - cl), V: y - _t);
        if (y < cy) return top;
        var left = (U: _b - y, V: x - _l);
        var right = (U: TopEnd + _arc + (y - cy), V: _r - x);
        var side = left.V <= right.V ? left : right;
        return x >= cl && x <= cr && top.V < side.V ? top : side;
    }

    private (double U, double V) Corner(double dx, double dy, double from, double startS)
    {
        var a = Math.Atan2(dy, dx);
        if (a < 0) a += 2 * Math.PI;
        a = Math.Clamp(a, from, from + Math.PI / 2);
        return (startS + (a - from) * _rad, _rad - Math.Sqrt(dx * dx + dy * dy));
    }

    /// <summary>
    /// Where a drag step takes him. Along the top edge only the sideways part of the drag counts. Off it (in a corner
    /// or on a side), pushing outward toward the other monitor or dragging down carries him on round the corner and
    /// down the side; pulling back into the screen or dragging up brings him back up onto the top edge. Nothing ever
    /// takes him past the edge, and he never gets stuck half way round a corner.
    /// </summary>
    public double Push(double s, double dx, double dy)
    {
        if (s >= TopStart && s <= TopEnd) return s + dx;
        return s < TopStart ? s + dx - dy : s + dx + dy;
    }

    /// <summary>Keeps a body this long on the rail, short of the bottom of either side.</summary>
    public double Clamp(double s, int length)
    {
        var lo = length / 2.0 + Margin;
        var hi = Math.Max(lo, Length - length / 2.0 - Margin);
        return Math.Clamp(s, lo, hi);
    }

    /// <summary>True when a body this long centred at s is all on the straight top edge.</summary>
    public bool OnTop(double s, int length) => s - length / 2.0 >= TopStart - 0.5 && s + length / 2.0 <= TopEnd + 0.5;

    /// <summary>True when it's all on the straight part of a side.</summary>
    public bool OnSide(double s, int length) => s + length / 2.0 <= _side + 0.5 || s - length / 2.0 >= TopEnd + _arc - 0.5;

    /// <summary>
    /// Where he settles when let go: where he is when he's straight (on the top edge or a side), otherwise the
    /// nearest spot where he is, so he never rests half bent in a corner.
    /// </summary>
    public double Settle(double s, int length)
    {
        if (OnTop(s, length) || OnSide(s, length)) return s;
        var half = length / 2.0;
        var spots = new List<double> { _side - half, TopEnd + _arc + half };
        if (_top >= length) spots.AddRange([TopStart + half, TopEnd - half]);
        return Clamp(spots.OrderBy(c => Math.Abs(c - s)).First(), length);
    }

    /// <summary>The monitor's edges the rail runs along: its top, the work area's sides and bottom.</summary>
    public (double Left, double Top, double Right, double Bottom) Edges => (_l, _t, _r, _b);

    /// <summary>
    /// Where s is for the corner bubble: on a side, round a top corner (the whole bend is the corner: he sits in it
    /// as a quarter circle), or along the top.
    /// </summary>
    public IslandSpot SpotAt(double s) =>
        s < _side ? IslandSpot.Left : s < TopStart ? IslandSpot.TopLeft : s <= TopEnd ? IslandSpot.Top
        : s < TopEnd + _arc ? IslandSpot.TopRight : IslandSpot.Right;

    /// <summary>The middle of a top corner's bend: where he rests in that corner.</summary>
    public double CornerS(bool left) => left ? _side + _arc / 2 : TopEnd + _arc / 2;

    /// <summary>The spot on a side for a screen y (his centre there).</summary>
    public double SideS(bool left, double y) => left ? _b - y : TopEnd + _arc + (y - (_t + _rad));

    /// <summary>The spot for where a magnet push or a saved place puts him: a corner, a side at y, or the top at x.</summary>
    public double SpotS(IslandSpot spot, double along) => spot switch
    {
        IslandSpot.TopLeft => CornerS(true),
        IslandSpot.TopRight => CornerS(false),
        IslandSpot.Left => SideS(true, along),
        IslandSpot.Right => SideS(false, along),
        _ => TopS(along),
    };

    /// <summary>A saved point in a top corner (as he's saved there), as that corner's spot; null when it isn't one.</summary>
    public double? CornerAt(double x, double y)
    {
        if (y <= _t + 1.5 || y >= _t + _rad) return null;
        if (x < _l + _rad) return CornerS(true);
        if (x > _r - _rad) return CornerS(false);
        return null;
    }

    /// <summary>Where he settles when let go as the corner bubble: in a corner he stays in it; elsewhere where he is.</summary>
    public double SettleBubble(double s) => SpotAt(s) switch
    {
        IslandSpot.TopLeft => CornerS(true),
        IslandSpot.TopRight => CornerS(false),
        _ => s,
    };

    /// <summary>The edge he's mostly against at s.</summary>
    public IslandEdge EdgeAt(double s) => s < _side + _arc / 2 ? IslandEdge.Left : s > TopEnd + _arc / 2 ? IslandEdge.Right : IslandEdge.Top;

    /// <summary>
    /// The spot on a side for a point just inside it (one pixel in from the left or right edge, as he's saved there),
    /// or null when the point isn't on a side.
    /// </summary>
    public double? SideAt(double x, double y)
    {
        if (y <= _t + _rad || y > _b) return null;
        if (Math.Abs(x - (_l + 1)) < 1.5) return _b - y;
        if (Math.Abs(x - (_r - 1)) < 1.5) return TopEnd + _arc + (y - (_t + _rad));
        return null;
    }

    /// <summary>The screen box a body this long and thick takes at s, kept inside his monitor.</summary>
    public ScreenRect Box(double s, int length, int thickness)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        var reach = length / 2.0 + NotchShape.Shoulder;
        for (var u = s - reach; ; u += 2)
        {
            var at = Math.Min(u, s + reach);
            foreach (var depth in new[] { 0.0, thickness })
            {
                var (x, y) = Inside(at, depth);
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
            }
            if (at >= s + reach) break;
        }
        var left = (int)Math.Max(_l, Math.Floor(x0) - 1);
        var top = (int)Math.Max(_t, Math.Floor(y0) - 1);
        var right = (int)Math.Min(_r, Math.Ceiling(x1) + 1);
        var bottom = (int)Math.Min(_b, Math.Ceiling(y1) + 1);
        return new ScreenRect(left, top, Math.Max(left, right), Math.Max(top, bottom));
    }
}
