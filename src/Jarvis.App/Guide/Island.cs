using System.Runtime.InteropServices;
using System.Text.Json;
using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>What the island shows. Text null = nothing to say (it shrinks to just the eyes).</summary>
internal sealed record IslandView(string State, string? Text, bool Dim = false, bool Alert = false, string? Label = null);

/// <summary>
/// The mini HUD: a small dark pill at the top of the main screen with two dot eyes. The eyes look
/// around while idle, bounce with your voice while listening, glance side to side while thinking
/// and pulse with JARVIS's voice while he speaks. It widens to show your words as you say them,
/// then his answer, and shrinks back to just the eyes. Never takes focus; hidden during games and
/// full-screen video. Click = talk/stop, double-click = HUD, drag to move, right-click = hide.
/// </summary>
internal sealed class Island : IDisposable
{
    private const int MaxW = 680, MaxH = 110;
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
    private readonly byte[] _shape = new byte[MaxW * MaxH];
    private readonly float[] _bars = new float[5];
    private readonly Random _random = new();
    private IslandView _view = new("ready", null);
    private string? _note;
    private bool _wanted = true, _shown;
    private double _w = CompactW, _h = CompactH;
    private int _centerX = int.MinValue, _top;
    private long _frame;
    private double _lookX, _lookY, _targetX, _targetY, _blink = 1, _scale = 1, _level;
    private DateTime _nextGlance = DateTime.UtcNow, _nextBlink = DateTime.UtcNow.AddSeconds(3), _blinkStart = DateTime.MinValue;
    private bool _pressed, _dragging;
    // Guide mode: the island moves next to the thing to click, shows the step, and a tap does it.
    private (string Label, string Caption)? _guide;
    private ScreenRect? _guideTarget;
    private int _guideCenterX, _guideTop;
    private Action? _guideTap, _guideClose;
    private double _drawX = double.NaN, _drawTop = double.NaN;
    private POINT _pressAt;
    private int _pressCenterX, _pressTop;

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
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = MaxW, biHeight = -MaxH, // top-down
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

    public void Update(IslandView view) => _view = view;

    /// <summary>Guide mode: move beside the target (never over it), show the step, look at it.</summary>
    public void Guide(string label, string caption, ScreenRect target, IReadOnlyList<MonitorInfo> monitors, Action tap, Action close)
    {
        _guide = (label, caption);
        _guideTap = tap;
        _guideClose = close;
        _guideMonitors = monitors;
        GuideTarget(target);
        if (!_shown && _wanted)
        {
            _shown = true;
            if (_centerX == int.MinValue) (_centerX, _top) = Position(monitors);
            ShowWindow(_hwnd, SW_SHOWNA);
            SetTimer(_hwnd, FrameTimer, 33, IntPtr.Zero);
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
        var half = MaxWideW / 2;
        _guideCenterX = Math.Clamp((target.Left + target.Right) / 2, area.Left + half + 8, Math.Max(area.Left + half + 8, area.Right - half - 8));
        const int gap = 90;
        _guideTop = target.Top - gap - WideH >= area.Top + 4 ? target.Top - gap - WideH : Math.Min(target.Bottom + gap, area.Bottom - WideH - 4);
    }

    public void EndGuide()
    {
        _guide = null;
        _guideTarget = null;
        _guideTap = _guideClose = null;
    }

    /// <summary>Where the island is drawn right now (screen pixels), for the arrow to start from. Null when hidden.</summary>
    public ScreenRect? GuideRect =>
        !_shown || double.IsNaN(_drawX) ? null
        : new ScreenRect((int)(_drawX - _w / 2), (int)_drawTop, (int)(_drawX + _w / 2), (int)(_drawTop + _h));

    /// <summary>The current guide step (or null).</summary>
    public void Note(string? note) => _note = note;

    /// <summary>Shows or hides it: hidden if Salem hid it, while gaming, or when something is full screen.</summary>
    public void Refresh(bool gaming, IReadOnlyList<MonitorInfo> monitors)
    {
        var show = _wanted && !gaming && monitors.Count > 0 && !FullScreenInFront(monitors);
        if (show == _shown) return;
        _shown = show;
        if (show)
        {
            if (_centerX == int.MinValue) (_centerX, _top) = Position(monitors);
            Render();
            ShowWindow(_hwnd, SW_SHOWNA);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE);
            SetTimer(_hwnd, FrameTimer, 33, IntPtr.Zero);
        }
        else
        {
            KillTimer(_hwnd, FrameTimer);
            ShowWindow(_hwnd, SW_HIDE);
        }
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

    private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;
            case WM_LBUTTONDOWN:
                GetCursorPos(out _pressAt);
                (_pressCenterX, _pressTop) = (_centerX, _top);
                _pressed = true;
                _dragging = false;
                SetCapture(hwnd);
                return IntPtr.Zero;
            case WM_MOUSEMOVE when _pressed:
                GetCursorPos(out var now);
                if (!_dragging && Math.Abs(now.X - _pressAt.X) + Math.Abs(now.Y - _pressAt.Y) > 5) _dragging = true;
                if (_dragging && _guide is null)
                {
                    _centerX = _pressCenterX + now.X - _pressAt.X;
                    _top = _pressTop + now.Y - _pressAt.Y;
                    _drawX = _centerX;
                    _drawTop = _top;
                    Render();
                }
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                var wasDrag = _dragging;
                _pressed = _dragging = false;
                ReleaseCapture();
                if (wasDrag && _guide is null) SavePosition();
                else if (!wasDrag) (_guideTap ?? _talk)();
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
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
        text = _guide is { } g && state is "ready" or "speaking" ? g.Caption : _note is not null && state == "ready" ? _note : _view.Text;
        dim = _view.Dim && _note is null && _guide is null;
        var wide = text is not null || state is "listening" or "thinking";
        var tw = wide ? WidthFor(text) : CompactW;
        var th = wide ? WideH : CompactH;
        _w += (tw - _w) * 0.38;
        _h += (th - _h) * 0.38;
        if (Math.Abs(tw - _w) < 0.6) _w = tw;
        if (Math.Abs(th - _h) < 0.6) _h = th;

        accent = _view.Alert ? ((byte)255, (byte)120, (byte)90)
            : state switch
            {
                "listening" => ((byte)90, (byte)225, (byte)255),
                "thinking" => ((byte)255, (byte)200, (byte)90),
                "paused" => ((byte)120, (byte)140, (byte)155),
                _ => ((byte)90, (byte)215, (byte)255),
            };

        var mic = Math.Clamp(_micLevel() * 14, 0, 1);
        var voice = Math.Clamp(_voiceLevel(), 0, 1);
        var level = state == "listening" ? mic : state == "speaking" ? voice : 0;
        _level += (level - _level) * (level > _level ? 0.6 : 0.25);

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
        return Math.Clamp(_measuredWidth + 120, MinWideW, MaxWideW);
    }

    // ------------------------------------------------------------ drawing

    private unsafe void Render()
    {
        if (!_shown && !_dragging) return;
        Animate(out var accent, out var text, out var dim);
        var w = (int)Math.Round(_w);
        var h = (int)Math.Round(_h);
        var px = (uint*)_bits;
        var radius = Math.Min(h / 2.0, 22);

        // background pill: opaque dark inside, a thin accent rim, smooth edges
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var d = RoundRectDistance(x + 0.5, y + 0.5, w, h, radius);
                var cover = Math.Clamp(0.5 - d, 0, 1);
                var i = y * MaxW + x;
                _shape[i] = (byte)(cover * 255);
                if (cover <= 0) { px[i] = 0; continue; }
                var rim = Math.Clamp(1.6 - Math.Abs(d + 1.2), 0, 1) * 0.55;
                var r = 10 + (accent.R - 10) * rim;
                var g = 14 + (accent.G - 14) * rim;
                var b = 20 + (accent.B - 20) * rim;
                px[i] = Pack(r * cover, g * cover, b * cover, 255 * cover);
            }
        }

        // the eyes
        var wide = h > CompactH + 8;
        var eyeY = wide ? 20.0 : h / 2.0;
        var gap = wide ? 13.0 : 11.0;
        var eyeW = (wide ? 9.0 : 8.0) * _scale;
        var eyeH = (wide ? 15.0 : 13.0) * _scale * _blinkNow;
        var cx = w / 2.0 + _lookX * 5;
        var cy = eyeY + _lookY * 4 - (_view.State == "listening" ? _level * 3 : 0);
        DrawEye(px, w, h, cx - gap, cy, eyeW, eyeH, accent);
        DrawEye(px, w, h, cx + gap, cy, eyeW, eyeH, accent);

        if (wide && text is not null && h > WideH - 10)
        {
            // little level bars on the left while listening or speaking
            if (_view.State is "listening" or "speaking")
            {
                for (var k = 0; k < _bars.Length; k++)
                {
                    var bh = 3 + _bars[k] * 14;
                    FillRect(px, 20 + k * 5, 66 - bh / 2, 3, bh, accent, w, h);
                }
            }
            GdiFlush();
            var label = _guide is { } gl && _view.State is "ready" or "speaking" ? gl.Label : _note is not null && _view.State == "ready" ? "GUIDE" : _view.Label;
            if (label is not null)
            {
                SelectObject(_memDc, _labelFont);
                SetTextColor(_memDc, _view.Alert ? Rgb(255, 140, 110) : Rgb(accent.R, accent.G, accent.B));
                var lr = new RECT { Left = 20, Top = 34, Right = w - 20, Bottom = 50 };
                DrawTextW(_memDc, label.ToUpperInvariant(), -1, ref lr, DT_CENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
                SelectObject(_memDc, _font);
            }
            var color = _view.Alert ? Rgb(255, 205, 195) : dim ? Rgb(150, 170, 185) : Rgb(236, 246, 252);
            SetTextColor(_memDc, color);
            var shown = _view.State == "listening" ? Tail(text, 110) : text;
            var rect = new RECT { Left = 44, Top = 52, Right = w - 30, Bottom = h - 4 };
            DrawTextW(_memDc, shown, -1, ref rect, DT_CENTER | DT_WORDBREAK | DT_END_ELLIPSIS | DT_NOPREFIX);
            GdiFlush();
            // GDI leaves alpha at 0 where it drew text: make those pixels opaque again
            for (var y = 34; y < h - 4; y++)
            {
                for (var x = 20; x < w - 20; x++)
                {
                    var i = y * MaxW + x;
                    if (_shape[i] == 255 && (px[i] >> 24) == 0) px[i] |= 0xFF000000;
                }
            }
        }

        // Glide to where it should be: home, or beside the guide's target.
        var (goalX, goalTop) = _guide is not null ? (_guideCenterX, _guideTop) : (_centerX, _top);
        if (double.IsNaN(_drawX)) (_drawX, _drawTop) = (goalX, goalTop);
        _drawX += (goalX - _drawX) * 0.22;
        _drawTop += (goalTop - _drawTop) * 0.22;
        if (Math.Abs(goalX - _drawX) < 0.5) _drawX = goalX;
        if (Math.Abs(goalTop - _drawTop) < 0.5) _drawTop = goalTop;
        var dst = new POINT { X = (int)Math.Round(_drawX - w / 2.0), Y = (int)Math.Round(_drawTop) };
        var size = new SIZE { CX = w, CY = h };
        var src = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 245, AlphaFormat = AC_SRC_ALPHA };
        UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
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
    }
}
