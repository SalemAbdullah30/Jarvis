using Jarvis.Core.Desktop;
using Jarvis.Core.Hud;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>
/// The smart bubble (9 Dec). He reads the edges of his monitor (his eyes: <see cref="ScreenEyes"/>) and sits where he
/// covers nothing (<see cref="SmartSpot"/>): not on text, icons or buttons, never on a window's close button, and away
/// from where the owner is clicking. When nowhere is clear he goes undercover: he tucks into the edge as a thin line
/// that clicks pass through. Reaching for him there (the pointer pushed into the edge at his line, or hunting round the
/// screen's edges), talking to him, or asking "where are you?" brings him out.
/// </summary>
internal sealed partial class Island
{
    /// <summary>He looks along the screen's edges and sits where he covers nothing (mini_hud.smart).</summary>
    public bool Smart { get; set; } = true;

    /// <summary>When nowhere is clear he may tuck into the edge as a thin line (mini_hud.undercover).</summary>
    public bool UndercoverAllowed { get; set; } = true;

    /// <summary>The bubble's radius at 100% display scaling (mini_hud.size, "make yourself bigger").</summary>
    public int Size
    {
        get => _size;
        set => _size = Math.Clamp(value, BubbleShape.MinSize, BubbleShape.MaxSize);
    }

    /// <summary>Found while undercover: the pointer pushed into the edge at his line, or hunting round the screen for him.</summary>
    public Action<Reach>? Reached { get; set; }

    /// <summary>A chip on his card was clicked (its words).</summary>
    public Action<string>? ChipClicked { get; set; }

    /// <summary>Tucked into the edge right now.</summary>
    public bool IsUndercover => _undercover;

    /// <summary>Where his own moves are written down (so a bad spot can be traced in the log).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>What's under a screen point (the window, and whether it's its title bar), for the log when he's told he covers something.</summary>
    public Func<int, int, string?>? WindowAt { get; set; }

    /// <summary>Places he was told he covers something ("move yourself, you're covering the area"), avoided for a while.</summary>
    private readonly List<(ScreenRect Area, DateTime Until)> _avoid = [];

    /// <summary>A move he was told to make, done on his next look (he needs his eyes for it); Done says where he went.</summary>
    private sealed record MoveRequest(int Times, PlaceSpot? Spot, TaskCompletionSource<string> Done);

    private MoveRequest? _request;
    private DateTime _lastAwayAt = DateTime.MinValue, _placedUntil = DateTime.MinValue;
    private int _awayTimes;
    private double _backS = double.NaN;
    private string? _backDevice;

    /// <summary>
    /// "Move yourself somewhere else", "you're in my way", "still covering": he's covering something here. This spot
    /// (and the air round it) is kept clear for half an hour, and he moves at once: well clear of it the first time,
    /// much further when told again within two minutes, and off that edge altogether the third time (9 Dec: three
    /// hops of 100 to 200 pixels along the top and he was "still covering"). The new spot becomes his place. When
    /// nowhere is clear he tucks into the edge there. The task says where he went.
    /// </summary>
    public Task<string> MoveAway()
    {
        var now = DateTime.UtcNow;
        _awayTimes = now - _lastAwayAt < TimeSpan.FromMinutes(2) ? _awayTimes + 1 : 1;
        _lastAwayAt = now;
        var (l, t, r, b) = _onScreen;
        if (r > l && b > t)
        {
            var reach = Math.Max(40, R);
            _avoid.Add((new ScreenRect(l - reach, t - reach, r + reach, b + reach), now.AddMinutes(30)));
        }
        _avoid.RemoveAll(a => a.Until < now);
        if (_avoid.Count > 12) _avoid.RemoveAt(0);
        _placedUntil = DateTime.MinValue; // told to move off a place he was put: he goes
        return Ask(new MoveRequest(_awayTimes, null, NewDone()));
    }

    /// <summary>
    /// "Move yourself to the right top side", "stay put", "go back", "find your own spot": he goes there (the clearest
    /// spot within that place), it becomes his place, and he doesn't wander off it on his own for half an hour.
    /// </summary>
    public Task<string> Place(PlaceSpot spot)
    {
        var now = DateTime.UtcNow;
        switch (spot)
        {
            case PlaceSpot.Here:
                _placedUntil = now + IslandPlace.PinFor;
                (_undercover, _coverUntil) = (false, DateTime.MinValue);
                if (double.IsNaN(_settleAt) && _centerX != int.MinValue) SavePosition();
                Log?.Invoke("Island: told to stay put; he stays where he is for half an hour.");
                return Task.FromResult(IslandPlace.Say(spot, false, false));
            case PlaceSpot.Auto:
                (_placedUntil, Smart) = (DateTime.MinValue, true);
                _avoid.Clear();
                (_usedAt, _draggedAt, _lookMs, _votes) = (DateTime.MinValue, DateTime.MinValue, double.NegativeInfinity, 0);
                Log?.Invoke("Island: told to find his own spot; smart again, nothing pinned.");
                return Task.FromResult(IslandPlace.Say(spot, false, false));
            case PlaceSpot.Bottom:
                // "Move yourself down" on a side: lower down that side. On the top edge there's no bottom for him (the taskbar).
                if (!double.IsNaN(_railS) && _railOn is { } on && new IslandRail(on).SpotAt(_railS) is IslandSpot.Left or IslandSpot.Right)
                    return Place(new IslandRail(on).SpotAt(_railS) == IslandSpot.Left ? PlaceSpot.LeftBottom : PlaceSpot.RightBottom);
                return Task.FromResult(IslandPlace.Say(spot, false, false));
        }
        _awayTimes = 0;
        return Ask(new MoveRequest(0, spot, NewDone()));
    }

    private static TaskCompletionSource<string> NewDone() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task<string> Ask(MoveRequest request)
    {
        _request?.Done.TrySetResult("Moving.");
        _request = request;
        (_undercover, _coverUntil, _stayOutUntil) = (false, DateTime.MinValue, DateTime.MinValue);
        (_usedAt, _draggedAt, _lookMs, _votes) = (DateTime.MinValue, DateTime.MinValue, double.NegativeInfinity, 0);
        _seek.Reset();
        return request.Done.Task;
    }

    private int _size = BubbleShape.Radius;
    private readonly ScreenEyes _eyes = new();
    private readonly EdgeInk _ink = new();
    private readonly PointerHeat _heat = new();
    private readonly SeekDetector _seek = new();
    private IReadOnlyList<ScreenRect> _windows = [];
    private bool _undercover, _leftDown;
    private double _cover;                                   // 0 the bubble, 1 the thin line in the edge
    private double _lookMs = double.NegativeInfinity, _passMs, _settledMs = double.NegativeInfinity;
    private double _settleLength = SettleMs;
    private (SpotMove Move, double S) _vote;
    private int _votes;
    private DateTime _stayOutUntil = DateTime.MinValue, _coverUntil = DateTime.MinValue, _draggedAt = DateTime.MinValue, _flashUntil = DateTime.MinValue;
    private double _dpi = 1;
    private readonly List<(int L, int T, int R, int B, string Text)> _chipHits = [];

    /// <summary>His radius right now: the chosen size (smaller when Minimal and idle), scaled for his monitor.</summary>
    private int R => BubbleShape.Scaled(Minimal && _view.State == "ready" ? (int)Math.Round(_size * 0.7) : _size, _dpi);

    /// <summary>The resting bubble's thickness on the top edge, or the old pill's, whichever is bigger (to tell a bubble from a card).</summary>
    private int RestH => Math.Max(CompactH, R);

    /// <summary>"Where are you?": out of hiding at once (undercover or playing hide and seek), with a flash. True when he was hidden.</summary>
    public bool Locate()
    {
        var hidden = _undercover || _hidden || _hiding;
        _hiding = false;
        if (_hidden) EndHide(null, DateTime.UtcNow);
        ComeOut(TimeSpan.FromSeconds(30), flash: true);
        return hidden;
    }

    /// <summary>"Go undercover", "hide again": into the edge for a while, whatever the screen looks like.</summary>
    public void GoUndercover(TimeSpan forHow)
    {
        _undercover = true;
        _coverUntil = DateTime.UtcNow + forHow;
        _stayOutUntil = DateTime.MinValue;
        _usedAt = DateTime.MinValue; // straight in, no calm-down wait
        _seek.Reset();
    }

    /// <summary>"Stay small": out, and not tucked away again for a while.</summary>
    public void StayOut(TimeSpan forHow) => ComeOut(forHow, flash: false);

    private void ComeOut(TimeSpan stay, bool flash)
    {
        _undercover = false;
        _coverUntil = DateTime.MinValue;
        _stayOutUntil = DateTime.UtcNow + stay;
        if (flash) _flashUntil = DateTime.UtcNow.AddSeconds(1.4);
        _seek.Reset();
        _votes = 0;
        _usedAt = DateTime.UtcNow;
    }

    /// <summary>His monitor's scaling (125% → 1.25), read from Windows; his size follows it.</summary>
    private void UpdateScale()
    {
        var (l, t, r, b) = _onScreen;
        var at = r > l ? new POINT { X = (l + r) / 2, Y = (t + b) / 2 } : new POINT { X = _centerX == int.MinValue ? 0 : _centerX, Y = _top + 4 };
        try
        {
            var monitor = MonitorFromPoint(at, 2); // MONITOR_DEFAULTTONEAREST
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0) _dpi = dpi / 96.0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    /// <summary>
    /// Each frame, from where the pointer is: the heat of his clicks near the edges (so the island leaves where he's
    /// working), and, while undercover, whether he's reaching for the island.
    /// </summary>
    private void WatchWork(POINT p, bool moved)
    {
        var ms = _clock.Elapsed.TotalMilliseconds;
        var (l, t, r, b) = _onScreen;
        var onHim = p.X >= l - 4 && p.X < r + 4 && p.Y >= t - 4 && p.Y < b + 4;
        var key = GetAsyncKeyState(VK_LBUTTON);
        var down = (key & 0x8000) != 0;
        if ((down && !_leftDown || (key & 1) != 0 && !down) && !onHim) _heat.Add(p.X, p.Y, ms, PointerHeat.Click);
        _leftDown = down;
        if (moved && !onHim && ms - _passMs >= 100)
        {
            _heat.Add(p.X, p.Y, ms, PointerHeat.Pass);
            _passMs = ms;
        }
        if (!_undercover || _cover < 0.6 || _hidden || _hiding || _monitors.Count == 0) return;
        if (IslandLayout.MonitorOf(new ScreenRect(l, t, Math.Max(l + 1, r), Math.Max(t + 1, b)), _monitors) is not { } on) return;
        var reach = _seek.Step(p.X, p.Y, ms, on.Bounds, new ScreenRect(l, t, r, b));
        if (reach == Reach.None) return;
        ComeOut(TimeSpan.FromSeconds(25), flash: true);
        Reached?.Invoke(reach);
    }

    /// <summary>
    /// A few times a second while he's idle: a look at the edges (about once a second) and a choice. He stays where he
    /// is while it's clear; otherwise he glides along the edge to the clearest spot, back home once home is clear, or
    /// into the edge when nowhere is. Not while he's in use, dragged, guiding, playing hide and seek, or just let go.
    /// </summary>
    private void SmartStep()
    {
        var now = DateTime.UtcNow;
        if (_undercover && _coverUntil != DateTime.MinValue && now >= _coverUntil)
        {
            _coverUntil = DateTime.MinValue;
            if (!Smart || !UndercoverAllowed) _undercover = false; // only smart undercover stays tucked in on its own
        }
        var asked = _request is { } waiting ? waiting : null;
        if (asked is not null && (!Docked || !_shown || _monitors.Count == 0 || _centerX == int.MinValue))
        {
            // He can't glide along an edge he isn't on: said plainly rather than claimed.
            _request = null;
            asked.Done.TrySetResult(!Docked ? "I'm floating, not on the screen's edge (mini_hud.docked is off), so drag me where you want me."
                : "I'm hidden right now, so I can't move. Say \"where are you\" and I'll come out.");
            return;
        }
        if (!(Smart || asked is not null) || !Docked || !_shown || _guide is not null || _pressed || _dragging || _monitors.Count == 0 || _centerX == int.MinValue) return;
        if (_hiding || _hidden || _home is not null) return;
        if (!double.IsNaN(_settleAt) || _popStage != 0 || _popRequest || _glide.Moving) return;
        if (asked is null && (!Idle() || now < _pinnedUntil || now < _placedUntil || _mouseX >= 0 || _volumeDrag || _awake))
        {
            _usedAt = now;
            return;
        }
        if (asked is null && (now - _usedAt < TimeSpan.FromSeconds(4) || now - _draggedAt < TimeSpan.FromSeconds(15))) return;
        if (asked is null && _undercover && now < _coverUntil) return; // told to hide: he stays tucked in
        var ms = _clock.Elapsed.TotalMilliseconds;
        if (asked is null && (ms - _lookMs < 400 || ms - _settledMs < 1200)) return;
        _lookMs = ms;
        var (l, t, r, b) = _onScreen;
        if (IslandLayout.MonitorOf(new ScreenRect(l, t, Math.Max(l + 1, r), Math.Max(t + 1, b)), _monitors) is not { } on) return;
        var radius = R;
        if (_ink.Device != on.Device || double.IsNaN(_ink.ReadAt) || ms - _ink.ReadAt > 1200 || asked is not null)
        {
            if (!_eyes.Look(on, EdgeInk.Depth(radius), _ink))
            {
                if (asked is null) return;
                _ink.Clear(); // couldn't see the screen: he still moves, by the windows and the places he was told about
            }
            (_ink.ReadAt, _ink.Device) = (ms, on.Device);
            _windows = WindowRects?.Invoke() ?? [];
        }
        var rail = new IslandRail(on);
        var here = double.IsNaN(_railS) ? rail.TopS(_centerX) : _railS;
        var scene = new SpotScene(rail, radius, _ink.Percent, _windows, KeepClearAreas(on, radius), _heat, ms, HomeS(rail, on), here, _undercover);
        if (asked is not null)
        {
            _request = null;
            asked.Done.TrySetResult(DoAsked(asked, on, rail, scene, here, radius));
            return;
        }
        var choice = SmartSpot.Choose(scene);
        // Told to stay out ("stay small", just found), or undercover turned off: the best spot he can see, but no line.
        if (choice.Move == SpotMove.Undercover && !_undercover && (!UndercoverAllowed || now < _stayOutUntil))
            choice = Math.Abs(choice.S - here) > 0.5 && choice.Cost <= choice.Here - SmartSpot.Better
                ? choice with { Move = SpotMove.Move }
                : choice with { Move = SpotMove.Stay };
        if (choice.Move == SpotMove.Stay)
        {
            _votes = 0;
            return;
        }
        // The same choice twice in a row (a tooltip or a window passing by doesn't send him off).
        if (_vote.Move == choice.Move && Math.Abs(_vote.S - choice.S) < 60) _votes++;
        else (_vote, _votes) = ((choice.Move, choice.S), 1);
        if (_votes < 2) return;
        _votes = 0;
        if (choice.Move == SpotMove.Undercover != _undercover || Math.Abs(choice.S - here) > 40)
            Log?.Invoke($"Island: {(choice.Move == SpotMove.Undercover ? (_undercover ? "moved his line" : "went undercover") : _undercover ? "came out" : "moved")} " +
                        $"to {Describe(rail, choice.S)} (covered {choice.Here:0.0} where he was, {choice.Cost:0.0} there).");
        _undercover = choice.Move == SpotMove.Undercover;
        _seek.Reset();
        GlideTo(on, here, rail.Clamp(choice.S, 2 * radius));
    }

    /// <summary>A spot on the rail in words, for the log: "the top-right corner", "the top edge at x 1650", "the left side at y 700".</summary>
    private static string Describe(IslandRail rail, double s)
    {
        var p = rail.At(s);
        return rail.SpotAt(s) switch
        {
            IslandSpot.TopLeft => "the top-left corner",
            IslandSpot.TopRight => "the top-right corner",
            IslandSpot.Left => $"the left side at y {p.Y:0}",
            IslandSpot.Right => $"the right side at y {p.Y:0}",
            _ => $"the top edge at x {p.X:0}",
        };
    }

    /// <summary>
    /// A move he was told to make: off this spot (further each time he's told again), or to a place. The log gets where
    /// he was, what was under him, the ink along the edges and where he went, so a bad spot can be traced. Returns what
    /// he says.
    /// </summary>
    private string DoAsked(MoveRequest asked, MonitorInfo on, IslandRail rail, SpotScene scene, double here, int radius)
    {
        var (l, t, r, b) = _onScreen;
        var under = WindowAt?.Invoke((l + r) / 2, (t + b) / 2) ?? "the desktop";
        var inkLine = SmartSpot.InkLine(scene);
        string said;
        double to;
        if (asked.Spot is null)
        {
            var choice = SmartSpot.Away(scene, asked.Times);
            var tuck = choice.Move == SpotMove.Undercover && UndercoverAllowed;
            to = rail.Clamp(choice.S, 2 * radius);
            Log?.Invoke($"Island: told to move (time {asked.Times} in a row; he was over {under}) {(tuck ? "and nowhere is clear: tucked into the edge at" : "to")} {Describe(rail, to)}; " +
                        $"here cost {choice.Here:0.0}, there {choice.Cost:0.0}. Edges: {inkLine}.");
            _undercover = tuck;
            var where = Spoken(rail, to, here);
            said = tuck ? "Nowhere's clear, so I've tucked into the edge out of your way. Reach for the edge there and I'll come out."
                : asked.Times >= 3 ? $"Off that edge altogether: {where}."
                : asked.Times == 2 ? $"Further away, then: {where}."
                : $"Moving {where}. I'll keep off that spot.";
        }
        else if (asked.Spot == PlaceSpot.Back)
        {
            if (double.IsNaN(_backS) || _backDevice != on.Device) return "I haven't moved on this screen yet, so there's nowhere to go back to.";
            to = rail.Clamp(_backS, 2 * radius);
            Log?.Invoke($"Island: told to go back, to {Describe(rail, to)}.");
            _undercover = false;
            _placedUntil = DateTime.UtcNow + IslandPlace.PinFor;
            said = IslandPlace.Say(PlaceSpot.Back, false, false);
        }
        else
        {
            var spot = asked.Spot.Value;
            var pick = IslandPlace.Choose(scene, spot);
            to = rail.Clamp(pick.S, 2 * radius);
            var busy = pick.Cost > SmartSpot.UndercoverAbove;
            Log?.Invoke($"Island: told to go to {IslandPlace.Name(spot)} (he was over {under}): {Describe(rail, to)}{(pick.Shifted ? ", down the side instead of in the corner (a window's buttons or busy ink in it)" : "")}, " +
                        $"cost there {pick.Cost:0.0}. Edges: {inkLine}.");
            _undercover = false;
            _placedUntil = DateTime.UtcNow + IslandPlace.PinFor;
            said = IslandPlace.Say(spot, pick.Shifted, busy);
            if (Math.Abs(to - here) < 0.5 && !pick.Shifted) said = "I'm already there.";
        }
        _seek.Reset();
        if (Math.Abs(to - here) < 0.5)
        {
            if (!_undercover) SavePosition();
            return said;
        }
        (_backS, _backDevice) = (here, on.Device); // "go back" means here, only when he really moved
        GlideTo(on, here, to, save: true);
        return said;
    }

    /// <summary>Where he went, for him to say: "to the top-right corner", "over to the left side", "further right along the top".</summary>
    private static string Spoken(IslandRail rail, double s, double from) => rail.SpotAt(s) switch
    {
        IslandSpot.TopLeft => "to the top-left corner",
        IslandSpot.TopRight => "to the top-right corner",
        IslandSpot.Left => rail.SpotAt(from) == IslandSpot.Left ? (s > from ? "further up the left side" : "further down the left side") : "over to the left side",
        IslandSpot.Right => rail.SpotAt(from) == IslandSpot.Right ? (s > from ? "further down the right side" : "further up the right side") : "over to the right side",
        _ when rail.SpotAt(from) != IslandSpot.Top => "up to the top edge",
        _ => s > from ? "further right along the top" : "further left along the top",
    };

    /// <summary>Nothing to show and nothing going on: the moments he may move or tuck away.</summary>
    private bool Idle() => _view.State == "ready" && _cText is null && _cLines is null && _notchMode != 2 && _done is null && _note is null;

    /// <summary>A visible glide along the edge (round a corner if need be), easing in and out. Only a move he was told to make becomes his home.</summary>
    private void GlideTo(MonitorInfo on, double from, double to, bool save = false)
    {
        if (Math.Abs(to - from) < 0.5) return;
        _railOn = on;
        _settleLength = SmartSpot.GlideMs(to - from);
        (_settleFrom, _settleTo, _settleAt, _settleSaves) = (from, to, _clock.Elapsed.TotalMilliseconds, save);
    }

    /// <summary>Home on this monitor's rail: where he was put (a side, a corner, or the top), else the top centre.</summary>
    private double HomeS(IslandRail rail, MonitorInfo on)
    {
        if (Saved() is { } p && IslandLayout.MonitorOf(new ScreenRect(p.X, p.Y, p.X + 1, p.Y + 1), _monitors)?.Device == on.Device)
        {
            if (rail.SideAt(p.X, p.Y) is { } side) return side;
            if (rail.CornerAt(p.X, p.Y) is { } corner) return corner;
            return rail.TopS(p.X);
        }
        return rail.TopS(IslandLayout.Home(on, Saved(), _monitors, Docked).CenterX);
    }

    /// <summary>The window in front's minimize, maximize and close buttons, when its title bar runs along his monitor's top.</summary>
    private List<ScreenRect> KeepClearAreas(MonitorInfo on, int radius)
    {
        _avoid.RemoveAll(a => a.Until < DateTime.UtcNow);
        var list = _avoid.Select(a => a.Area).ToList(); // where he was told he covers something
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || !GetWindowRect(fg, out var w)) return list;
        var reserve = (int)Math.Max(150 * _dpi, 3 * GetSystemMetrics(SmCxSize) + 24);
        if (SmartSpot.CaptionButtons(new ScreenRect(w.Left, w.Top, w.Right, w.Bottom), on.Bounds, reserve, EdgeInk.Depth(radius)) is { } buttons)
            list.Add(buttons);
        return list;
    }

    /// <summary>How tucked in he should be: all the way while undercover and idle (after a calm moment), out while he works.</summary>
    private double CoverTarget(DateTime now) =>
        _undercover && Idle() && !_pressed && !_dragging && _guide is null && (now - _usedAt > TimeSpan.FromSeconds(3) || now < _coverUntil) ? 1 : 0;

    /// <summary>Eases the tuck in (quick) and out (quicker), a little each frame.</summary>
    private void StepCover(DateTime now)
    {
        var target = CoverTarget(now);
        _cover += (target - _cover) * (target > _cover ? 0.22 : 0.32);
        if (Math.Abs(target - _cover) < 0.01) _cover = target;
    }

    /// <summary>
    /// The resting bubble's frame, tucked in by <see cref="_cover"/>: on an edge it thins to a short line, in a corner it
    /// shrinks to a small quarter circle. Nothing pops: the shape shrinks into the edge and grows back out of it.
    /// </summary>
    private (int W, int H) Tucked(IslandSpot spot, int w, int h)
    {
        if (_cover <= 0.001) return (w, h);
        var radius = R;
        var len = Math.Max(24, (int)Math.Round(radius * 1.1));
        var thin = Math.Max(4, (int)Math.Round(radius * 0.12));
        static int Lerp(int a, int b, double t) => (int)Math.Round(a + (b - a) * t);
        if (BubbleShape.IsCorner(spot))
        {
            var size = Lerp(w, Math.Max(10, (int)Math.Round(radius * 0.35)), _cover);
            return (size, size);
        }
        return BubbleShape.IsSide(spot) ? (Lerp(w, thin, _cover), Lerp(h, len, _cover)) : (Lerp(w, len, _cover), Lerp(h, thin, _cover));
    }

    /// <summary>The chip under a click on his card, if any (in the window's own pixels).</summary>
    private string? ChipAt(int x, int y)
    {
        foreach (var (l, t, r, b, text) in _chipHits)
            if (x >= l && x < r && y >= t - 3 && y < b + 3) return text;
        return null;
    }

    /// <summary>Calm: idle, still, nothing animating. The frame timer slows down then (less CPU while he just sits there).</summary>
    private bool Calm(DateTime now) =>
        _view.State == "ready" && Idle() && _glow == 0 && !_musicPlaying && _notchMode == 0 && !_pressed && !_dragging
        && (_ghost == 1 || _ghost == GhostAlpha) && (_cover == 0 || _cover == 1) && now >= _flashUntil && _mouseX < 0
        && Math.Abs(_w - Math.Round(_w)) < 0.01 && Math.Abs(_h - Math.Round(_h)) < 0.01;

    /// <summary>The frame interval for this moment: smooth while moving, calmer at rest, slowest tucked away.</summary>
    private uint FrameMsNow(DateTime now) =>
        !double.IsNaN(_settleAt) || _dragging ? 16u : !Calm(now) ? 33u : _cover >= 1 ? 100u : 66u;
}
