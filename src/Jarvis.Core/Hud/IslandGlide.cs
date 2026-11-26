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
        _moving = true;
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
        var e = EaseInOutCubic(t);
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

    /// <summary>Slow start, steady middle, soft landing.</summary>
    public static double EaseInOutCubic(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
}
