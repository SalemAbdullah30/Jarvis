namespace Jarvis.Core.Hud;

/// <summary>
/// How the island glides from where it is to where it should be. It eases in and out over a time that grows
/// with the distance, so a short nudge is quick and a jump to another monitor is a smooth flight. When the
/// monitor changes, the path arcs up a little so it reads as moving over the gap between screens, not sliding
/// through it. Time is passed in (milliseconds), so this doesn't depend on how often the frame timer fires,
/// and it lands exactly on the goal.
/// </summary>
public sealed class IslandGlide
{
    private double _fromX, _fromY, _toX, _toY, _startMs, _durationMs, _lift;
    private bool _moving;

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
        _moving = true;
    }

    /// <summary>Where the island should be drawn at this time. Lands exactly on the goal, then stops.</summary>
    public (double X, double Y) Step(double nowMs)
    {
        if (!_moving) return (_toX, _toY);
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

    /// <summary>Slow start, steady middle, soft landing.</summary>
    public static double EaseInOutCubic(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
}
