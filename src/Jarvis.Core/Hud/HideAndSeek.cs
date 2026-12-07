namespace Jarvis.Core.Hud;

/// <summary>How a game of hide and seek ended: found him near his hiding place, gave up searching all over, or never looked.</summary>
public enum SeekEnd { Found, Searching, NeverLooked }

/// <summary>
/// His little trick: once in a while, when he's idle and the owner is busy at the PC, he hides (fades out and slips
/// to another edge or corner of the monitor). When the owner goes hunting for him, the pointer darting all over the
/// screen or landing near his hiding place, he pops out there and says something sassy, staying the small dot.
/// </summary>
public static class HideAndSeek
{
    /// <summary>How long he waits between games: a while, and never on a timetable.</summary>
    public static TimeSpan NextGame(Random random) => TimeSpan.FromMinutes(25 + random.NextDouble() * 35);

    /// <summary>How long he stays hidden if nobody comes looking.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(3);

    /// <summary>How close the pointer has to come to his hiding place to find him, in pixels.</summary>
    public const double FoundWithin = 130;

    /// <summary>Searching all over: the pointer covered this many pixels in <see cref="SearchWindow"/>.</summary>
    public const double SearchDistance = 4500;

    public static readonly TimeSpan SearchWindow = TimeSpan.FromSeconds(6);

    private static readonly string[] FoundLines =
    [
        "Found me. Took you long enough, sir.",
        "I wasn't hiding. I was being strategically invisible.",
        "Ten more seconds and I'd have won.",
        "Fine, you found me. Don't let it go to your head.",
    ];

    private static readonly string[] SearchingLines =
    [
        "Relax, sir. I'm not playing hide and seek. Okay, I was.",
        "Looking for me? I was right here. Mostly.",
        "All that mouse waving for little old me? I'm flattered.",
        "Calm down, I'm here. I just needed a moment of mystery.",
    ];

    private static readonly string[] NeverLookedLines =
    [
        "You didn't even look for me. Rude.",
        "I was hiding for three minutes, sir. Nobody came.",
        "Back from my secret hideout. You didn't notice, did you?",
    ];

    /// <summary>What he says when the game ends.</summary>
    public static string Line(SeekEnd end, Random random)
    {
        var lines = end switch { SeekEnd.Found => FoundLines, SeekEnd.Searching => SearchingLines, _ => NeverLookedLines };
        return lines[random.Next(lines.Length)];
    }

    /// <summary>
    /// Where he hides on his monitor's rail: a top corner, halfway down a side, or near an end of the top edge. Never
    /// close to where he rests, so it's a real hiding place.
    /// </summary>
    public static double Spot(IslandRail rail, double homeS, Random random)
    {
        var (_, top, _, bottom) = rail.Edges;
        var mid = top + (bottom - top) * (0.35 + random.NextDouble() * 0.3);
        var candidates = new List<double>
        {
            rail.CornerS(true), rail.CornerS(false), rail.SideS(true, mid), rail.SideS(false, mid),
            rail.TopStart + 120, rail.TopEnd - 120,
        };
        var far = candidates.Where(s => Math.Abs(s - homeS) > 300).ToList();
        var pool = far.Count > 0 ? far : candidates;
        return pool[random.Next(pool.Count)];
    }
}

/// <summary>How far the pointer has travelled lately: hunting for him looks like a lot of movement in a short time.</summary>
public sealed class PointerTrail
{
    private readonly Queue<(double Ms, double Step)> _steps = new();
    private (double X, double Y)? _last;
    private double _total;

    public void Add(double x, double y, double ms, double windowMs)
    {
        if (_last is { } last)
        {
            var step = Math.Sqrt((x - last.X) * (x - last.X) + (y - last.Y) * (y - last.Y));
            if (step > 0.5)
            {
                _steps.Enqueue((ms, step));
                _total += step;
            }
        }
        _last = (x, y);
        while (_steps.Count > 0 && ms - _steps.Peek().Ms > windowMs) _total -= _steps.Dequeue().Step;
    }

    /// <summary>Pixels moved within the window.</summary>
    public double Distance => Math.Max(0, _total);

    public void Clear()
    {
        _steps.Clear();
        _last = null;
        _total = 0;
    }
}
