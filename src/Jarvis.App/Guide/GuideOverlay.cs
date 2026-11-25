using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

public sealed record GuideStep(int Number, string Caption, string Detail, ScreenRect Target, bool CanDoIt, bool Approximate);

/// <summary>
/// The on-screen guide: a click-through layer that rings the target and draws a line to it, and a
/// small bubble with the step and its buttons (Do it for me, Next, close). Neither window ever takes
/// focus, so Salem keeps typing and clicking in his app. UI thread only.
/// </summary>
internal sealed class GuideOverlay : IDisposable
{
    private const uint Key = 0x00010001; // RGB(1,0,1): painted pixels in this colour are see-through
    private const int BubbleW = 420, BubbleH = 132;

    private readonly WndProc _layerProc, _bubbleProc;
    private readonly IntPtr _layer, _bubble;
    private readonly IntPtr _fontTitle, _fontText, _fontSmall;
    private readonly Action _onDoIt, _onNext, _onClose;
    private GuideStep? _step;
    private ScreenRect _virtual = new(0, 0, 0, 0);
    private ScreenRect _bubbleRect = new(0, 0, 0, 0);
    private RECT _btnDo, _btnNext, _btnClose;

    public GuideOverlay(Action onDoIt, Action onNext, Action onClose)
    {
        _onDoIt = onDoIt;
        _onNext = onNext;
        _onClose = onClose;
        _layerProc = LayerProc;
        _bubbleProc = BubbleProc;
        var instance = GetModuleHandleW(null);
        Register("JarvisGuideLayer", _layerProc, instance);
        Register("JarvisGuideBubble", _bubbleProc, instance);
        _layer = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            "JarvisGuideLayer", "JARVIS guide", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        SetLayeredWindowAttributes(_layer, Key, 0, LWA_COLORKEY);
        _bubble = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            "JarvisGuideBubble", "JARVIS guide step", WS_POPUP, 0, 0, BubbleW, BubbleH, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        SetLayeredWindowAttributes(_bubble, 0, 242, LWA_ALPHA);
        _fontTitle = CreateFontW(-21, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontText = CreateFontW(-15, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontSmall = CreateFontW(-12, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
    }

    public bool Visible => _step is not null;
    public GuideStep? Step => _step;

    public void Show(GuideStep step, IReadOnlyList<MonitorInfo> monitors)
    {
        _step = step;
        _virtual = new ScreenRect(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_XVIRTUALSCREEN) + GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN) + GetSystemMetrics(SM_CYVIRTUALSCREEN));

        // Bubble above the target when there's room on that monitor, otherwise below; never over it.
        var t = step.Target;
        var work = monitors.FirstOrDefault(m => t.Left >= m.Bounds.Left && t.Left < m.Bounds.Right && t.Top >= m.Bounds.Top && t.Top < m.Bounds.Bottom)?.Work
                   ?? monitors.FirstOrDefault()?.Work ?? _virtual;
        var x = Math.Clamp(t.Left + t.Width / 2 - BubbleW / 2 - 120, work.Left + 12, work.Right - BubbleW - 12);
        var above = t.Top - 150 - BubbleH;
        var y = above >= work.Top + 8 ? above : Math.Min(t.Bottom + 120, work.Bottom - BubbleH - 8);
        _bubbleRect = new ScreenRect(x, y, x + BubbleW, y + BubbleH);

        SetWindowPos(_layer, HWND_TOPMOST, _virtual.Left, _virtual.Top, _virtual.Width, _virtual.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        SetWindowPos(_bubble, HWND_TOPMOST, x, y, BubbleW, BubbleH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateRect(_layer, IntPtr.Zero, true);
        InvalidateRect(_bubble, IntPtr.Zero, true);
    }

    public void Hide()
    {
        _step = null;
        ShowWindow(_layer, SW_HIDE);
        ShowWindow(_bubble, SW_HIDE);
    }

    private IntPtr LayerProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != WM_PAINT) return DefWindowProcW(hwnd, msg, wParam, lParam);
        var dc = BeginPaint(hwnd, out var ps);
        try
        {
            var all = new RECT { Left = 0, Top = 0, Right = _virtual.Width, Bottom = _virtual.Height };
            var keyBrush = CreateSolidBrush(Key);
            FillRect(dc, ref all, keyBrush);
            DeleteObject(keyBrush);
            if (_step is { } step)
            {
                var colour = step.Approximate ? Rgb(255, 200, 69) : Rgb(58, 215, 255);
                var t = step.Target;
                int L(int v) => v - _virtual.Left;
                int T(int v) => v - _virtual.Top;
                var pen = CreatePen(PS_SOLID, 4, colour);
                var old = SelectObject(dc, pen);
                var hollow = SelectObject(dc, GetStockObject(5)); // NULL_BRUSH
                RoundRect(dc, L(t.Left) - 7, T(t.Top) - 7, L(t.Right) + 7, T(t.Bottom) + 7, 14, 14);
                // the line: from the bubble's lower edge to the top (or bottom) of the target
                var fromX = L(_bubbleRect.Left + BubbleW - 60);
                var fromY = _bubbleRect.Top < t.Top ? T(_bubbleRect.Bottom) : T(_bubbleRect.Top);
                var toX = L(t.Left + t.Width / 2);
                var toY = _bubbleRect.Top < t.Top ? T(t.Top) - 9 : T(t.Bottom) + 9;
                MoveToEx(dc, fromX, fromY, IntPtr.Zero);
                LineTo(dc, toX, toY);
                SelectObject(dc, hollow);
                var dot = CreateSolidBrush(colour);
                var oldBrush = SelectObject(dc, dot);
                Ellipse(dc, toX - 7, toY - 7, toX + 7, toY + 7);
                Ellipse(dc, fromX - 5, fromY - 5, fromX + 5, fromY + 5);
                SelectObject(dc, oldBrush);
                DeleteObject(dot);
                SelectObject(dc, old);
                DeleteObject(pen);
            }
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
        return IntPtr.Zero;
    }

    private IntPtr BubbleProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE; // clicking the bubble never takes focus from Salem's app
            case WM_SETCURSOR:
                SetCursor(LoadCursorW(IntPtr.Zero, IDC_HAND));
                return 1;
            case WM_LBUTTONUP:
                var x = (short)((long)lParam & 0xFFFF);
                var y = (short)(((long)lParam >> 16) & 0xFFFF);
                if (Inside(_btnClose, x, y)) _onClose();
                else if (_step?.CanDoIt == true && Inside(_btnDo, x, y)) _onDoIt();
                else if (Inside(_btnNext, x, y)) _onNext();
                return IntPtr.Zero;
            case WM_PAINT:
                PaintBubble(hwnd);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void PaintBubble(IntPtr hwnd)
    {
        var dc = BeginPaint(hwnd, out var ps);
        try
        {
            var all = new RECT { Left = 0, Top = 0, Right = BubbleW, Bottom = BubbleH };
            var bg = CreateSolidBrush(Rgb(8, 18, 28));
            FillRect(dc, ref all, bg);
            DeleteObject(bg);
            var accent = _step?.Approximate == true ? Rgb(255, 200, 69) : Rgb(58, 215, 255);
            var border = CreatePen(PS_SOLID, 2, accent);
            var oldPen = SelectObject(dc, border);
            var oldBrush = SelectObject(dc, GetStockObject(5));
            RoundRect(dc, 1, 1, BubbleW - 1, BubbleH - 1, 16, 16);
            SetBkMode(dc, TRANSPARENT);
            if (_step is { } step)
            {
                SelectObject(dc, _fontSmall);
                SetTextColor(dc, accent);
                var r = new RECT { Left = 16, Top = 10, Right = BubbleW - 40, Bottom = 28 };
                DrawTextW(dc, step.Approximate ? $"STEP {step.Number} · APPROXIMATE" : $"STEP {step.Number}", -1, ref r, DT_LEFT | DT_SINGLELINE | DT_NOPREFIX);
                SelectObject(dc, _fontTitle);
                SetTextColor(dc, Rgb(236, 246, 252));
                r = new RECT { Left = 16, Top = 28, Right = BubbleW - 16, Bottom = 58 };
                DrawTextW(dc, step.Caption, -1, ref r, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
                SelectObject(dc, _fontText);
                SetTextColor(dc, Rgb(140, 165, 182));
                r = new RECT { Left = 16, Top = 58, Right = BubbleW - 16, Bottom = 82 };
                DrawTextW(dc, step.Detail, -1, ref r, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);

                _btnDo = step.CanDoIt ? new RECT { Left = 16, Top = 92, Right = 156, Bottom = 120 } : default;
                _btnNext = step.CanDoIt ? new RECT { Left = 166, Top = 92, Right = 246, Bottom = 120 } : new RECT { Left = 16, Top = 92, Right = 96, Bottom = 120 };
                if (step.CanDoIt) Button(dc, _btnDo, "Do it for me", accent, filled: true);
                Button(dc, _btnNext, "Next", accent, filled: false);
            }
            _btnClose = new RECT { Left = BubbleW - 34, Top = 8, Right = BubbleW - 10, Bottom = 32 };
            SelectObject(dc, _fontText);
            SetTextColor(dc, Rgb(140, 165, 182));
            var c = _btnClose;
            DrawTextW(dc, "✕", -1, ref c, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
            SelectObject(dc, oldBrush);
            SelectObject(dc, oldPen);
            DeleteObject(border);
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    private void Button(IntPtr dc, RECT r, string text, uint accent, bool filled)
    {
        var pen = CreatePen(PS_SOLID, 1, accent);
        var brush = filled ? CreateSolidBrush(accent) : GetStockObject(5);
        var oldPen = SelectObject(dc, pen);
        var oldBrush = SelectObject(dc, brush);
        RoundRect(dc, r.Left, r.Top, r.Right, r.Bottom, 10, 10);
        SelectObject(dc, _fontSmall);
        SetTextColor(dc, filled ? Rgb(3, 16, 24) : accent);
        var t = r;
        DrawTextW(dc, text, -1, ref t, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        SelectObject(dc, oldBrush);
        SelectObject(dc, oldPen);
        DeleteObject(pen);
        if (filled) DeleteObject(brush);
    }

    private static bool Inside(RECT r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    private static void Register(string name, WndProc proc, IntPtr instance)
    {
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
            hInstance = instance,
            lpszClassName = name,
        };
        RegisterClassExW(ref wc);
    }

    public void Dispose()
    {
        Hide();
        DestroyWindow(_layer);
        DestroyWindow(_bubble);
        DeleteObject(_fontTitle);
        DeleteObject(_fontText);
        DeleteObject(_fontSmall);
    }
}
