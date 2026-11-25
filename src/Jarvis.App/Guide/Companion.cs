using System.Runtime.InteropServices;
using System.Text.Json;
using Jarvis.Core.Desktop;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>
/// The mini HUD: a small native panel in a screen corner with the orb, what JARVIS is doing, his last
/// answer (or the current guide step) and Talk / Stop / HUD buttons. Drawn with plain GDI (almost no
/// memory), never takes focus, can be dragged, and hides itself during games and full-screen video.
/// </summary>
internal sealed class Companion : IDisposable
{
    private const int W = 380, H = 84;
    private const uint WM_NCHITTEST = 0x0084, WM_EXITSIZEMOVE = 0x0232, WM_RBUTTONUP = 0x0205;
    private const int HTCAPTION = 2, HTCLIENT = 1;
    private static readonly UIntPtr PulseTimer = 7;

    private readonly WndProc _proc;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _fontBold, _fontSmall;
    private readonly string _positionFile;
    private readonly Action _talk, _stop, _hud;
    private string _state = "ready", _line1 = "Ready", _line2 = "";
    private string? _note;
    private bool _wanted = true, _shown;
    private int _pulse;
    private RECT _orb, _bTalk, _bStop, _bHud;

    public Companion(string positionFile, Action talk, Action stop, Action hud)
    {
        _positionFile = positionFile;
        _talk = talk;
        _stop = stop;
        _hud = hud;
        _proc = Proc;
        var instance = GetModuleHandleW(null);
        var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = instance, lpszClassName = "JarvisMiniHud" };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, "JarvisMiniHud", "JARVIS mini HUD",
            WS_POPUP, 0, 0, W, H, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        SetLayeredWindowAttributes(_hwnd, 0, 236, LWA_ALPHA);
        SetWindowRgn(_hwnd, CreateRoundRectRgn(0, 0, W + 1, H + 1, 22, 22), true);
        _fontBold = CreateFontW(-16, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _fontSmall = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        _orb = new RECT { Left = 14, Top = 14, Right = 70, Bottom = 70 };
        _bTalk = new RECT { Left = W - 66, Top = 8, Right = W - 10, Bottom = 30 };
        _bStop = new RECT { Left = W - 66, Top = 31, Right = W - 10, Bottom = 53 };
        _bHud = new RECT { Left = W - 66, Top = 54, Right = W - 10, Bottom = 76 };
    }

    public bool Wanted { get => _wanted; set { _wanted = value; } }

    public void Update(string state, string line1, string line2)
    {
        if (state == _state && line1 == _line1 && line2 == _line2) return; // nothing new: no repaint
        var animate = state is "listening" or "thinking" or "speaking";
        if (animate && _state is not ("listening" or "thinking" or "speaking")) SetTimer(_hwnd, PulseTimer, 90, IntPtr.Zero);
        if (!animate) KillTimer(_hwnd, PulseTimer);
        (_state, _line1, _line2) = (state, line1, line2);
        if (_shown) InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    /// <summary>The current guide step (or null to show the last answer again).</summary>
    public void Note(string? note)
    {
        _note = note;
        if (_shown) InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    /// <summary>Shows or hides it: hidden if Salem hid it, while gaming, or when something is full screen.</summary>
    public void Refresh(bool gaming, IReadOnlyList<MonitorInfo> monitors)
    {
        var show = _wanted && !gaming && !FullScreenInFront(monitors);
        if (show == _shown) return;
        _shown = show;
        if (show)
        {
            var (x, y) = Position(monitors);
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, W, H, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        else
        {
            ShowWindow(_hwnd, SW_HIDE);
            KillTimer(_hwnd, PulseTimer);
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

    private (int X, int Y) Position(IReadOnlyList<MonitorInfo> monitors)
    {
        try
        {
            if (File.Exists(_positionFile) && JsonSerializer.Deserialize<int[]>(File.ReadAllText(_positionFile)) is [var x, var y]
                && monitors.Any(m => x >= m.Bounds.Left - 20 && x < m.Bounds.Right - 40 && y >= m.Bounds.Top - 20 && y < m.Bounds.Bottom - 40))
                return (x, y);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
        }
        var work = (monitors.FirstOrDefault(m => m.Primary) ?? monitors[0]).Work;
        return (work.Right - W - 16, work.Bottom - H - 16);
    }

    private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;
            case WM_NCHITTEST:
                var p = new POINT { X = (short)((long)lParam & 0xFFFF), Y = (short)(((long)lParam >> 16) & 0xFFFF) };
                ScreenToClient(hwnd, ref p);
                return Inside(_orb, p) || Inside(_bTalk, p) || Inside(_bStop, p) || Inside(_bHud, p) ? HTCLIENT : HTCAPTION; // drag anywhere else
            case WM_LBUTTONUP:
                var c = new POINT { X = (short)((long)lParam & 0xFFFF), Y = (short)(((long)lParam >> 16) & 0xFFFF) };
                if (Inside(_orb, c) || Inside(_bTalk, c)) _talk();
                else if (Inside(_bStop, c)) _stop();
                else if (Inside(_bHud, c)) _hud();
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                _wanted = false;
                _shown = false;
                ShowWindow(hwnd, SW_HIDE);
                return IntPtr.Zero;
            case WM_EXITSIZEMOVE:
                GetWindowRect(hwnd, out var r);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_positionFile)!);
                    File.WriteAllText(_positionFile, JsonSerializer.Serialize(new[] { r.Left, r.Top }));
                }
                catch (IOException)
                {
                }
                return IntPtr.Zero;
            case WM_TIMER when wParam == (IntPtr)PulseTimer:
                _pulse++;
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;
            case WM_PAINT:
                Paint(hwnd);
                return IntPtr.Zero;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void Paint(IntPtr hwnd)
    {
        var dc = BeginPaint(hwnd, out var ps);
        try
        {
            var all = new RECT { Left = 0, Top = 0, Right = W, Bottom = H };
            var bg = CreateSolidBrush(Rgb(7, 16, 25));
            FillRect(dc, ref all, bg);
            DeleteObject(bg);
            var (r, g, b) = _state switch
            {
                "listening" => (255, 122, 61),
                "thinking" => (255, 200, 69),
                "paused" => (125, 151, 168),
                _ => (58, 215, 255),
            };
            var accent = Rgb(r, g, b);
            var border = CreatePen(PS_SOLID, 1, Rgb(r / 3, g / 3, b / 3));
            var oldPen = SelectObject(dc, border);
            var oldBrush = SelectObject(dc, GetStockObject(5));
            RoundRect(dc, 0, 0, W, H, 22, 22);

            // the orb: core, plus a ring that breathes while listening, thinking or speaking
            var wave = _state is "listening" or "thinking" or "speaking" ? (int)(Math.Sin(_pulse * 0.45) * 3) : 0;
            var ring = CreatePen(PS_SOLID, 2, accent);
            SelectObject(dc, ring);
            Ellipse(dc, _orb.Left - wave, _orb.Top - wave, _orb.Right + wave, _orb.Bottom + wave);
            var core = CreateSolidBrush(accent);
            SelectObject(dc, core);
            Ellipse(dc, _orb.Left + 14, _orb.Top + 14, _orb.Right - 14, _orb.Bottom - 14);
            var glow = CreateSolidBrush(Rgb(240, 252, 255));
            SelectObject(dc, glow);
            Ellipse(dc, _orb.Left + 22, _orb.Top + 22, _orb.Right - 22, _orb.Bottom - 22);

            SetBkMode(dc, TRANSPARENT);
            SelectObject(dc, _fontBold);
            SetTextColor(dc, accent);
            var t = new RECT { Left = 82, Top = 14, Right = W - 74, Bottom = 36 };
            DrawTextW(dc, _line1, -1, ref t, DT_LEFT | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
            SelectObject(dc, _fontSmall);
            SetTextColor(dc, Rgb(196, 220, 232));
            t = new RECT { Left = 82, Top = 38, Right = W - 74, Bottom = 76 };
            DrawTextW(dc, _note ?? _line2, -1, ref t, DT_LEFT | DT_WORDBREAK | DT_END_ELLIPSIS | DT_NOPREFIX);

            SelectObject(dc, oldBrush);
            SelectObject(dc, oldPen);
            foreach (var (rect, label) in new[] { (_bTalk, "Talk"), (_bStop, "Stop"), (_bHud, "HUD") })
            {
                var pen = CreatePen(PS_SOLID, 1, Rgb(r / 2, g / 2, b / 2));
                var op = SelectObject(dc, pen);
                var ob = SelectObject(dc, GetStockObject(5));
                RoundRect(dc, rect.Left, rect.Top, rect.Right, rect.Bottom, 8, 8);
                SetTextColor(dc, accent);
                var lr = rect;
                DrawTextW(dc, label, -1, ref lr, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
                SelectObject(dc, ob);
                SelectObject(dc, op);
                DeleteObject(pen);
            }
            DeleteObject(border);
            DeleteObject(ring);
            DeleteObject(core);
            DeleteObject(glow);
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    private static bool Inside(RECT r, POINT p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    public void Dispose()
    {
        KillTimer(_hwnd, PulseTimer);
        DestroyWindow(_hwnd);
        DeleteObject(_fontBold);
        DeleteObject(_fontSmall);
    }
}
