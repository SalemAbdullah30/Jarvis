using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Jarvis.Core.Desktop;
using Jarvis.Core.Hud;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>
/// What the island shows. Text null = nothing to say (it shrinks to just the eyes).
/// Tone colors the edge: guide (blue), instant (green, no model), thinking (purple), warn (amber), done (green).
/// Small is a dim line under the text (what was heard, or what a command means). Lines is a numbered list.
/// Chips are short hints or facts along the bottom.
/// </summary>
internal sealed record IslandView(string State, string? Text, bool Dim = false, bool Alert = false, string? Label = null,
    string? Tone = null, string? Small = null, IReadOnlyList<string>? Lines = null, IReadOnlyList<string>? Chips = null, bool Plain = false);

/// <summary>
/// The mini HUD: a small dark pill at the top of the main screen with two dot eyes. The eyes look
/// around while idle, bounce with your voice while listening, glance side to side while thinking
/// and pulse with JARVIS's voice while he speaks. It widens to show your words as you say them,
/// then his answer, and shrinks back to just the eyes. Never takes focus; hidden during games and
/// full-screen video. Click = talk/stop, double-click = HUD, drag to move, right-click = hide.
/// </summary>
internal sealed partial class Island : IDisposable
{
    private const int MaxW = 680, MaxH = 240, MaxLines = 6;
    private const int CanvasH = MaxW; // the bitmap: tall enough for the pill standing on a side (MaxH is a card's limit)
    private const int CompactW = 104, CompactH = 34, MinWideW = 300, MaxWideW = 640, WideH = 98;
    private static readonly UIntPtr FrameTimer = 9;

    private readonly WndProc _proc;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _memDc;
    private readonly IntPtr _bitmap;
    private readonly IntPtr _bits;
    private readonly IntPtr _font;
    private readonly IntPtr _labelFont;
    private string? _measured;
    private int _measuredWidth;
    private readonly string _positionFile;
    private readonly Func<float> _micLevel, _voiceLevel;
    private readonly Action _talk, _hud;
    private readonly byte[] _shape = new byte[MaxW * CanvasH];
    private bool _settleSaves = true; // a settle he was let go into is his new place; a trip to a hiding place isn't

    // Ghost: idle, with the pointer near him, he fades to almost nothing and clicks go through him to what's under him.
    // Resting the pointer on him for a moment wakes him (solid and clickable again).
    private double _ghost = 1;                      // how solid he's drawn, 0 to 1
    private bool _awake;                            // the pointer rested on him: solid while it stays close
    private DateTime _dwellSince = DateTime.MinValue;
    private (int X, int Y) _dwellAt;
    private (int L, int T, int R, int B) _onScreen; // where the last frame went, in screen pixels
    private const double GhostAlpha = 0.12;
    private static readonly TimeSpan WakeAfter = TimeSpan.FromMilliseconds(450);

    // Hide and seek: once in a while he hides, and pops out sassy when he's hunted for.
    private readonly Random _seekRandom = new();
    private DateTime _nextHide = DateTime.UtcNow + HideAndSeek.NextGame(new Random());
    private bool _hiding;               // fading out at home, about to slip away
    private bool _hidden;               // in his hiding place, invisible
    private DateTime _hiddenAt, _goHomeAt = DateTime.MaxValue, _pointerMovedAt = DateTime.MinValue, _showOffUntil = DateTime.MinValue;
    private (int CenterX, int Top, double RailS, MonitorInfo? On)? _home;
    private readonly PointerTrail _trail = new();
    private (int X, int Y) _lastPointer;

    /// <summary>
    /// Stays the small dot while he listens, thinks and talks, and shows it by colour (7 Dec: growing into a card and
    /// back on every turn was too jumpy). False: the words show in a card as before.
    /// </summary>
    public bool Compact { get; set; } = true;

    // The dot's colour fill for what he's doing (green listening, violet thinking, bright talking, red failed).
    private (byte R, byte G, byte B) _glowColor = (127, 219, 255);
    private double _glow;

    /// <summary>Allowed to play hide and seek (sassy, not muted or quiet, not gaming). Set by JARVIS.</summary>
    public bool Playful { get; set; }

    /// <summary>The game ended and he's popped out: JARVIS says the line (he stays the small dot while he does).</summary>
    public Action<SeekEnd>? Found { get; set; }

    /// <summary>He's hiding right now (so a call for him brings him straight back).</summary>
    public bool Hiding => _hiding || _hidden;
    private readonly float[] _bars = new float[5];
    private readonly Random _random = new();
    private IslandView _view = new("ready", null);
    private string? _note;
    private bool _wanted = true, _shown;
    private double _w = CompactW, _h = CompactH;
    private int _frameW = CompactW, _frameH = CompactH; // the size last put on screen, for click hit-testing
    private int _centerX = int.MinValue, _top;
    private long _frame;
    private double _lookX, _lookY, _targetX, _targetY, _blink = 1, _scale = 1, _level;
    private DateTime _nextGlance = DateTime.UtcNow, _nextBlink = DateTime.UtcNow.AddSeconds(3), _blinkStart = DateTime.MinValue;
    private bool _pressed, _dragging;
    // Guide mode: the island moves next to the thing to click, shows the step, and a tap does it.
    private (string Label, string Caption, IReadOnlyList<string> Chips)? _guide;
    private (string Text, DateTime Until)? _done;
    private bool _follow = true;
    private string? _homeDevice, _pendingDevice;
    private DateTime _pendingSince;
    private (int X, int Y)? _saved;
    private bool _savedRead;
    // What this frame shows (worked out in Animate, drawn in Render).
    private string? _cLabel, _cText, _cSmall, _cTone;
    private IReadOnlyList<string>? _cLines, _cChips;
    private readonly Dictionary<string, int> _widths = [];
    private ScreenRect? _guideTarget;
    private int _guideCenterX, _guideTop;
    private Action? _guideTap, _guideClose;
    private double _drawX = double.NaN, _drawTop = double.NaN;
    private DateTime _lookAt;
    private readonly IslandGlide _glide = new();
    // He is stuck to one screen edge. A move tucks him into the edge he's on (out of sight), then he pops out of the new spot's edge.
    private IslandEdge _edge = IslandEdge.Top, _stuckEdge = IslandEdge.Top, _popEdge = IslandEdge.Top;
    private bool _popRequest;
    private int _popStage; // 0 settled or flying, 1 tucking away, 2 popping out
    private (double X, double Top) _popGoal;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _aimX = double.NaN, _aimTop = double.NaN;
    private uint _frameMs = 33;
    private IReadOnlyList<MonitorInfo> _monitors = [];
    private POINT _pressAt;
    private int _pressCenterX, _pressTop;
    // Docked, he runs on a rail round his monitor's top corners and down its sides (IslandRail): dragged toward another
    // monitor he bends round the corner and slides down the side of his own, never across.
    private double _railS = double.NaN;  // his spot on the rail while he's off the straight top edge; NaN = on the top edge as usual
    private MonitorInfo? _railOn;        // the monitor whose rail he's on (or being dragged along)
    private double _dragS;               // the drag's spot on the rail
    private POINT _dragLast;
    private double _settleFrom, _settleTo, _settleAt = double.NaN; // easing straight after he's let go in a corner
    private bool _railChecked;
    private const double SettleMs = 220;

    public Island(string positionFile, Func<float> micLevel, Func<float> voiceLevel, Action talk, Action hud)
    {
        _positionFile = positionFile;
        _micLevel = micLevel;
        _voiceLevel = voiceLevel;
        _talk = talk;
        _hud = hud;
        _proc = Proc;
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), style = CS_DBLCLKS,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = instance, lpszClassName = "JarvisIsland",
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, "JarvisIsland", "JARVIS",
            WS_POPUP, 0, 0, CompactW, CompactH, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);

        SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE); // never in Salem's screenshots or recordings
        var screen = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screen);
        ReleaseDC(IntPtr.Zero, screen);
        var info = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = MaxW, biHeight = -CanvasH, // top-down
            biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        _bitmap = CreateDIBSection(_memDc, ref info, DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
        SelectObject(_memDc, _bitmap);
        _font = CreateFontW(-15, 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
        _labelFont = CreateFontW(-11, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
        SelectObject(_memDc, _font);
        SetBkMode(_memDc, TRANSPARENT);
    }

    public bool Wanted { get => _wanted; set { _wanted = value; } }

    /// <summary>Move to the monitor he's working on (keeping the spot he dragged it to on each screen).</summary>
    public bool FollowActiveMonitor { get => _follow; set => _follow = value; }

    /// <summary>The windows he must not cover (set by the app). Null means he doesn't look at what's behind him.</summary>
    public Func<IReadOnlyList<ScreenRect>>? WindowRects { get; set; }

    /// <summary>A short "done" moment (a check mark, green) as the island glides back home.</summary>
    public void Finished(string text) => _done = (text, DateTime.UtcNow.AddSeconds(1.6));

    public void Update(IslandView view) => _view = view;

    /// <summary>Guide mode: move beside the target (never over it), show the step, look at it.</summary>
    public void Guide(string label, string caption, IReadOnlyList<string> chips, ScreenRect target, IReadOnlyList<MonitorInfo> monitors, Action tap, Action close)
    {
        _guide = (label, caption, chips);
        _done = null;
        _guideTap = tap;
        _guideClose = close;
        _guideMonitors = monitors;
        _monitors = monitors;
        GuideTarget(target);
        if (!_shown && _wanted)
        {
            _shown = true;
            if (_centerX == int.MinValue) (_centerX, _top) = Position(monitors);
            ShowWindow(_hwnd, SW_SHOWNA);
            SetTimer(_hwnd, FrameTimer, _frameMs, IntPtr.Zero);
        }
    }

    private IReadOnlyList<MonitorInfo> _guideMonitors = [];

    public void GuideTarget(ScreenRect target)
    {
        _guideTarget = target;
        var monitor = _guideMonitors.FirstOrDefault(m => target.Left + target.Width / 2 >= m.Bounds.Left && target.Left + target.Width / 2 < m.Bounds.Right
                                                         && target.Top + target.Height / 2 >= m.Bounds.Top && target.Top + target.Height / 2 < m.Bounds.Bottom)
                      ?? _guideMonitors.FirstOrDefault();
        var area = monitor?.Work ?? new ScreenRect(target.Left - 400, target.Top - 300, target.Right + 400, target.Bottom + 300);
        // Beside the window he's working in when there's room, so it never covers what he's doing.
        ScreenRect? window = null;
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != _hwnd && GetWindowRect(fg, out var wr) && wr.Right - wr.Left > 0)
            window = new ScreenRect(wr.Left, wr.Top, wr.Right, wr.Bottom);
        (_guideCenterX, _guideTop) = Jarvis.Core.Hud.IslandLayout.GuideSpot(target, window, area, MaxWideW, WideH + 26);
    }

    public void EndGuide()
    {
        _guide = null;
        _guideTarget = null;
        _guideTap = _guideClose = null;
    }

    /// <summary>Where the island is drawn right now (screen pixels), for the arrow to start from. Null when hidden.</summary>
    public ScreenRect? GuideRect =>
        !_shown || double.IsNaN(_drawX) || _glide.Crossing ? null
        : new ScreenRect((int)(_drawX - _w / 2), (int)_drawTop, (int)(_drawX + _w / 2), (int)(_drawTop + _h));

    /// <summary>The current guide step (or null).</summary>
    public void Note(string? note) => _note = note;

    /// <summary>Shows or hides it: hidden if the owner hid it, while gaming, or when something is full screen.</summary>
    public void Refresh(bool gaming, IReadOnlyList<MonitorInfo> monitors)
    {
        _monitors = monitors;
        UpdateScale();
        var show = _wanted && !gaming && monitors.Count > 0 && !FullScreenInFront(monitors);
        if (show && _follow) FollowMonitor(monitors);
        if (show == _shown) return;
        _shown = show;
        if (show)
        {
            if (_centerX == int.MinValue) (_centerX, _top) = Position(monitors);
            Render();
            ShowWindow(_hwnd, SW_SHOWNA);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE);
            SetTimer(_hwnd, FrameTimer, _frameMs, IntPtr.Zero);
        }
        else
        {
            KillTimer(_hwnd, FrameTimer);
            ShowWindow(_hwnd, SW_HIDE);
        }
    }

    /// <summary>
    /// Looks at the windows on his screen about once a second, on every monitor. When he's over the window being worked
    /// in, he slides to the right along his edge until he's clear (or to the right end, short of a maximized window's
    /// close buttons), and slides back home once home has stayed clear for a few looks. Always a visible slide, never a
    /// vanish-and-reappear.
    /// </summary>
    private void KeepClear(IReadOnlyList<MonitorInfo> monitors)
    {
        if (Smart || WindowRects is null || _guide is not null || _pressed || _dragging || _centerX == int.MinValue) return; // smart: SmartStep chooses
        if (!double.IsNaN(_railS) || !double.IsNaN(_settleAt)) return; // put on a side by hand: he stays there
        if (_popStage != 0 || _popRequest) return;                       // still arriving from another monitor
        var now = DateTime.UtcNow;
        // Never move while you're using him: opened, held open, or under the pointer. Then a few seconds' calm,
        // so closing him doesn't send him straight off somewhere else.
        if (_notchMode == 2 || now < _pinnedUntil || _mouseX >= 0 || _volumeDrag) _usedAt = now;
        if (now - _usedAt < TimeSpan.FromSeconds(4)) return;
        if (_hiding || _hidden || _home is not null) return; // playing hide and seek
        if (now < _lookAt) return;
        _lookAt = now.AddMilliseconds(1000);
        // Judged at his resting size (the pill), so growing to show something never makes him move.
        var (rw, rh) = RestingSize();
        var here = new ScreenRect(_centerX - rw / 2, _top, _centerX + rw / 2, _top + rh);
        if (IslandLayout.MonitorOf(here, monitors) is not { } on) return;
        var home = IslandLayout.Home(on, Saved(), monitors, Docked);
        // Docked he stays on the straight part of the top edge (past it he'd bend round the corner).
        var rightmost = Docked ? on.Work.Right - (int)IslandRail.Radius - rw / 2 : on.Work.Right - rw / 2 - 6;
        var captions = Math.Max(150, 3 * GetSystemMetrics(SmCxSize) + 24);
        if (IslandLayout.AsideX(on.Work, WindowRects(), rw, rh, _top, _centerX, home.CenterX, rightmost, captions) is not { } x) { _homeVotes = 0; return; }
        // Back home only once it has stayed clear for a few looks: a window passing by doesn't bounce him.
        if (x < _centerX && ++_homeVotes < 3) return;
        _homeVotes = 0;
        _centerX = x;
        _slideRequest = true;
    }

    private const int SmCxSize = 30; // the width of a window's caption button
    private bool _slideRequest;      // the next move is a slide along the edge (KeepClear), not a glide
    private bool _dodgeRequest;      // the next move is one quick smooth glide (home from a hiding place)

    private DateTime _usedAt = DateTime.MinValue;
    private int _homeVotes;

    /// <summary>His size when nothing is open: the pill when it shows something, else the small core.</summary>
    private (int W, int H) RestingSize() => _notchMode == 1 ? (PillWidth(), CompactH) : BubbleShape.Resting(IslandSpot.Top, R);

    /// <summary>The work area of the monitor an island of this size at this spot is on, if any.</summary>
    private ScreenRect? WorkAround(double x, double top, int w, int h) =>
        IslandLayout.MonitorOf(new ScreenRect((int)Math.Round(x - w / 2.0), (int)Math.Round(top), (int)Math.Round(x + w / 2.0), (int)Math.Round(top) + h), _monitors) is { } on
            ? on.Work
            : null;

    /// <summary>
    /// Moves home to the monitor with the window in front, once it has been there for a moment (so a quick
    /// glance at the other screen doesn't make it jump). Not while guiding or being dragged.
    /// </summary>
    private void FollowMonitor(IReadOnlyList<MonitorInfo> monitors)
    {
        if (_guide is not null || _pressed || monitors.Count < 2) return;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || !GetWindowRect(fg, out var r)) return;
        var cls = new System.Text.StringBuilder(64);
        GetClassNameW(fg, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return;
        if (Jarvis.Core.Hud.IslandLayout.MonitorOf(new ScreenRect(r.Left, r.Top, r.Right, r.Bottom), monitors) is not { } on) return;
        if (_centerX == int.MinValue) (_centerX, _top) = Position(monitors);
        _homeDevice ??= Jarvis.Core.Hud.IslandLayout.MonitorOf(new ScreenRect(_centerX, _top + 10, _centerX + 1, _top + 11), monitors)?.Device;
        if (on.Device == _homeDevice) { _pendingDevice = null; return; }
        var now = DateTime.UtcNow;
        if (_pendingDevice != on.Device) { _pendingDevice = on.Device; _pendingSince = now; return; }
        if (now - _pendingSince < TimeSpan.FromSeconds(1.5)) return;
        ExitRail();
        (_centerX, _top) = Jarvis.Core.Hud.IslandLayout.Home(on, Saved(), monitors, Docked);
        (_edge, _popRequest) = (IslandEdge.Top, true);
        _homeDevice = on.Device;
        _pendingDevice = null;
    }

    private (int X, int Y)? Saved()
    {
        if (_savedRead) return _saved;
        _savedRead = true;
        try
        {
            if (File.Exists(_positionFile) && JsonSerializer.Deserialize<int[]>(File.ReadAllText(_positionFile)) is [var x, var y]) _saved = (x, y);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
        }
        return _saved;
    }

    private bool FullScreenInFront(IReadOnlyList<MonitorInfo> monitors)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd) return false;
        var cls = new System.Text.StringBuilder(64);
        GetClassNameW(fg, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        GetWindowRect(fg, out var r);
        return monitors.Any(m => r.Left <= m.Bounds.Left && r.Top <= m.Bounds.Top && r.Right >= m.Bounds.Right && r.Bottom >= m.Bounds.Bottom);
    }

    private (int CenterX, int Top) Position(IReadOnlyList<MonitorInfo> monitors)
    {
        try
        {
            if (File.Exists(_positionFile) && JsonSerializer.Deserialize<int[]>(File.ReadAllText(_positionFile)) is [var x, var y]
                && monitors.Any(m => x >= m.Bounds.Left && x < m.Bounds.Right && y >= m.Bounds.Top - 10 && y < m.Bounds.Bottom - 40))
                return (x, y);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
        }
        var work = (monitors.FirstOrDefault(m => m.Primary) ?? monitors[0]).Work;
        return ((work.Left + work.Right) / 2, work.Top + 6);
    }

    private const uint WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HitClient = (IntPtr)1, HitTransparent = (IntPtr)(-1);

    /// <summary>
    /// Whether a click at this screen point belongs to the island (true) or should reach the window beneath it (false).
    /// The window is a full rectangle, so without this its glow and the empty space around a card block the app behind it.
    /// </summary>
    private bool ClickableAt(IntPtr lParam)
    {
        if (!GetWindowRect(_hwnd, out var r)) return true;
        var x = (short)((long)lParam & 0xFFFF) - r.Left;
        var y = (short)(((long)lParam >> 16) & 0xFFFF) - r.Top;
        if (x < 0 || y < 0 || x >= _frameW || y >= _frameH) return false;
        if (_hidden || _ghost < 0.6 || _cover > 0.4) return false; // faded or tucked away: clicks go to what's under him
        if (_shape[y * MaxW + x] < 128) return false; // outside the pill
        // A card's body is read, not clicked: only the orb and label at the top, and the chips at the bottom, take clicks.
        var card = _notchMode == 0 && _frameH > RestH + 8 && _frameW > 2 * R + 8; // the bubble on a side is tall, not a card
        if (!card || y < TextTop) return true;
        return _cChips is not null && y >= _frameH - ChipsH - 2;
    }

    private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (NotchInput(hwnd, msg, wParam, lParam)) return IntPtr.Zero;
        switch (msg)
        {
            case WM_NCHITTEST:
                return ClickableAt(lParam) ? HitClient : HitTransparent;
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;
            case WM_LBUTTONDOWN:
                GetCursorPos(out _pressAt);
                (_pressCenterX, _pressTop) = (_centerX, _top);
                _dragLast = _pressAt;
                _settleAt = double.NaN;
                if (Docked) StartRailDrag();
                _pressed = true;
                _dragging = false;
                SetCapture(hwnd);
                return IntPtr.Zero;
            case WM_MOUSEMOVE when _pressed:
                GetCursorPos(out var now);
                if (!_dragging && Math.Abs(now.X - _pressAt.X) + Math.Abs(now.Y - _pressAt.Y) > 5) _dragging = true;
                if (_dragging && _guide is null)
                {
                    if (Docked && _railOn is { } railOn)
                    {
                        // Docked: he runs along his monitor's rail with the drag. Pushed toward another monitor he bends
                        // round the corner and slides down the side; he never crosses.
                        var rail = new IslandRail(railOn);
                        var len = (int)Math.Round(_w);
                        _dragS = rail.Clamp(rail.Push(_dragS, now.X - _dragLast.X, now.Y - _dragLast.Y), len);
                        _dragLast = now;
                        PlaceOnRail(rail, _dragS, len);
                    }
                    else if (_edge is IslandEdge.Left or IslandEdge.Right)
                    {
                        // Slides along its side, and stays on that monitor.
                        _top = _pressTop + now.Y - _pressAt.Y;
                        if (WorkAround(_centerX, _top, (int)_w, (int)_h) is { } side)
                            _top = Math.Clamp(_top, side.Top + 6, side.Bottom - (int)_h - 6);
                    }
                    else
                    {
                        _centerX = _pressCenterX + now.X - _pressAt.X;
                        if (!Docked) _top = _pressTop + now.Y - _pressAt.Y; // docked: it slides along the top edge, never off it
                    }
                    _drawX = _centerX;
                    _drawTop = _top;
                    Render();
                }
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                var wasDrag = _dragging;
                _pressed = _dragging = false;
                ReleaseCapture();
                if (wasDrag && _guide is null && !SettleOnRail()) SavePosition();
                else if (!wasDrag)
                {
                    var (fx, fy) = FlatPoint((short)((long)lParam & 0xFFFF), (short)(((long)lParam >> 16) & 0xFFFF));
                    if (ChipAt(fx, fy) is { } chip && ChipClicked is { } chipClicked) chipClicked(chip);
                    else if (!NotchClick(fx, fy) && !NotchTap()) (_guideTap ?? _talk)();
                }
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
                if (_dragging && _guide is null) SettleOnRail();
                _pressed = _dragging = false;
                return IntPtr.Zero;
            case WM_LBUTTONDBLCLK:
                _hud();
                return IntPtr.Zero;
            case WM_RBUTTONUP_ISLAND when _guideClose is not null:
                _guideClose();
                return IntPtr.Zero;
            case WM_RBUTTONUP_ISLAND:
                _wanted = false;
                _shown = false;
                KillTimer(hwnd, FrameTimer);
                ShowWindow(hwnd, SW_HIDE);
                return IntPtr.Zero;
            case WM_TIMER when wParam == (IntPtr)FrameTimer:
                try
                {
                    Render();
                }
                catch (Exception)
                {
                    // a drawing hiccup must never take JARVIS down; the next frame tries again
                }
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void SavePosition()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_positionFile)!);
            File.WriteAllText(_positionFile, JsonSerializer.Serialize(new[] { _centerX, _top }));
            (_saved, _savedRead, _homeDevice) = ((_centerX, _top), true, null);
            _draggedAt = DateTime.UtcNow; // where he was put: he stays a while before he minds what's under him
        }
        catch (IOException)
        {
        }
    }

    // ------------------------------------------------------------ animation

    private void Animate(out (byte R, byte G, byte B) accent, out string? text, out bool dim)
    {
        _frame++;
        var now = DateTime.UtcNow;
        var state = _view.State;
        if (_done is { } dn && now >= dn.Until) _done = null;
        if (_guide is { } g && state is "ready" or "speaking")
            (_cLabel, _cText, _cSmall, _cLines, _cChips, _cTone) = (g.Label, g.Caption, null, null, g.Chips, "guide");
        else if (_done is { } d && state == "ready")
            (_cLabel, _cText, _cSmall, _cLines, _cChips, _cTone) = ("Done", "✓  " + d.Text, null, null, null, "done");
        else if (_note is not null && state == "ready")
            (_cLabel, _cText, _cSmall, _cLines, _cChips, _cTone) = ("Guide", _note, null, null, null, "guide");
        else
            (_cLabel, _cText, _cSmall, _cLines, _cChips, _cTone) = (_view.Label, _view.Text, _view.Small,
                _view.Lines is { Count: > 0 } l ? l.Take(MaxLines).ToList() : null, _view.Chips is { Count: > 0 } c ? c : null, _view.Tone);
        text = _cText;
        dim = _view.Dim && _guide is null && _done is null && _note is null;
        var wide = text is not null || _cLines is not null || !Compact && state is "listening" or "thinking";
        // Resting he's the corner bubble: a half circle on the top edge (turned for a side or a corner when drawn).
        var (tw, th) = wide ? (WideWidth(), WideHeight()) : BubbleShape.Resting(IslandSpot.Top, R);
        var notch = Notch(now);
        // Idle, with nothing playing: the pill shows Bluetooth and Wi-Fi (unless Minimal, which keeps it just the eyes).
        var linkLine = state == "ready" && !Minimal && notch is not null && notch.Media is not { Playing: true } && notch.Live is null
            ? notch.Links?.PillText : null;
        // Resting he's the small bubble, whatever is playing (7 Dec: the Wi-Fi and music pill made him a wide bar, not
        // the dot): music shows as moving bars inside it. Only something urgent (a memo being recorded) widens him.
        _notchMode = notch is null ? 0 : NotchOpen(now, state) ? 2 : wide ? 0 : state == "ready" && notch.LiveUrgent && notch.Live is not null ? 1 : 0;
        _musicPlaying = notch?.Media is { Playing: true };
        // A memo being recorded comes first, then the song's line, then a timer, stopwatch or "awake", then the connections.
        _pillLine = _notchMode == 1 ? (notch!.LiveUrgent ? notch.Live : null) ?? LyricLine(notch!, now) ?? notch.Live ?? linkLine : null;
        _pillIsLink = _pillLine is not null && _pillLine == linkLine;
        if (_notchMode == 2) (tw, th) = (NotchLayout.Width, NotchLayout.Height);
        else if (_notchMode == 1) (tw, th) = (PillWidth(), CompactH);
        _tint = _notchMode != 0 && notch?.AlbumColor is { } albumColor ? albumColor : null;
        _w += (tw - _w) * 0.38;
        _h += (th - _h) * 0.38;
        if (Math.Abs(tw - _w) < 0.6) _w = tw;
        if (Math.Abs(th - _h) < 0.6) _h = th;

        accent = _view.Alert && _guide is null && _done is null ? Ice.Coral
            : Tone(_cTone) ?? state switch
            {
                "listening" => Ice.Mint,
                "thinking" => Ice.Violet,
                "speaking" => Ice.White,
                "paused" => Ice.Muted,
                _ => Ice.Cyan,
            };

        // A sleep card breathes slowly; a wake card pulses brighter, so an update reads as going down and coming back.
        if (_cTone == "sleep") accent = Scale(accent, 0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(_frame * 0.05)));
        else if (_cTone == "wake") accent = Scale(accent, 0.7 + 0.3 * (0.5 + 0.5 * Math.Sin(_frame * 0.3)));

        var mic = Math.Clamp(_micLevel() * 14, 0, 1);
        var voice = Math.Clamp(_voiceLevel(), 0, 1);
        var level = state == "listening" ? mic : state == "speaking" ? voice : 0;
        _level += (level - _level) * (level > _level ? 0.6 : 0.25);

        // The dot says what he's doing by its colour: filled green while he listens (brighter as you speak), violet
        // breathing while he thinks, bright with his voice while he talks, red for a moment when something failed.
        var glowTarget = wide ? 0 : _view.Alert ? 0.55 : state switch
        {
            "listening" => 0.55 + 0.35 * _level,
            "thinking" => 0.35 + 0.15 * Math.Sin(_frame * 0.2),
            "speaking" => 0.2 + 0.45 * _level,
            _ => 0.0,
        };
        if (glowTarget > 0) _glowColor = _view.Alert ? Ice.Coral : state switch { "listening" => Ice.Mint, "thinking" => Ice.Violet, _ => Ice.White };
        else if (now < _flashUntil && !wide)
        {
            // Just found: a soft ice-blue pulse, so the eye lands on him.
            glowTarget = 0.35 + 0.3 * Math.Sin((_flashUntil - now).TotalMilliseconds / 1400.0 * Math.PI * 3);
            _glowColor = Ice.Cyan;
        }
        _glow += (glowTarget - _glow) * 0.3;
        if (_glow < 0.005) _glow = 0;

        double blinkTarget = 1;
        switch (state)
        {
            case "listening":
                _targetX = 0; _targetY = -0.15;
                break;
            case "thinking":
                _targetX = Math.Sin(_frame * 0.16) * 0.9; _targetY = -0.4;
                blinkTarget = 0.7;
                break;
            case "speaking":
                _targetX = Math.Sin(_frame * 0.05) * 0.2; _targetY = 0;
                break;
            case "paused":
                _targetX = 0; _targetY = 0.4;
                blinkTarget = 0.25;
                break;
            default:
                if (now >= _nextGlance)
                {
                    _targetX = (_random.NextDouble() * 2 - 1) * 0.8;
                    _targetY = (_random.NextDouble() * 2 - 1) * 0.35;
                    if (_random.Next(3) == 0) _targetX = _targetY = 0;
                    _nextGlance = now.AddSeconds(1.5 + _random.NextDouble() * 3);
                }
                break;
        }
        if (_guideTarget is { } gt && !double.IsNaN(_drawX))
        {
            _targetX = Math.Clamp(((gt.Left + gt.Right) / 2.0 - _drawX) / 260, -1, 1);
            _targetY = Math.Clamp(((gt.Top + gt.Bottom) / 2.0 - (_drawTop + 20)) / 160, -1, 1);
        }
        var follow = state == "thinking" ? 0.5 : 0.18;
        _lookX += (_targetX - _lookX) * follow;
        _lookY += (_targetY - _lookY) * follow;

        if (now >= _nextBlink && state != "paused")
        {
            _blinkStart = now;
            _nextBlink = now.AddSeconds(2.5 + _random.NextDouble() * 4);
        }
        var sinceBlink = (now - _blinkStart).TotalMilliseconds;
        var blinkShape = sinceBlink < 160 ? Math.Abs(sinceBlink - 80) / 80.0 : 1;
        _blink += (blinkTarget - _blink) * 0.25;
        _scale = 1 + (state == "listening" ? 0.12 : 0) + _level * 0.45;
        _blinkNow = Math.Max(0.08, _blink * blinkShape);

        for (var i = 0; i < _bars.Length - 1; i++) _bars[i] = _bars[i + 1];
        _bars[^1] = (float)(state == "listening" ? mic : state == "speaking" ? voice : 0);
    }

    private double _blinkNow = 1;
    private bool _musicPlaying;

    /// <summary>The edge color for a tone; null = the state's own color.</summary>
    private static (byte R, byte G, byte B)? Tone(string? tone) => tone switch
    {
        "guide" => ((byte)127, (byte)190, (byte)255),
        "instant" => Ice.Mint,
        "thinking" => Ice.Violet,
        "warn" => Ice.Amber,
        "done" => Ice.Mint,
        "sleep" => ((byte)110, (byte)130, (byte)255),
        "wake" => ((byte)120, (byte)255, (byte)230),
        _ => null,
    };

    private static (byte R, byte G, byte B) Scale((byte R, byte G, byte B) c, double f) =>
        ((byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255));

    private bool Toned => _cTone is "guide" or "instant" or "thinking" or "warn" or "done" or "sleep" or "wake" || _view.Alert;

    // Rows: label at 34, text from 52 (two lines, 40 px), then the small line, the list rows, and the chips.
    private const int TextTop = 40, TextH = 40, RowH = 20, SmallH = 18, ChipsH = 26;
    // A card: the core on the left, the label and the words beside it.
    private const int CoreLeft = 38, TextLeft = 70, LabelTop = 20;

    /// <summary>A label with a little air between its letters ("LISTENING" → "L I S T E N I N G" at hair spacing).</summary>
    private static string Spaced(string label) => string.Join("\u200A", label.ToCharArray());

    private int BodyHeight => _cLines is { } lines ? lines.Count * RowH + 4 : TextH;

    private int WideHeight() =>
        Math.Min(MaxH, TextTop + BodyHeight + (_cSmall is not null ? SmallH : 0) + (_cChips is not null ? ChipsH : 0) + 6);

    private int WideWidth()
    {
        var w = WidthFor(_cText);
        if (_cLines is { } lines) w = Math.Max(w, lines.Max(l => Measure(l, _font)) + TextLeft + 50);
        if (_cSmall is { } small) w = Math.Max(w, Measure(small, _labelFont) + TextLeft + 30);
        if (_cChips is { } chips) w = Math.Max(w, chips.Sum(c => Measure(c, _labelFont) + 22) + (chips.Count - 1) * 6 + TextLeft + 30);
        return Math.Clamp(w, MinWideW, MaxWideW);
    }

    private int Measure(string text, IntPtr font)
    {
        var key = (font == _font ? "f|" : "l|") + text;
        if (_widths.TryGetValue(key, out var known)) return known;
        if (_widths.Count > 200) _widths.Clear();
        SelectObject(_memDc, font);
        var r = new RECT { Left = 0, Top = 0, Right = 2000, Bottom = 40 };
        DrawTextW(_memDc, text, -1, ref r, DT_CALCRECT | DT_SINGLELINE | DT_NOPREFIX);
        SelectObject(_memDc, _font);
        return _widths[key] = r.Right - r.Left;
    }

    /// <summary>Wide enough for the text on one line when it's short, two lines at most when it's long.</summary>
    private int WidthFor(string? text)
    {
        if (string.IsNullOrEmpty(text)) return MinWideW + 60;
        if (text != _measured)
        {
            SelectObject(_memDc, _font);
            var r = new RECT { Left = 0, Top = 0, Right = 2000, Bottom = 40 };
            DrawTextW(_memDc, text, -1, ref r, DT_CALCRECT | DT_SINGLELINE | DT_NOPREFIX);
            _measured = text;
            _measuredWidth = r.Right - r.Left;
        }
        return Math.Clamp(_measuredWidth + TextLeft + 40, MinWideW, MaxWideW);
    }

    // ------------------------------------------------------------ drawing

    private unsafe void Render()
    {
        if (!_shown && !_dragging) return;
        Animate(out var accent, out var text, out var dim);
        WatchPointer();
        SmartStep();
        StepCover(DateTime.UtcNow);
        _chipHits.Clear();
        var w = (int)Math.Round(_w);
        var h = (int)Math.Round(_h);
        StepRail();
        var px = (uint*)_bits;
        var radius = Math.Min(h / 2.0, 22);
        // Docked (and not off beside the guide's target): the corner bubble, flat against the edge or corner he's on.
        // Nothing is bent: resting he's a half circle on an edge or a quarter circle in a corner, and anything bigger
        // (the pill, a card, the open notch) hangs flat from that edge with its text level.
        var onRail = !double.IsNaN(_railS) && _railOn is not null;
        var spot = _guide is not null ? IslandSpot.Top : onRail ? new IslandRail(_railOn!).SpotAt(_railS) : _stuckEdge == IslandEdge.Bottom ? IslandSpot.Bottom : IslandSpot.Top;
        var docked = Docked && _guide is null && (onRail || _stuckEdge is IslandEdge.Top or IslandEdge.Bottom);
        var resting = _notchMode == 0 && h <= RestH + 2;
        if (docked && resting) (w, h) = Tucked(spot, BubbleShape.Resting(spot, R).W, BubbleShape.Resting(spot, R).H);
        var edgeRadius = resting ? Math.Max(w, h) : h <= CompactH + 2 ? h / 2.0 : 22;

        // background pill: opaque dark inside, a thin accent rim (bolder when it carries a meaning), smooth edges
        var toned = Toned;
        var quiet = !toned && _view.State is "ready" or "paused";
        // A quiet graphite edge while he waits; the state's colour, softened, while he's busy.
        var rimColor = quiet ? Ice.Border : accent;
        var rimWidth = toned ? 2.0 : 1.4;
        var rimStrength = quiet ? 1.0 : toned ? 0.8 : _view.State == "speaking" ? 0.35 : 0.55;
        // Undercover he's a thin line of ice blue in the edge: easy to find, nothing to read, clicks go through it.
        var line = docked && resting ? _cover : 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var d = docked ? BubbleShape.Distance(x + 0.5, y + 0.5, w, h, spot, edgeRadius) : RoundRectDistance(x + 0.5, y + 0.5, w, h, radius);
                var cover = Math.Clamp(0.5 - d, 0, 1);
                var i = y * MaxW + x;
                _shape[i] = (byte)(cover * 255);
                if (cover <= 0) { px[i] = 0; continue; }
                var rim = Math.Clamp(rimWidth - Math.Abs(d + 1.2), 0, 1) * rimStrength;
                if (docked) rim *= Math.Clamp((BubbleShape.FromEdge(x + 0.5, y + 0.5, w, h, spot) - 2) / 8.0, 0, 1); // no glowing line where it meets the screen's edge
                double baseR = Ice.Ground.R, baseG = Ice.Ground.G, baseB = Ice.Ground.B;
                if (_tint is { } tint)
                {
                    // the album's colour rising from the bottom, like Nusa's lyrics view
                    var deep = AlbumColor.Deep(tint);
                    var f = (double)y / h;
                    f *= f;
                    baseR += (deep.R - baseR) * f; baseG += (deep.G - baseG) * f; baseB += (deep.B - baseB) * f;
                }
                if (_glow > 0)
                {
                    var gc = Scale(_glowColor, 0.42);
                    baseR += (gc.R - baseR) * _glow; baseG += (gc.G - baseG) * _glow; baseB += (gc.B - baseB) * _glow;
                }
                if (line > 0)
                {
                    var lc = Scale(Ice.Cyan, 0.62);
                    baseR += (lc.R - baseR) * line * 0.85; baseG += (lc.G - baseG) * line * 0.85; baseB += (lc.B - baseB) * line * 0.85;
                }
                var r = baseR + (rimColor.R - baseR) * rim;
                var g = baseG + (rimColor.G - baseG) * rim;
                var b = baseB + (rimColor.B - baseB) * rim;
                px[i] = Pack(r * cover, g * cover, b * cover, 255 * cover);
            }
        }

        if (_notchMode != 0)
        {
            if (_notchMode == 2 && h >= NotchLayout.Height - 3 && w >= NotchLayout.Width - 3) DrawNotch(px, w, h, accent);
            else if (_notchMode == 1 && h <= CompactH + 2) DrawPill(px, w, h, accent);
            Finish(w, h, spot, docked);
            return;
        }

        // the core: centred when compact, on the left of a card
        var wide = h > RestH + 8;
        var mode = CoreState(_view.State);
        if (mode == "ready" && resting && _musicPlaying) mode = "music"; // the song as small bars inside the bubble
        var (coreX, coreY, coreR) = wide ? (CoreLeft, Math.Min(h / 2.0, 46.0), 17.0)
            : docked && resting ? (BubbleShape.Core(spot, w, h).X, BubbleShape.Core(spot, w, h).Y, Math.Min(R * 0.4, Math.Min(w, h) * 0.36))
            : (w / 2.0, h / 2.0, Math.Min(11.0, h / 2.0 - 5));
        if (line < 0.45) DrawCore(px, w, h, coreX, coreY, coreR, mode, accent); // tucked in, the line is all there is
        if (mode is "done" or "alert")
        {
            GdiFlush();
            CoreGlyph(mode, coreX, coreY, coreR, accent);
            GdiFlush();
            OpaqueText(px, w, h);
        }

        if (wide && (text is not null || _cLines is not null) && h >= Math.Min(WideHeight(), MaxH) - 6)
        {
            // chip backgrounds first (pixels), their words later with the rest of the text
            var chipRects = new List<(int L, int R, string Text)>();
            if (_cChips is { } chips && h >= TextTop + BodyHeight + ChipsH)
            {
                var widths = chips.Select(c => Measure(c, _labelFont) + 18).ToList();
                var total = widths.Sum() + (widths.Count - 1) * 6;
                var x0 = TextLeft;
                var cy0 = h - ChipsH - 2;
                for (var k = 0; k < chips.Count; k++)
                {
                    var cr = Math.Min(w - 20, x0 + widths[k]);
                    if (cr - x0 < 24) break;
                    FillRound(px, x0, cy0 + 3, cr - x0, 18, 9, (Ice.Chip.R, Ice.Chip.G, Ice.Chip.B), w, h);
                    chipRects.Add((x0, cr, chips[k]));
                    _chipHits.Add((x0, cy0 + 3, cr, cy0 + 21, chips[k]));
                    x0 = cr + 6;
                }
            }
            GdiFlush();
            var label = _cLabel;
            if (label is not null)
            {
                SelectObject(_memDc, _labelFont);
                SetTextColor(_memDc, Rgb(accent.R, accent.G, accent.B));
                var lr = new RECT { Left = TextLeft, Top = LabelTop, Right = w - 24, Bottom = LabelTop + 16 };
                DrawTextW(_memDc, Spaced(label.ToUpperInvariant()), -1, ref lr, DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
                SelectObject(_memDc, _font);
            }
            var alertText = _view.Alert && _guide is null && _done is null;
            var color = alertText ? Rgb(255, 214, 204) : dim ? Col(Ice.Dim) : Col(Ice.Text);
            var bodyBottom = TextTop + BodyHeight;
            if (_cLines is { } rows)
            {
                // a numbered list: the number in the accent color, the item after it (plain: one text running over the rows)
                var numbered = !_view.Plain;
                for (var k = 0; k < rows.Count; k++)
                {
                    var top = TextTop + k * RowH;
                    if (numbered)
                    {
                        SetTextColor(_memDc, Rgb(accent.R, accent.G, accent.B));
                        var nr = new RECT { Left = TextLeft, Top = top, Right = TextLeft + 20, Bottom = top + RowH };
                        DrawTextW(_memDc, (k + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), -1, ref nr, DT_SINGLELINE | DT_NOPREFIX);
                    }
                    SetTextColor(_memDc, Col(Ice.Text));
                    var ir = new RECT { Left = numbered ? TextLeft + 22 : TextLeft, Top = top, Right = w - 24, Bottom = top + RowH };
                    DrawTextW(_memDc, rows[k], -1, ref ir, DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
                }
            }
            else if (text is not null)
            {
                SetTextColor(_memDc, color);
                var shown = _view.State == "listening" ? Tail(text, 110) : text;
                var rect = new RECT { Left = TextLeft, Top = TextTop, Right = w - 24, Bottom = bodyBottom };
                DrawTextW(_memDc, shown, -1, ref rect, DT_WORDBREAK | DT_END_ELLIPSIS | DT_NOPREFIX);
            }
            if (_cSmall is { } small)
            {
                SelectObject(_memDc, _labelFont);
                SetTextColor(_memDc, small.StartsWith('→') ? Rgb(accent.R, accent.G, accent.B) : Col(Ice.Dim));
                var sr = new RECT { Left = TextLeft, Top = bodyBottom, Right = w - 24, Bottom = bodyBottom + SmallH };
                DrawTextW(_memDc, small, -1, ref sr, DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
                SelectObject(_memDc, _font);
            }
            if (chipRects.Count > 0)
            {
                SelectObject(_memDc, _labelFont);
                SetTextColor(_memDc, Col(Ice.Text));
                foreach (var (l, r, t) in chipRects)
                {
                    var cr = new RECT { Left = l, Top = h - ChipsH + 1, Right = r, Bottom = h - ChipsH + 19 };
                    DrawTextW(_memDc, t, -1, ref cr, DT_CENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
                }
                SelectObject(_memDc, _font);
            }
            GdiFlush();
            // GDI leaves alpha at 0 where it drew text: make those pixels opaque again
            for (var y = 4; y < h - 4; y++)
            {
                for (var x = 20; x < w - 8; x++)
                {
                    var i = y * MaxW + x;
                    if (_shape[i] == 255 && (px[i] >> 24) == 0) px[i] |= 0xFF000000;
                }
            }
        }

        Finish(w, h, spot, docked);
    }

    /// <summary>
    /// Puts the drawn frame on screen: in a corner or on a side, flush against it (no glide: the rail moves him);
    /// on the top edge, where he should be.
    /// </summary>
    private void Finish(int w, int h, IslandSpot spot, bool docked)
    {
        if (docked && spot is not (IslandSpot.Top or IslandSpot.Bottom) && _railOn is { } on)
        {
            var rail = new IslandRail(on);
            var (l, t, r, b) = rail.Edges;
            var box = BubbleShape.Box(spot, l, t, r, b, rail.At(_railS).Y, w, h, BubbleShape.CornerFor(R));
            PresentRail(new ScreenRect((int)Math.Round(box.Left), (int)Math.Round(box.Top), (int)Math.Round(box.Right), (int)Math.Round(box.Bottom)));
            return;
        }
        Present(w, h);
    }

    /// <summary>
    /// Each frame, from where the pointer is (read straight from Windows, so it works while clicks go through him):
    /// the ghost and the game. Idle with the pointer near him, he fades to almost nothing and lets clicks through to the
    /// tab or button under him; rest the pointer on him for a moment and he wakes, solid and clickable, until it leaves.
    /// </summary>
    private void WatchPointer()
    {
        if (!_shown || !GetCursorPos(out var p)) return;
        var now = DateTime.UtcNow;
        var moved = p.X != _lastPointer.X || p.Y != _lastPointer.Y;
        if (moved) (_pointerMovedAt, _lastPointer) = (now, (p.X, p.Y));
        WatchWork(p, moved);
        var idle = _view.State == "ready" && _notchMode != 2 && _guide is null && _cText is null && _cLines is null && !_pressed && !_dragging && !_volumeDrag;
        HideAndSeekStep(p, now, idle);
        if (_hidden || _hiding)
        {
            _ghost += (0 - _ghost) * 0.3;
            if (_ghost < 0.02) _ghost = 0;
            return;
        }
        var (l, t, r, b) = _onScreen;
        var inside = p.X >= l - 4 && p.X < r + 4 && p.Y >= t - 4 && p.Y < b + 4;
        var near = p.X >= l - 36 && p.X < r + 36 && p.Y >= t - 36 && p.Y < b + 36;
        if (!near || !idle) (_awake, _dwellSince) = (false, DateTime.MinValue);
        else if (inside && !_awake)
        {
            if (_dwellSince == DateTime.MinValue || Math.Abs(p.X - _dwellAt.X) + Math.Abs(p.Y - _dwellAt.Y) > 40) (_dwellSince, _dwellAt) = (now, (p.X, p.Y));
            else if (now - _dwellSince >= WakeAfter) _awake = true;
        }
        else if (!inside && !_awake) _dwellSince = DateTime.MinValue;
        var target = idle && near && !_awake && now >= _showOffUntil && now >= _flashUntil && _cover < 0.5 ? GhostAlpha : 1.0; // just found: he shows himself
        _ghost += (target - _ghost) * (target < _ghost ? 0.45 : 0.3);
        if (Math.Abs(target - _ghost) < 0.01) _ghost = target;
    }

    /// <summary>
    /// Hide and seek. Now and then (idle, sassy, the owner busy at the PC) he fades out and slips to another edge or
    /// corner. The pointer coming near his hiding place, or darting all over the screen, finds him: he pops out there
    /// and JARVIS says something sassy while he stays the small dot; a few seconds later he goes home. Called for while
    /// hidden (a key, his name), he's straight back home without a word.
    /// </summary>
    private void HideAndSeekStep(POINT p, DateTime now, bool idle)
    {
        if (_hidden)
        {
            _trail.Add(p.X, p.Y, _clock.Elapsed.TotalMilliseconds, HideAndSeek.SearchWindow.TotalMilliseconds);
            if (_view.State != "ready" || _guide is not null) { EndHide(null, now); return; }
            var (l, t, r, b) = _onScreen;
            var dx = Math.Max(0, Math.Max(l - p.X, p.X - r));
            var dy = Math.Max(0, Math.Max(t - p.Y, p.Y - b));
            var hiddenFor = now - _hiddenAt;
            SeekEnd? end = Math.Sqrt(dx * dx + dy * dy) < HideAndSeek.FoundWithin ? SeekEnd.Found
                : hiddenFor > TimeSpan.FromSeconds(8) && _trail.Distance > HideAndSeek.SearchDistance ? SeekEnd.Searching
                : hiddenFor > HideAndSeek.GiveUp ? SeekEnd.NeverLooked : null;
            if (end is { } e) EndHide(e, now);
            return;
        }
        if (_hiding)
        {
            if (!idle) _hiding = false; // called for before he got away: he just fades back in
            else if (_ghost <= 0.02) GoHide(now);
            return;
        }
        if (_home is not null)
        {
            if (now >= _goHomeAt && idle && !_awake) ReturnHome(now, glide: true);
            return;
        }
        if (!Playful || !Docked || !idle || now < _nextHide || _monitors.Count == 0 || _awake || _undercover) return;
        // Only while he's busy at the PC (else nobody would look), and not right after using him.
        if (now - _pointerMovedAt > TimeSpan.FromSeconds(60) || now - _usedAt < TimeSpan.FromMinutes(2))
        {
            _nextHide = now.AddMinutes(5);
            return;
        }
        _hiding = true;
    }

    private void GoHide(DateTime now)
    {
        var (l, t, r, b) = _onScreen;
        if (IslandLayout.MonitorOf(new ScreenRect(l, t, Math.Max(l + 1, r), Math.Max(t + 1, b)), _monitors) is not { } on)
        {
            (_hiding, _nextHide) = (false, now + HideAndSeek.NextGame(_seekRandom));
            return;
        }
        var rail = new IslandRail(on);
        var homeS = double.IsNaN(_railS) ? rail.TopS(_centerX) : _railS;
        _home = (_centerX, _top, _railS, _railOn);
        Jump(on, rail.Clamp(HideAndSeek.Spot(rail, homeS, _seekRandom), (int)Math.Round(_w)));
        (_hiding, _hidden, _hiddenAt) = (false, true, now);
        _trail.Clear();
    }

    /// <summary>Puts him at s on a monitor's rail at once (he's invisible while it happens).</summary>
    private void Jump(MonitorInfo on, double s)
    {
        _settleAt = double.NaN;
        _railOn = on;
        PlaceOnRail(new IslandRail(on), s, (int)Math.Round(_w));
        if (!double.IsNaN(_railS)) return;
        (_drawX, _drawTop) = (double.NaN, double.NaN);
        _glide.Aim(_centerX, _top, _centerX, _top, _clock.Elapsed.TotalMilliseconds, crossesMonitor: false); // stops any glide
    }

    private void EndHide(SeekEnd? end, DateTime now)
    {
        _hidden = false;
        _trail.Clear();
        if (end is not { } e)
        {
            ReturnHome(now, glide: false);
            return;
        }
        _goHomeAt = now.AddSeconds(5); // the line first, from where he was found
        _showOffUntil = now.AddSeconds(6);
        Found?.Invoke(e);
    }

    private void ReturnHome(DateTime now, bool glide)
    {
        if (_home is not { } home) return;
        (_home, _goHomeAt, _nextHide) = (null, DateTime.MaxValue, now + HideAndSeek.NextGame(_seekRandom));
        if (!double.IsNaN(home.RailS) && home.On is { } railOn)
        {
            if (!glide)
            {
                Jump(railOn, home.RailS);
                return;
            }
            var rail = new IslandRail(railOn);
            var from = double.IsNaN(_railS) ? rail.TopS(_centerX) : _railS;
            _railOn = railOn;
            (_settleFrom, _settleTo, _settleAt, _settleSaves) = (from, home.RailS, _clock.Elapsed.TotalMilliseconds, false);
            return;
        }
        _settleAt = double.NaN;
        (_railS, _edge, _stuckEdge) = (double.NaN, IslandEdge.Top, IslandEdge.Top);
        (_centerX, _top) = (home.CenterX, home.Top);
        if (!glide) (_drawX, _drawTop) = (double.NaN, double.NaN); // back in his place at once
        else _dodgeRequest = true;                                  // from a hiding place: one quick smooth glide home
    }

    /// <summary>Moves the island toward where it should be and puts this frame on screen.</summary>
    private void Present(int w, int h)
    {
        if (_shown && _monitors is { } monitors) KeepClear(monitors);
        // Glide to where it should be: home, or beside the guide's target. Each new goal starts a smooth
        // flight from wherever the island is drawn right now (so re-aiming mid-flight never jumps).
        double goalX, goalTop;
        if (_guide is not null) (goalX, goalTop) = (_guideCenterX, _guideTop);
        else (goalX, goalTop) = (_centerX, _top);
        // On the top edge a wide card stays on his monitor (it used to bend round the corner instead).
        if (Docked && _guide is null && WorkAround(goalX, goalTop, w, h) is { } work)
            goalX = Math.Clamp(goalX, work.Left + w / 2.0, Math.Max(work.Left + w / 2.0, work.Right - w / 2.0));
        var now = _clock.Elapsed.TotalMilliseconds;
        if (double.IsNaN(_drawX)) (_drawX, _drawTop) = (goalX, goalTop);
        else if (_popStage == 0 && _popRequest && _guide is null)
        {
            // A new spot: tuck away into the edge he's stuck to, out of sight. Then he pops out of the new edge.
            _popRequest = false;
            if (WorkAround(_drawX, _drawTop, w, h) is { } here)
            {
                var (tx, ty) = IslandLayout.Tucked(here, _stuckEdge, _drawX, _drawTop, w, h);
                _glide.Aim(_drawX, _drawTop, tx, ty, now, crossesMonitor: false);
                (_popGoal, _popEdge, _popStage) = ((goalX, goalTop), _edge, 1);
            }
        }
        if (_popStage == 1 && !_glide.Moving)
        {
            // Tucked away: jump to just past the new spot's edge, then pop out to the spot.
            if (WorkAround(_popGoal.X, _popGoal.Top, w, h) is { } there)
            {
                var (tx, ty) = IslandLayout.Tucked(there, _popEdge, _popGoal.X, _popGoal.Top, w, h);
                (_drawX, _drawTop) = (tx, ty);
                _glide.Aim(tx, ty, _popGoal.X, _popGoal.Top, now, crossesMonitor: false);
                _stuckEdge = _popEdge;
                _popStage = 2;
            }
            else _popStage = 0; // no screen under the spot any more: just go there
        }
        if (_popStage == 2 && !_glide.Moving) _popStage = 0;
        if (_popStage == 0)
        {
            if (Math.Abs(goalX - _aimX) > 0.5 || Math.Abs(goalTop - _aimTop) > 0.5)
            {
                if (_dodgeRequest && _guide is null && MonitorTops(_drawX, _drawTop, goalX, goalTop) is null)
                    _glide.Dodge(_drawX, _drawTop, goalX, goalTop, now);
                else if (_slideRequest && _guide is null && MonitorTops(_drawX, _drawTop, goalX, goalTop) is null)
                    _glide.Slide(_drawX, _drawTop, goalX, goalTop, now);
                else if (MonitorTops(_drawX, _drawTop, goalX, goalTop) is { } tops)
                    _glide.AimAcross(_drawX, _drawTop, goalX, goalTop, now, tops.Leave, tops.Arrive, _h);
                else
                    _glide.Aim(_drawX, _drawTop, goalX, goalTop, now, crossesMonitor: false);
            }
            (_aimX, _aimTop) = (goalX, goalTop);
            _slideRequest = false;
            _dodgeRequest = false;
        }
        if (_glide.Moving)
        {
            (_drawX, _drawTop) = _glide.Step(now);
            SetFrameMs(16); // smoother while it moves; back to the calmer rate when it's home
        }
        else if (_popStage == 0)
        {
            (_drawX, _drawTop) = (goalX, goalTop);
            SetFrameMs(FrameMsNow(DateTime.UtcNow));
        }
        Blit((int)Math.Round(_drawX - w / 2.0), (int)Math.Round(_drawTop), w, h);
    }

    /// <summary>Puts the frame on screen with its top-left corner here.</summary>
    private void Blit(int left, int top, int w, int h)
    {
        var dst = new POINT { X = left, Y = top };
        var size = new SIZE { CX = w, CY = h };
        (_frameW, _frameH) = (w, h);
        var src = new POINT { X = 0, Y = 0 };
        _onScreen = (left, top, left + w, top + h);
        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = (byte)Math.Round(245 * Math.Clamp(_ghost, 0, 1) * (1 - 0.25 * _cover)), AlphaFormat = AC_SRC_ALPHA };
        UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
    }

    // ------------------------------------------------------------ the rail (docked)

    /// <summary>Starts a docked drag from where he is on his monitor's rail.</summary>
    private void StartRailDrag()
    {
        if (!double.IsNaN(_railS) && _railOn is not null)
        {
            _dragS = _railS;
            return;
        }
        _railOn = IslandLayout.MonitorOf(new ScreenRect(_centerX, _top, _centerX + 1, _top + 1), _monitors);
        if (_railOn is not null) _dragS = new IslandRail(_railOn).TopS(_centerX);
    }

    /// <summary>
    /// Puts him at s on the rail. All on the top edge, he's the usual notch again (his spot kept as the centre and top
    /// edge); anywhere else he's drawn along the rail.
    /// </summary>
    private void PlaceOnRail(IslandRail rail, double s, int length)
    {
        var p = rail.At(s);
        if (rail.SpotAt(s) == IslandSpot.Top)
        {
            _railS = double.NaN;
            (_centerX, _top) = ((int)Math.Round(p.X), (int)Math.Round(p.Y));
        }
        else
        {
            _railS = s;
            (_centerX, _top) = ((int)Math.Round(p.X + p.Nx), (int)Math.Round(p.Y)); // a pixel in from the edge, so it's on this monitor
        }
        _edge = _stuckEdge = rail.EdgeAt(s);
        _popRequest = false;
        _popStage = 0;
    }

    /// <summary>Let go half bent in a corner: eases him straight (onto the top edge or the side, whichever is nearer).</summary>
    private bool SettleOnRail()
    {
        if (double.IsNaN(_railS) || _railOn is null) return false;
        var to = new IslandRail(_railOn).SettleBubble(_railS);
        if (Math.Abs(to - _railS) < 0.5) return false;
        (_settleFrom, _settleTo, _settleAt, _settleSaves) = (_railS, to, _clock.Elapsed.TotalMilliseconds, true);
        return true;
    }

    /// <summary>Each frame: comes back to a side he was left on, follows a monitor change, and eases a settle along.</summary>
    private void StepRail()
    {
        if (!_railChecked && Docked && _centerX != int.MinValue && _monitors.Count > 0)
        {
            _railChecked = true;
            if (IslandLayout.MonitorOf(new ScreenRect(_centerX, _top, _centerX + 1, _top + 1), _monitors) is { } on
                && (new IslandRail(on).SideAt(_centerX, _top) ?? new IslandRail(on).CornerAt(_centerX, _top)) is { } saved)
            {
                _railOn = on;
                var rail = new IslandRail(on);
                PlaceOnRail(rail, rail.Clamp(saved, CompactW), CompactW);
            }
        }
        if (_railOn is { } was && (!double.IsNaN(_railS) || !double.IsNaN(_settleAt)))
        {
            // the screens changed (unplugged, resolution): follow his monitor, or go back to the top if it's gone
            if (_monitors.FirstOrDefault(m => m.Number == was.Number && m.Device == was.Device) is { } now) _railOn = now;
            else
            {
                ExitRail();
                return;
            }
        }
        if (double.IsNaN(_settleAt) || _railOn is null) return;
        var t = Math.Clamp((_clock.Elapsed.TotalMilliseconds - _settleAt) / _settleLength, 0, 1);
        PlaceOnRail(new IslandRail(_railOn), _settleFrom + (_settleTo - _settleFrom) * IslandGlide.EaseInOutCubic(t), (int)Math.Round(_w));
        if (double.IsNaN(_railS)) (_drawX, _drawTop) = (_centerX, _top);
        if (t < 1) return;
        _settleAt = double.NaN;
        _settleLength = SettleMs;
        _settledMs = _clock.Elapsed.TotalMilliseconds;
        if (_settleSaves) SavePosition();
        _settleSaves = true;
    }

    /// <summary>Back to the top edge (moving to another monitor, or his monitor went away).</summary>
    private void ExitRail()
    {
        _settleAt = double.NaN;
        if (double.IsNaN(_railS)) return;
        _railS = double.NaN;
        _edge = _stuckEdge = IslandEdge.Top;
        (_drawX, _drawTop) = (double.NaN, double.NaN);
    }

    /// <summary>A point in the window as the frame was drawn (nothing is bent any more, so it's the same point).</summary>
    private static (int X, int Y) FlatPoint(int x, int y) => (x, y);

    /// <summary>Puts a frame drawn along the rail on screen (no glide: the rail itself is the animation).</summary>
    private void PresentRail(ScreenRect box)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        (_drawX, _drawTop) = (box.Left + box.Width / 2.0, box.Top);
        _glide.Aim(_drawX, _drawTop, _drawX, _drawTop, now, crossesMonitor: false); // stops any glide in flight
        (_aimX, _aimTop) = (_drawX, _drawTop);
        _popStage = 0;
        _popRequest = false;
        SetFrameMs(FrameMsNow(DateTime.UtcNow));
        Blit(box.Left, box.Top, box.Width, box.Height);
    }

    /// <summary>
    /// For a move from one screen to another: the top edge of the screen it's leaving and of the one it's going to
    /// (so it tucks up into one and drops down from the other). Null when it stays on the same screen.
    /// </summary>
    private (double Leave, double Arrive)? MonitorTops(double x0, double y0, double x1, double y1)
    {
        if (_monitors.Count < 2) return null;
        var from = Jarvis.Core.Hud.IslandLayout.MonitorOf(new ScreenRect((int)x0, (int)y0 + 10, (int)x0 + 1, (int)y0 + 11), _monitors);
        var to = Jarvis.Core.Hud.IslandLayout.MonitorOf(new ScreenRect((int)x1, (int)y1 + 10, (int)x1 + 1, (int)y1 + 11), _monitors);
        return from is not null && to is not null && from.Device != to.Device ? (from.Bounds.Top, to.Bounds.Top) : null;
    }

    /// <summary>Changes how often the frame timer fires (only when it changes; SetTimer resets the same timer).</summary>
    private void SetFrameMs(uint ms)
    {
        if (ms == _frameMs || _hwnd == IntPtr.Zero) return;
        _frameMs = ms;
        if (_shown) SetTimer(_hwnd, FrameTimer, ms, IntPtr.Zero);
    }

    private unsafe void DrawEye(uint* px, int w, int h, double cx, double cy, double ew, double eh, (byte R, byte G, byte B) accent)
    {
        var halfW = ew / 2;
        var halfH = Math.Max(halfW * 0.35, eh / 2);
        const int glow = 6;
        var x0 = Math.Max(0, (int)(cx - halfW - glow)); var x1 = Math.Min(w - 1, (int)(cx + halfW + glow + 1));
        var y0 = Math.Max(0, (int)(cy - halfH - glow)); var y1 = Math.Min(h - 1, (int)(cy + halfH + glow + 1));
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var i = y * MaxW + x;
                if (_shape[i] < 255) continue;
                var d = CapsuleDistance(x + 0.5 - cx, y + 0.5 - cy, halfW, halfH);
                var core = Math.Clamp(0.5 - d, 0, 1);
                var halo = d > 0 ? Math.Pow(Math.Max(0, 1 - d / glow), 2) * 0.45 : 0;
                if (core <= 0 && halo <= 0) continue;
                var (r, g, b) = Unpack(px[i]);
                // core: near-white tinted with the accent; halo: accent glow
                var cr = 235 + (accent.R - 235) * 0.25; var cg = 245 + (accent.G - 245) * 0.25; var cb = 255 + (accent.B - 255) * 0.25;
                r = r + (accent.R - r) * halo; g = g + (accent.G - g) * halo; b = b + (accent.B - b) * halo;
                r = r + (cr - r) * core; g = g + (cg - g) * core; b = b + (cb - b) * core;
                px[i] = Pack(r, g, b, 255);
            }
        }
    }

    /// <summary>A small rounded chip background, inside the island only.</summary>
    private unsafe void FillRound(uint* px, int x, int y, int rw, int rh, double r, (int R, int G, int B) c, int w, int h)
    {
        for (var yy = Math.Max(0, y); yy < Math.Min(h, y + rh); yy++)
            for (var xx = Math.Max(0, x); xx < Math.Min(w, x + rw); xx++)
            {
                var i = yy * MaxW + xx;
                if (_shape[i] < 255) continue;
                var d = RoundRectDistance(xx + 0.5 - x, yy + 0.5 - y, rw, rh, r);
                var cover = Math.Clamp(0.5 - d, 0, 1);
                if (cover <= 0) continue;
                var (pr, pg, pb) = Unpack(px[i]);
                px[i] = Pack(pr + (c.R - pr) * cover, pg + (c.G - pg) * cover, pb + (c.B - pb) * cover, 255);
            }
    }

    private static unsafe void FillRect(uint* px, double x, double y, double rw, double rh, (byte R, byte G, byte B) c, int w, int h)
    {
        for (var yy = Math.Max(0, (int)y); yy < Math.Min(h, (int)(y + rh)); yy++)
            for (var xx = Math.Max(0, (int)x); xx < Math.Min(w, (int)(x + rw)); xx++)
                px[yy * MaxW + xx] = Pack(c.R * 0.8, c.G * 0.8, c.B * 0.8, 255);
    }

    /// <summary>Signed distance to a rounded rectangle (negative inside).</summary>
    private static double RoundRectDistance(double x, double y, double w, double h, double r)
    {
        var qx = Math.Abs(x - w / 2) - (w / 2 - r);
        var qy = Math.Abs(y - h / 2) - (h / 2 - r);
        var ox = Math.Max(qx, 0); var oy = Math.Max(qy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    /// <summary>Signed distance to a vertical capsule (a rounded dot that stretches tall).</summary>
    private static double CapsuleDistance(double x, double y, double halfW, double halfH)
    {
        var straight = Math.Max(0, halfH - halfW);
        var dy = Math.Max(Math.Abs(y) - straight, 0);
        return Math.Sqrt(x * x + dy * dy) - halfW;
    }

    private static uint Pack(double r, double g, double b, double a) =>
        ((uint)Math.Clamp(a, 0, 255) << 24) | ((uint)Math.Clamp(r, 0, 255) << 16) | ((uint)Math.Clamp(g, 0, 255) << 8) | (uint)Math.Clamp(b, 0, 255);

    private static (double R, double G, double B) Unpack(uint p) => ((p >> 16) & 0xFF, (p >> 8) & 0xFF, p & 0xFF);

    /// <summary>The end of what's being said, so the newest words stay in view.</summary>
    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text.IndexOf(' ', text.Length - max);
        return "…" + text[(cut < 0 ? text.Length - max : cut + 1)..];
    }

    public void Dispose()
    {
        KillTimer(_hwnd, FrameTimer);
        DestroyWindow(_hwnd);
        DeleteDC(_memDc);
        DeleteObject(_bitmap);
        DeleteObject(_font);
        DeleteObject(_labelFont);
        DisposeNotch();
        _eyes.Dispose();
    }
}
