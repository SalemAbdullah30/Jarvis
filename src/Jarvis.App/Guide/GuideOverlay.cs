using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <param name="Heading">The island's top line, e.g. "Stop recording in OBS · step 1". Null: "Step 1".</param>
/// <param name="Single">One thing to look at (no "next"): "thank you" is the only way on.</param>
public sealed record GuideStep(int Number, string Caption, string Detail, ScreenRect Target, bool CanDoIt, bool Approximate,
    string? Heading = null, bool Single = false);

/// <summary>
/// The on-screen guide. The island (mini HUD) moves next to the thing to click and shows the step;
/// this layer draws a live, flowing arrow from the island to it and a soft ripple on the spot — no
/// boxes. The layer is click-through and never takes focus, so the owner clicks the real control
/// himself (or taps the island: "Do it for me"). It follows the target if the window moves, and it's
/// kept out of screenshots. UI thread only.
/// </summary>
internal sealed class GuideOverlay : IDisposable
{
    private static readonly UIntPtr FrameTimer = 11;
    private const int Pad = 48;

    private readonly WndProc _proc;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _memDc;
    private readonly IntPtr _font, _fontSmall;
    private readonly Action _onDoIt, _onClose;
    private readonly Func<Island?> _island;
    private IntPtr _bitmap, _bits;
    private int _bufW, _bufH;
    private GuideStep? _step;
    private ScreenRect _target = new(0, 0, 0, 0);
    private long _frame;
    private IReadOnlyList<MonitorInfo> _monitors = [];

    /// <summary>Is the rectangle on one of the monitors? (Minimized windows report positions far off screen.)</summary>
    private bool OnScreen(ScreenRect r) =>
        r.Width > 0 && r.Height > 0 && r.Width < 8000 && r.Height < 8000 &&
        (_monitors.Count == 0 || _monitors.Any(m => r.Right > m.Bounds.Left && r.Left < m.Bounds.Right && r.Bottom > m.Bounds.Top && r.Top < m.Bounds.Bottom));

    public GuideOverlay(Action onDoIt, Action onNext, Action onClose, Func<Island?> island)
    {
        _ = onNext; // "next" is said, not clicked: the bubble with buttons is gone
        _onDoIt = onDoIt;
        _onClose = onClose;
        _island = island;
        _proc = Proc;
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = instance, lpszClassName = "JarvisGuideArrow" };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            "JarvisGuideArrow", "JARVIS guide", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        var screen = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screen);
        ReleaseDC(IntPtr.Zero, screen);
        _font = CreateFontW(-16, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
        _fontSmall = CreateFontW(-11, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, ANTIALIASED_QUALITY, 0, "Segoe UI");
        SetBkMode(_memDc, TRANSPARENT);
    }

    public bool Visible => _step is not null;
    public GuideStep? Step => _step;

    public void Show(GuideStep step, IReadOnlyList<MonitorInfo> monitors)
    {
        _monitors = monitors;
        if (!OnScreen(step.Target)) return; // e.g. a minimized window's button, parked at -32000
        _step = step;
        _target = step.Target;
        var island = _island();
        // The way out is always on screen: tap (do it), "next", and "thank you" (that's it, go back).
        var chips = new List<string>();
        if (step.CanDoIt) chips.Add("tap: do it");
        if (!step.Single) chips.Add("\"next\"");
        chips.Add("\"thank you\"");
        island?.Guide(step.Heading ?? $"Step {step.Number}", step.Caption, chips, step.Target, monitors, _onDoIt, _onClose);
        ShowWindow(_hwnd, SW_SHOWNA);
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE);
        SetTimer(_hwnd, FrameTimer, 33, IntPtr.Zero);
        try
        {
            Render();
        }
        catch (Exception)
        {
            Hide(); // as in the timer: a drawing problem hides the arrow, it never fails the request
            throw;
        }
    }

    /// <summary>The target moved (window dragged, page scrolled): the arrow follows.</summary>
    public void MoveTarget(ScreenRect target)
    {
        if (_step is null || !OnScreen(target)) return;
        _target = target;
        _island()?.GuideTarget(target);
    }

    public void Hide()
    {
        if (_step is null) return;
        _step = null;
        KillTimer(_hwnd, FrameTimer);
        ShowWindow(_hwnd, SW_HIDE);
        _island()?.EndGuide();
    }

    private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TIMER && wParam == (IntPtr)FrameTimer)
        {
            try
            {
                Render();
            }
            catch (Exception)
            {
                Hide(); // a drawing problem must never take JARVIS down; the guide just disappears
            }
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    // ------------------------------------------------------------ drawing

    private unsafe void Render()
    {
        if (_step is null) return;
        _frame++;
        var t = _target;
        var island = _island()?.GuideRect;
        // Where the arrow starts: the island's edge facing the target, or (no island) a point above it.
        double sx, sy;
        var tcx = (t.Left + t.Right) / 2.0;
        var tcy = (t.Top + t.Bottom) / 2.0;
        if (island is { } r)
        {
            sx = Jarvis.Core.Hud.GuideArrow.StartX(tcx, r.Left, r.Right);
            sy = tcy < r.Top ? r.Top - 2 : r.Bottom + 2;
        }
        else
        {
            sx = tcx - 140;
            sy = t.Top - 120;
        }
        // Where it ends: just outside the target, on the side facing the start.
        var (ex, ey) = EdgePoint(t, sx, sy, 7);

        var left = (int)Math.Min(Math.Min(sx, ex), t.Left) - Pad;
        var top = (int)Math.Min(Math.Min(sy, ey), t.Top) - Pad;
        var right = (int)Math.Max(Math.Max(sx, ex), t.Right) + Pad;
        var bottom = (int)Math.Max(Math.Max(sy, ey), t.Bottom) + Pad;
        if (island is null) { left = Math.Min(left, (int)sx - 200); top = Math.Min(top, (int)sy - 70); right = Math.Max(right, (int)sx + 200); }
        // Keep the layer within the screens (and a sane size) whatever the coordinates say.
        var vx = GetSystemMetrics(SM_XVIRTUALSCREEN); var vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        left = Math.Max(left, vx); top = Math.Max(top, vy);
        right = Math.Min(right, vx + GetSystemMetrics(SM_CXVIRTUALSCREEN)); bottom = Math.Min(bottom, vy + GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var w = Math.Clamp(right - left, 1, 7680);
        var h = Math.Clamp(bottom - top, 1, 4320);
        EnsureBuffer(w, h);
        if (_bits == IntPtr.Zero) return;
        var px = (uint*)_bits;
        new Span<uint>(px, _bufW * _bufH).Clear();

        var (ar, ag, ab) = ((byte)90, (byte)220, (byte)255);
        // the spot: two soft ripples growing out of the target's centre
        var radius = Math.Max(14, Math.Min(46, Math.Max(t.Width, t.Height) / 2.0 + 6));
        for (var k = 0; k < 2; k++)
        {
            var phase = (_frame * 0.035 + k * 0.5) % 1.0;
            var rr = radius * (0.7 + phase * 0.9);
            var alpha = (1 - phase) * 0.85;
            Ring(px, w, h, tcx - left, tcy - top, rr, 2.2, ar, ag, ab, alpha);
        }
        Disc(px, w, h, tcx - left, tcy - top, 4.5, ar, ag, ab, 0.9);

        // the arrow: a gentle curve, dashes flowing toward the target, a glow, an arrowhead
        var dx = ex - sx; var dy = ey - sy;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len > 12)
        {
            var nx = -dy / len; var ny = dx / len;
            var bend = Math.Min(80, len * 0.18) * (dx >= 0 ? 1 : -1);
            var cx = (sx + ex) / 2 + nx * bend; var cy = (sy + ey) / 2 + ny * bend;
            var steps = (int)(len * 1.2);
            var flow = _frame * 1.6;
            double travelled = 0, lx = sx, ly = sy;
            for (var i = 0; i <= steps - 10; i++)
            {
                var u = i / (double)steps;
                var x = (1 - u) * (1 - u) * sx + 2 * (1 - u) * u * cx + u * u * ex;
                var y = (1 - u) * (1 - u) * sy + 2 * (1 - u) * u * cy + u * u * ey;
                travelled += Math.Sqrt((x - lx) * (x - lx) + (y - ly) * (y - ly));
                lx = x; ly = y;
                if (i % 3 == 0) Disc(px, w, h, x - left, y - top, 4.5, ar, ag, ab, 0.12); // glow
                if ((travelled - flow) % 22 is var d && (d < 0 ? d + 22 : d) < 13)
                    Disc(px, w, h, x - left, y - top, 2.1, ar, ag, ab, 0.95);
            }
            // arrowhead along the curve's last direction
            var tx = ex - cx; var ty = ey - cy;
            var tl = Math.Sqrt(tx * tx + ty * ty);
            if (tl > 0.1) { tx /= tl; ty /= tl; }
            var pulse = 1 + 0.12 * Math.Sin(_frame * 0.2);
            Triangle(px, w, h,
                ex - left, ey - top,
                ex - left - tx * 16 * pulse + ty * 8 * pulse, ey - top - ty * 16 * pulse - tx * 8 * pulse,
                ex - left - tx * 16 * pulse - ty * 8 * pulse, ey - top - ty * 16 * pulse + tx * 8 * pulse,
                ar, ag, ab);
        }

        if (island is null) Caption(px, w, h, sx - left, sy - top);

        var dst = new POINT { X = left, Y = top };
        var size = new SIZE { CX = w, CY = h };
        var src = new POINT();
        var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
        UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
    }

    /// <summary>Without the island: the step's text in a small dark pill where the arrow starts.</summary>
    private unsafe void Caption(uint* px, int w, int h, double x, double y)
    {
        var text = _step!.Caption;
        var cw = Math.Min(Math.Min(380, 40 + text.Length * 9), w);
        var l = (int)Math.Clamp(x - cw / 2.0, 0, Math.Max(0, w - cw));
        var tp = (int)Math.Clamp(y - 44, 0, Math.Max(0, h - 40));
        for (var yy = tp; yy < Math.Min(tp + 40, h); yy++)
            for (var xx = l; xx < l + cw; xx++)
                px[yy * _bufW + xx] = 0xF00A0E14;
        GdiFlush();
        SelectObject(_memDc, _font);
        SetTextColor(_memDc, Rgb(236, 246, 252));
        var rect = new RECT { Left = l + 10, Top = tp, Right = l + cw - 10, Bottom = tp + 40 };
        DrawTextW(_memDc, text, -1, ref rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
        GdiFlush();
        for (var yy = tp; yy < tp + 40; yy++)
            for (var xx = l; xx < l + cw; xx++)
                px[yy * _bufW + xx] |= 0xF0000000;
    }

    private static (double X, double Y) EdgePoint(ScreenRect t, double fromX, double fromY, double gap)
    {
        var cx = (t.Left + t.Right) / 2.0; var cy = (t.Top + t.Bottom) / 2.0;
        var dx = fromX - cx; var dy = fromY - cy;
        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01) return (cx, t.Top - gap);
        var hw = t.Width / 2.0 + gap; var hh = t.Height / 2.0 + gap;
        var scale = Math.Min(Math.Abs(dx) > 0.01 ? hw / Math.Abs(dx) : double.MaxValue, Math.Abs(dy) > 0.01 ? hh / Math.Abs(dy) : double.MaxValue);
        return (cx + dx * scale, cy + dy * scale);
    }

    private void EnsureBuffer(int w, int h)
    {
        if (w <= _bufW && h <= _bufH && _bitmap != IntPtr.Zero && _bits != IntPtr.Zero) return;
        var newW = Math.Max(w, _bufW);
        var newH = Math.Max(h, _bufH);
        var info = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = newW, biHeight = -newH, biPlanes = 1, biBitCount = 32 };
        var bitmap = CreateDIBSection(_memDc, ref info, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return; // keep the old buffer; this frame is skipped
        SelectObject(_memDc, bitmap); // deselects the old one so it can be deleted
        if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
        (_bitmap, _bits, _bufW, _bufH) = (bitmap, bits, newW, newH);
    }

    /// <summary>Premultiplied "over" blend of one colour at a coverage.</summary>
    private unsafe void Blend(uint* px, int w, int h, int x, int y, byte r, byte g, byte b, double a)
    {
        if (x < 0 || y < 0 || x >= w || y >= h || a <= 0.003) return;
        a = Math.Min(1, a);
        var i = y * _bufW + x;
        var d = px[i];
        double da = d >> 24, dr = (d >> 16) & 0xFF, dg = (d >> 8) & 0xFF, db = d & 0xFF;
        var oa = a * 255 + da * (1 - a);
        var or = r * a + dr * (1 - a);
        var og = g * a + dg * (1 - a);
        var ob = b * a + db * (1 - a);
        px[i] = ((uint)oa << 24) | ((uint)or << 16) | ((uint)og << 8) | (uint)ob;
    }

    private unsafe void Disc(uint* px, int w, int h, double cx, double cy, double radius, byte r, byte g, byte b, double alpha)
    {
        for (var y = (int)(cy - radius - 1); y <= (int)(cy + radius + 1); y++)
            for (var x = (int)(cx - radius - 1); x <= (int)(cx + radius + 1); x++)
            {
                var d = Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy));
                var cover = Math.Clamp(radius + 0.5 - d, 0, 1);
                if (cover > 0) Blend(px, w, h, x, y, r, g, b, cover * alpha);
            }
    }

    private unsafe void Ring(uint* px, int w, int h, double cx, double cy, double radius, double thick, byte r, byte g, byte b, double alpha)
    {
        var outer = radius + thick;
        for (var y = (int)(cy - outer - 1); y <= (int)(cy + outer + 1); y++)
            for (var x = (int)(cx - outer - 1); x <= (int)(cx + outer + 1); x++)
            {
                var d = Math.Abs(Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy)) - radius);
                var cover = Math.Clamp(thick / 2 + 0.5 - d, 0, 1);
                if (cover > 0) Blend(px, w, h, x, y, r, g, b, cover * alpha);
            }
    }

    private unsafe void Triangle(uint* px, int w, int h, double x0, double y0, double x1, double y1, double x2, double y2, byte r, byte g, byte b)
    {
        var minX = (int)Math.Floor(Math.Min(x0, Math.Min(x1, x2))) - 1; var maxX = (int)Math.Ceiling(Math.Max(x0, Math.Max(x1, x2))) + 1;
        var minY = (int)Math.Floor(Math.Min(y0, Math.Min(y1, y2))) - 1; var maxY = (int)Math.Ceiling(Math.Max(y0, Math.Max(y1, y2))) + 1;
        static double Edge(double ax, double ay, double bx, double by, double px, double py)
        {
            var ex = bx - ax; var ey = by - ay;
            var l = Math.Sqrt(ex * ex + ey * ey);
            return l < 1e-6 ? 0 : ((px - ax) * ey - (py - ay) * ex) / l;
        }
        var sign = Edge(x0, y0, x1, y1, x2, y2) > 0 ? 1 : -1;
        for (var y = minY; y <= maxY; y++)
            for (var x = minX; x <= maxX; x++)
            {
                var cxp = x + 0.5; var cyp = y + 0.5;
                var d = Math.Min(sign * Edge(x0, y0, x1, y1, cxp, cyp), Math.Min(sign * Edge(x1, y1, x2, y2, cxp, cyp), sign * Edge(x2, y2, x0, y0, cxp, cyp)));
                var cover = Math.Clamp(d + 0.5, 0, 1);
                if (cover > 0) Blend(px, w, h, x, y, r, g, b, cover);
            }
    }

    public void Dispose()
    {
        KillTimer(_hwnd, FrameTimer);
        DestroyWindow(_hwnd);
        DeleteDC(_memDc);
        if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
        DeleteObject(_font);
        DeleteObject(_fontSmall);
    }
}
