namespace Jarvis.Core.Hud;

/// <summary>
/// How the island moves from where it is to where it should be. On one monitor it glides, easing in and out
/// over a time that grows with the distance. To another monitor it behaves like a notch: it slides up into the
/// top edge of the screen it's leaving, and drops down from the top edge of the one it's going to, with a
/// small springy settle. It never travels across the gap. Time is passed in (milliseconds), so this doesn't
/// depend on how often the frame timer fires, and it always lands exactly on the goal.
/// </summary>
public sealed class IslandGlide
{
    /// <summary>Slide up into the top edge.</summary>
    public const double LeaveMs = 200;

    /// <summary>Drop down from the top edge on the other monitor, with the settle.</summary>
    public const double ArriveMs = 360;

    private double _fromX, _fromY, _toX, _toY, _startMs, _durationMs, _lift;
    private bool _moving;

    // Sliding aside: a lively move along the edge (a small lean back, the slide, a little past and back).
    private bool _lively;

    // Dodging the pointer: off at once, fast, landing softly (7 Dec: the slide was slow and looked like steps).
    private bool _dodge;

    /// <summary>The most he leans back before a slide, or runs past the spot before settling, in pixels.</summary>
    public const double Overshoot = 16;

    // Crossing to another monitor: up out of sight here, then down into place there.
    private bool _across;
    private double _leaveY, _arriveY;

    /// <summary>True while it is still on its way.</summary>
    public bool Moving => _moving;

    /// <summary>Starts a glide from the current drawn spot to the goal (or re-aims it mid-flight, without a jump).</summary>
    public void Aim(double fromX, double fromY, double toX, double toY, double nowMs, bool crossesMonitor)
    {
        var distance = Math.Sqrt((toX - fromX) * (toX - fromX) + (toY - fromY) * (toY - fromY));
        if (distance < 0.5)
        {
            _moving = false;
            return;
        }
        (_fromX, _fromY, _toX, _toY, _startMs) = (fromX, fromY, toX, toY, nowMs);
        _durationMs = Math.Clamp(260 + distance * 0.35, 260, 720);
        _lift = crossesMonitor ? Math.Clamp(distance * 0.12, 24, 70) : 0;
        _across = false;
        _lively = false;
        _dodge = false;
        _moving = true;
    }

    /// <summary>
    /// Slides him along the edge he's on, out of the way (or back home): he leans back a touch, slides, runs a little
    /// past the spot and settles into it. Never hidden on the way, so you see where he went.
    /// </summary>
    public void Slide(double fromX, double fromY, double toX, double toY, double nowMs)
    {
        var distance = Math.Sqrt((toX - fromX) * (toX - fromX) + (toY - fromY) * (toY - fromY));
        if (distance < 0.5)
        {
            _moving = false;
            return;
        }
        (_fromX, _fromY, _toX, _toY, _startMs) = (fromX, fromY, toX, toY, nowMs);
        _durationMs = Math.Clamp(300 + distance * 0.3, 320, 760);
        (_lift, _across, _lively, _dodge, _moving) = (0, false, true, false, true);
    }

    /// <summary>
    /// Gets out of the pointer's way: one quick, smooth move along the edge that starts at full speed and lands softly
    /// (a fifth of a second or so), never a lean back or a series of little steps.
    /// </summary>
    public void Dodge(double fromX, double fromY, double toX, double toY, double nowMs)
    {
        var distance = Math.Sqrt((toX - fromX) * (toX - fromX) + (toY - fromY) * (toY - fromY));
        if (distance < 0.5)
        {
            _moving = false;
            return;
        }
        (_fromX, _fromY, _toX, _toY, _startMs) = (fromX, fromY, toX, toY, nowMs);
        _durationMs = Math.Clamp(170 + distance * 0.12, 180, 320);
        (_lift, _across, _lively, _dodge, _moving) = (0, false, false, true, true);
    }

    /// <summary>
    /// Moves to another monitor the notch way: up into the top edge of this screen (<paramref name="leaveTop"/>),
    /// then down from the top edge of the other (<paramref name="arriveTop"/>). <paramref name="height"/> is how
    /// tall the island is, so it hides completely above the edge.
    /// </summary>
    public void AimAcross(double fromX, double fromY, double toX, double toY, double nowMs, double leaveTop, double arriveTop, double height)
    {
        (_fromX, _fromY, _toX, _toY, _startMs) = (fromX, fromY, toX, toY, nowMs);
        _leaveY = leaveTop - height - 6;   // fully above this screen's top edge
        _arriveY = arriveTop - height - 6; // just above the other screen's top edge
        _durationMs = LeaveMs + ArriveMs;
        _lift = 0;
        _dodge = false;
        _across = true;
        _moving = true;
    }

    /// <summary>Where the island should be drawn at this time. Lands exactly on the goal, then stops.</summary>
    public (double X, double Y) Step(double nowMs)
    {
        if (!_moving) return (_toX, _toY);
        if (_across)
        {
            var elapsed = nowMs - _startMs;
            if (elapsed < LeaveMs)
            {
                // speeding up as it tucks into the edge
                var up = Math.Clamp(elapsed / LeaveMs, 0, 1);
                return (_fromX, _fromY + (_leaveY - _fromY) * up * up * up);
            }
            var down = Math.Clamp((elapsed - LeaveMs) / ArriveMs, 0, 1);
            if (down >= 1)
            {
                _moving = false;
                return (_toX, _toY);
            }
            return (_toX, _arriveY + (_toY - _arriveY) * EaseOutBack(down));
        }
        var t = Math.Clamp((nowMs - _startMs) / _durationMs, 0, 1);
        if (_lively)
        {
            if (t >= 1)
            {
                (_moving, _lively) = (false, false);
                return (_toX, _toY);
            }
            return (Along(_fromX, _toX, t), Along(_fromY, _toY, t));
        }
        var e = _dodge ? EaseOutCubic(t) : EaseInOutCubic(t);
        var x = _fromX + (_toX - _fromX) * e;
        var y = _fromY + (_toY - _fromY) * e - _lift * Math.Sin(Math.PI * e); // up (smaller y) in the middle of a crossing
        if (t >= 1)
        {
            _moving = false;
            return (_toX, _toY);
        }
        return (x, y);
    }

    /// <summary>True while it's hidden above the edge or dropping in on another monitor (no arrow then).</summary>
    public bool Crossing => _moving && _across;

    /// <summary>Fast in, a little past the spot, then settles back: the notch's springy drop.</summary>
    public static double EaseOutBack(double t)
    {
        const double c1 = 1.25, c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }

    /// <summary>A lively slide from a to b at time t (0 to 1): a small lean back, the move, a little past b, then b. The lean and the overshoot are capped at <see cref="Overshoot"/> pixels.</summary>
    public static double Along(double a, double b, double t)
    {
        var e = EaseInOutBack(Math.Clamp(t, 0, 1));
        var x = a + (b - a) * e;
        var dir = Math.Sign(b - a);
        if (dir == 0) return b;
        // never further back than the cap before setting off, nor further past the spot than the cap
        if ((x - a) * dir < -Overshoot) x = a - dir * Overshoot;
        if ((x - b) * dir > Overshoot) x = b + dir * Overshoot;
        return x;
    }

    /// <summary>Eases in with a small wind-up and out with a small overshoot (a gentle "back" curve).</summary>
    public static double EaseInOutBack(double t)
    {
        const double c1 = 0.9, c2 = c1 * 1.525;
        return t < 0.5
            ? Math.Pow(2 * t, 2) * ((c2 + 1) * 2 * t - c2) / 2
            : (Math.Pow(2 * t - 2, 2) * ((c2 + 1) * (t * 2 - 2) + c2) + 2) / 2;
    }

    /// <summary>Full speed at once, then a soft landing.</summary>
    public static double EaseOutCubic(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    /// <summary>Slow start, steady middle, soft landing.</summary>
    public static double EaseInOutCubic(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
}
