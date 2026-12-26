using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

public enum LiveVerb { Start, Stop, Status, Recent }

/// <param name="Roles">Which cameras; empty: not said.</param>
public sealed record LiveOrder(LiveVerb Verb, IReadOnlyList<string> Roles);

/// <summary>Looking on, rather than one look: "keep looking at me", "watch my desk", "stop watching". A single "look at me" stays one look.</summary>
public static partial class LiveTalk
{
    /// <param name="on">Live vision is on now, so "what just happened?" and "close the cameras" are about it.</param>
    public static LiveOrder? Parse(string request, bool on)
    {
        var s = Spaces().Replace(NotWord().Replace(request.ToLowerInvariant().Replace('’', '\''), " "), " ").Trim();
        s = Lead().Replace(s, "");
        if (s.Length is 0 or > 200) return null;
        var (desk, me) = (Desk().IsMatch(s), Me().IsMatch(s));
        IReadOnlyList<string> roles = Both().IsMatch(s) || desk && me ? [CameraRole.User, CameraRole.Desk] : desk ? [CameraRole.Desk] : me ? [CameraRole.User] : [];
        var named = roles.Count > 0 || Mode().IsMatch(s);
        if (Off().IsMatch(s) && (named || on) && !Else().IsMatch(s) || on && Shut().IsMatch(s)) return new(LiveVerb.Stop, roles);
        if (Asks().IsMatch(s)) return new(LiveVerb.Status, roles);
        if (on && Recent().IsMatch(s)) return new(LiveVerb.Recent, roles);
        if (Else().IsMatch(s)) return null;
        return On().IsMatch(s) && named ? new(LiveVerb.Start, roles.Count > 0 ? roles : [CameraRole.User]) : null;
    }

    [GeneratedRegex(@"[^\w\s']")] private static partial Regex NotWord();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^(?:(?:hey|ok|okay|please|jarvis|now|and|so|can you|could you|will you|would you|i want you to|you can|you may|let's)\s+)+")] private static partial Regex Lead();
    [GeneratedRegex(@"\b(?:desk|desktop|table|workbench)\b")] private static partial Regex Desk();
    [GeneratedRegex(@"\b(?:me|myself|my (?:face|hands?))\b")] private static partial Regex Me();
    [GeneratedRegex(@"\b(?:both|two) (?:web)?cam(?:era)?s\b|\bdual (?:mode|vision|camera)\b|\bme and (?:my |the )?(?:desk|desktop|table)\b")] private static partial Regex Both();
    [GeneratedRegex(@"\blive (?:vision|mode|view|look)\b|\bvision mode\b")] private static partial Regex Mode();
    [GeneratedRegex(@"^(?:stop|quit|end|don't|do not|no more|finish|cancel|turn off|switch off|disable|pause)\b(?=.*\b(?:look|looking|watch|watching|seeing|observing|live|vision|eye|staring)\b)|^look away\b")] private static partial Regex Off();
    [GeneratedRegex(@"^(?:close|turn off|switch off|stop|shut)\b.*\b(?:web)?cam(?:era)?s?\b")] private static partial Regex Shut();
    [GeneratedRegex(@"^(?:are you (?:still )?(?:watching|looking on|looking at (?:me|my desk) (?:still|live))|is live (?:vision|mode) (?:still )?on|are you still looking)\b")] private static partial Regex Asks();
    [GeneratedRegex(@"\b(?:keep|start|continue|carry on|go on|stay|begin)\b.*\b(?:look|looking|watch|watching|seeing|observing|an eye)\b|^(?:watch|observe|monitor) (?:me|both|my (?:desk|table|hands?|face)|the (?:desk|table))\b(?! (?:for a (?:second|moment)|once))|\bwhile you(?:'re| are)? (?:look|looking|watch|watching|see|seeing)\b|^(?:start|turn on|switch on|enable|begin|go to|activate)\b.*\b(?:live (?:vision|mode|look)|vision mode)\b")] private static partial Regex On();
    [GeneratedRegex(@"\b(?:what|did you see what|did you (?:see|notice|catch)) (?:did )?(?:i|that|it|just|happened)\b.*|\bwhat (?:just )?(?:happened|changed|moved)\b|^(?:did|have) (?:you )?(?:see|seen|notice|noticed|catch) (?:that|it|anything|something)\b|^(?:did|has) (?:anything|something) (?:changed?|moved?|happen(?:ed)?)\b|\bwhat (?:did|have) (?:you|i) (?:just )?(?:seen|see|do|done|noticed?|put|move|take)\b.*")] private static partial Regex Recent();
    /// <summary>Films, videos, servers: watching something else.</summary>
    [GeneratedRegex(@"\b(?:movie|film|video|youtube|show|series|server|price|stock|website|container|download|folder|news|weather|timer|remind|music|song)s?\b")] private static partial Regex Else();
}

/// <summary>
/// Whether something moved, told from a coarse map of how bright each part of the picture is. That takes a few milliseconds and no model, so the model only looks
/// when there's something new to see. A lamp or the camera's own exposure changes all of it at once and isn't movement.
/// </summary>
public sealed class MotionWatch
{
    public const int Columns = 32, Rows = 18;
    private const double Step = 9, Moves = 0.012, Differs = 0.008;
    private byte[]? _last, _calm;
    private DateTime _movedAt, _since;
    private bool _moving;

    /// <param name="Moving">Something is moving right now.</param>
    /// <param name="Peak">More has changed than in any frame of this movement so far: the one to keep.</param>
    /// <param name="Over">A movement has just ended, or has gone on long enough to be looked at.</param>
    /// <param name="Lasting">Over, and the place doesn't look as it did before.</param>
    public sealed record Seen(bool Moving, bool Peak, bool Over, bool Lasting, double Changed);

    private double _most;

    /// <summary>The share of the picture that changed, leaving out what changed everywhere alike.</summary>
    public static double Changed(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length || a.Length == 0) return 1;
        var by = new int[a.Length];
        for (var i = 0; i < a.Length; i++) by[i] = b[i] - a[i];
        var sorted = (int[])by.Clone();
        Array.Sort(sorted);
        var all = sorted[sorted.Length / 2];
        return by.Count(d => Math.Abs(d - all) > Step) / (double)a.Length;
    }

    public Seen Feed(byte[] map, DateTime at)
    {
        if (_last is null) { (_last, _calm) = (map, map); return new(false, false, false, false, 0); }
        var changed = Changed(_last, map);
        _last = map;
        if (changed >= Moves)
        {
            if (!_moving) (_moving, _since, _most) = (true, at, 0);
            _movedAt = at;
            var peak = changed > _most;
            _most = Math.Max(_most, changed);
            if (at - _since < TimeSpan.FromSeconds(6)) return new(true, peak, false, false, changed);
            (_since, _most) = (at, 0); // goes on and on: looked at now and then, not only once it ends
            return new(true, peak, true, false, changed);
        }
        if (!_moving) { _calm = map; return new(false, false, false, false, changed); } // slow daylight goes along with it
        if (at - _movedAt < TimeSpan.FromSeconds(1.2)) return new(true, false, false, false, changed);
        _moving = false;
        var lasting = Changed(_calm!, map) >= Differs;
        _calm = map;
        return new(false, false, true, lasting, changed);
    }

    /// <summary>How long until the next frame: often while something moves, seldom when all is quiet.</summary>
    public TimeSpan Next(DateTime now) => _moving ? TimeSpan.FromMilliseconds(350) : TimeSpan.FromMilliseconds(now - _movedAt < TimeSpan.FromSeconds(30) ? 700 : 1500);
}

/// <param name="Jpeg">The frame in which it was clearest; gone after a few minutes.</param>
/// <param name="Said">What the model saw in it; null: not looked at yet.</param>
public sealed record Moment(DateTime At, string Role, byte[] Jpeg, bool Lasting, string? Said = null);

/// <summary>The last things that happened before the cameras, while live vision is on. In memory only: nothing of it is stored.</summary>
public sealed class LiveLog
{
    public const int Most = 8;
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(5);
    private readonly List<Moment> _all = [];

    public void Add(Moment m) { lock (_all) { _all.Add(m); while (_all.Count > Most) _all.RemoveAt(0); } }
    public void Tell(Moment m, string said) { lock (_all) { var i = _all.IndexOf(m); if (i >= 0) _all[i] = m with { Said = said }; } }
    public void Tidy(DateTime now) { lock (_all) _all.RemoveAll(m => now - m.At > Kept); }
    public void Clear() { lock (_all) _all.Clear(); }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<Moment> Last(string? role, DateTime now) { Tidy(now); lock (_all) return [.. _all.Where(m => role is null || m.Role == role).Reverse()]; }

    /// <summary>"12 seconds ago", as he'd say it.</summary>
    public static string Ago(DateTime at, DateTime now) => (now - at).TotalSeconds switch
    {
        < 5 => "just now", < 55 => $"about {Math.Max(5, (int)Math.Round((now - at).TotalSeconds / 5) * 5)} seconds ago", < 100 => "about a minute ago", var s => $"about {Math.Round(s / 60)} minutes ago",
    };
}
