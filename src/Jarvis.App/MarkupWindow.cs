using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Everyday;

namespace Jarvis.App;

/// <summary>
/// A screenshot of one monitor, shown over the screen so boxes and arrows can be drawn on it with the mouse.
/// It never takes focus: the window is created not-activating and refuses activation on a click, so the app you
/// were in keeps the keyboard and nothing is clicked or typed for you. Only buttons. Done or right-click closes it.
/// </summary>
internal sealed class MarkupWindow : IDisposable
{
    private delegate IntPtr WinProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    private const uint WM_PAINT = 0x000F, WM_DESTROY = 0x0002, WM_MOUSEACTIVATE = 0x0021;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000;
    private const int SW_SHOWNOACTIVATE = 4, MA_NOACTIVATE = 3, MK_LBUTTON = 0x0001;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint InkColour = 0x004D48E5;   // COLORREF 0x00BBGGRR: the markup's red
    private const uint ButtonColour = 0x00262626;

    private static readonly Dictionary<IntPtr, MarkupWindow> Windows = [];
    private static readonly WinProc Proc = WindowProc; // kept alive: Windows calls it for the life of the process
    private static bool _classRegistered;
    private const string ClassName = "JarvisMarkup";

    private readonly byte[] _pixels;
    private readonly int _width, _height;
    private readonly Action<MarkupAction, byte[]> _onAction;
    private readonly Action _onClosed;
    private readonly MarkupBoard _board = new();
    private readonly IntPtr _hwnd;
    private IntPtr _baseDc, _baseBitmap, _oldBitmap;
    private bool _dragging, _closed;

    /// <param name="area">The monitor's rectangle on the desktop; the window sits exactly over it.</param>
    /// <param name="pixels">The screenshot, top-down BGRA, opaque.</param>
    /// <param name="onAction">Called with Save or Copy and the annotated pixels.</param>
    /// <param name="onClosed">Called once, when the window goes away.</param>
    public MarkupWindow(ScreenRect area, byte[] pixels, int width, int height, Action<MarkupAction, byte[]> onAction, Action onClosed, MarkupTool initialTool = MarkupTool.Box)
    {
        _pixels = pixels;
        _width = width;
        _height = height;
        _onAction = onAction;
        _onClosed = onClosed;
        _board.Tool = initialTool;
        RegisterClass();
        _hwnd = MarkupGdi.CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, "JARVIS markup", WS_POPUP,
            area.Left, area.Top, width, height, IntPtr.Zero, IntPtr.Zero, MarkupGdi.GetModuleHandleW(null), IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("Windows wouldn't open the markup window.");
        Windows[_hwnd] = this;
        BuildBase();
        MarkupGdi.ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
    }

    public bool IsOpen => !_closed;

    public void Close()
    {
        if (!_closed && _hwnd != IntPtr.Zero) MarkupGdi.DestroyWindow(_hwnd);
    }

    public void Dispose() => Close();

    private static void RegisterClass()
    {
        if (_classRegistered) return;
        var wc = new MarkupGdi.WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<MarkupGdi.WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
            hInstance = MarkupGdi.GetModuleHandleW(null),
            lpszClassName = ClassName,
        };
        MarkupGdi.RegisterClassExW(ref wc);
        _classRegistered = true; // if it was already registered, CreateWindow below will still work
    }

    private void BuildBase()
    {
        var header = new MarkupGdi.BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<MarkupGdi.BitmapInfoHeader>(),
            biWidth = _width,
            biHeight = -_height, // negative: top-down rows, the same order as the pixels
            biPlanes = 1,
            biBitCount = 32,
        };
        var screen = MarkupGdi.GetDC(IntPtr.Zero);
        IntPtr bits;
        try
        {
            _baseBitmap = MarkupGdi.CreateDIBSection(screen, ref header, 0, out bits, IntPtr.Zero, 0);
            _baseDc = MarkupGdi.CreateCompatibleDC(screen);
        }
        finally
        {
            MarkupGdi.ReleaseDC(IntPtr.Zero, screen);
        }
        if (_baseBitmap == IntPtr.Zero || _baseDc == IntPtr.Zero) throw new InvalidOperationException("Windows wouldn't give me memory for the screenshot.");
        Marshal.Copy(_pixels, 0, bits, _pixels.Length);
        _oldBitmap = MarkupGdi.SelectObject(_baseDc, _baseBitmap);
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Windows.TryGetValue(hwnd, out var window)) return window.OnMessage(msg, wParam, lParam);
        return MarkupGdi.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        var (x, y) = Point(lParam);
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_NOACTIVATE); // a click on the markup never takes focus
            case WM_PAINT:
                Paint();
                return IntPtr.Zero;
            case WM_LBUTTONDOWN:
                var action = Markup.HitToolbar(x, y);
                if (action != MarkupAction.None) Act(action);
                else
                {
                    _board.Begin(x, y);
                    _dragging = true;
                }
                Invalidate();
                return IntPtr.Zero;
            case WM_MOUSEMOVE:
                if (_dragging && (wParam.ToInt64() & MK_LBUTTON) != 0)
                {
                    _board.Drag(x, y);
                    Invalidate();
                }
                else if (_dragging)
                {
                    _dragging = false; // the button was let go outside the window
                    _board.Cancel();
                    Invalidate();
                }
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                if (_dragging)
                {
                    _dragging = false;
                    _board.Finish(x, y);
                    Invalidate();
                }
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                Close();
                return IntPtr.Zero;
            case WM_DESTROY:
                _closed = true;
                Windows.Remove(_hwnd);
                ReleaseGdi();
                _onClosed();
                return IntPtr.Zero;
            default:
                return MarkupGdi.DefWindowProcW(_hwnd, msg, wParam, lParam);
        }
    }

    private void Act(MarkupAction action)
    {
        switch (action)
        {
            case MarkupAction.Box: _board.Tool = MarkupTool.Box; break;
            case MarkupAction.Arrow: _board.Tool = MarkupTool.Arrow; break;
            case MarkupAction.Pen: _board.Tool = MarkupTool.Pen; break;
            case MarkupAction.Undo: _board.Undo(); break;
            case MarkupAction.Clear: _board.Clear(); break;
            case MarkupAction.Save:
            case MarkupAction.Copy:
                _onAction(action, Annotated());
                break;
            case MarkupAction.Done:
                Close();
                break;
        }
    }

    private byte[] Annotated()
    {
        var copy = (byte[])_pixels.Clone();
        Markup.Draw(copy, _width, _height, _board.Shapes);
        return copy;
    }

    private void Invalidate() => MarkupGdi.InvalidateRect(_hwnd, IntPtr.Zero, false);

    private void Paint()
    {
        var hdc = MarkupGdi.BeginPaint(_hwnd, out var ps);
        try
        {
            MarkupGdi.BitBlt(hdc, 0, 0, _width, _height, _baseDc, 0, 0, SRCCOPY);
            var pen = MarkupGdi.CreatePen(0, 4, InkColour);
            var oldPen = MarkupGdi.SelectObject(hdc, pen);
            var oldBrush = MarkupGdi.SelectObject(hdc, MarkupGdi.GetStockObject(5)); // hollow boxes
            foreach (var shape in _board.Shapes) DrawShape(hdc, shape);
            if (_board.Preview is { } preview) DrawShape(hdc, preview);
            MarkupGdi.SelectObject(hdc, oldBrush);
            MarkupGdi.SelectObject(hdc, oldPen);
            MarkupGdi.DeleteObject(pen);
            DrawToolbar(hdc);
        }
        finally
        {
            MarkupGdi.EndPaint(_hwnd, ref ps);
        }
    }

    private static void DrawShape(IntPtr hdc, MarkupShape s)
    {
        if (s.Tool == MarkupTool.Pen)
        {
            MarkupGdi.MoveToEx(hdc, s.X1, s.Y1, IntPtr.Zero);
            MarkupGdi.LineTo(hdc, s.X2, s.Y2);
            return;
        }
        if (s.Tool == MarkupTool.Box)
        {
            MarkupGdi.Rectangle(hdc, s.X1, s.Y1, s.X2, s.Y2);
            return;
        }
        MarkupGdi.MoveToEx(hdc, s.X1, s.Y1, IntPtr.Zero);
        MarkupGdi.LineTo(hdc, s.X2, s.Y2);
        var (left, right) = Markup.ArrowHead(s.X1, s.Y1, s.X2, s.Y2);
        MarkupGdi.MoveToEx(hdc, s.X2, s.Y2, IntPtr.Zero);
        MarkupGdi.LineTo(hdc, (int)Math.Round(left.X), (int)Math.Round(left.Y));
        MarkupGdi.MoveToEx(hdc, s.X2, s.Y2, IntPtr.Zero);
        MarkupGdi.LineTo(hdc, (int)Math.Round(right.X), (int)Math.Round(right.Y));
    }

    private void DrawToolbar(IntPtr hdc)
    {
        MarkupGdi.SetBkMode(hdc, 1); // transparent text
        MarkupGdi.SetTextColor(hdc, 0x00FFFFFF);
        foreach (var b in Markup.Buttons)
        {
            var chosen = b.Action == MarkupAction.Done
                || (b.Action == MarkupAction.Box && _board.Tool == MarkupTool.Box)
                || (b.Action == MarkupAction.Arrow && _board.Tool == MarkupTool.Arrow)
                || (b.Action == MarkupAction.Pen && _board.Tool == MarkupTool.Pen);
            var rect = new MarkupGdi.Rect { Left = b.X, Top = b.Y, Right = b.X + b.W, Bottom = b.Y + b.H };
            var brush = MarkupGdi.CreateSolidBrush(chosen ? InkColour : ButtonColour);
            MarkupGdi.FillRect(hdc, ref rect, brush);
            MarkupGdi.DeleteObject(brush);
            MarkupGdi.TextOutW(hdc, b.X + 16, b.Y + 9, b.Label, b.Label.Length);
        }
    }

    private void ReleaseGdi()
    {
        if (_baseDc != IntPtr.Zero)
        {
            MarkupGdi.SelectObject(_baseDc, _oldBitmap);
            MarkupGdi.DeleteDC(_baseDc);
            _baseDc = IntPtr.Zero;
        }
        if (_baseBitmap != IntPtr.Zero)
        {
            MarkupGdi.DeleteObject(_baseBitmap);
            _baseBitmap = IntPtr.Zero;
        }
    }

    /// <summary>The mouse position from a window message (signed 16-bit x and y, in the low and high words).</summary>
    private static (int X, int Y) Point(IntPtr lParam)
    {
        var v = lParam.ToInt64();
        return ((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    // Win32 for the markup and colour picker windows.
    internal static class MarkupGdi
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WndClassEx
        {
            public uint cbSize, style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BitmapInfoHeader
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PaintStruct
        {
            public IntPtr hdc;
            public int fErase;
            public Rect rcPaint;
            public int fRestore, fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WndClassEx wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string? name);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
        [DllImport("user32.dll")] public static extern IntPtr BeginPaint(IntPtr hwnd, out PaintStruct ps);
        [DllImport("user32.dll")] public static extern bool EndPaint(IntPtr hwnd, ref PaintStruct ps);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr dst, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, uint rop);
        [DllImport("gdi32.dll")] public static extern IntPtr CreatePen(int style, int width, uint colour);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateSolidBrush(uint colour);
        [DllImport("gdi32.dll")] public static extern bool StretchBlt(IntPtr dst, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, int srcWidth, int srcHeight, uint rop);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
        [DllImport("user32.dll")] public static extern IntPtr SetCursor(IntPtr cursor);
        [DllImport("gdi32.dll")] public static extern IntPtr GetStockObject(int obj);
        [DllImport("gdi32.dll")] public static extern bool Rectangle(IntPtr hdc, int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] public static extern bool MoveToEx(IntPtr hdc, int x, int y, IntPtr previous);
        [DllImport("gdi32.dll")] public static extern bool LineTo(IntPtr hdc, int x, int y);
        [DllImport("user32.dll")] public static extern int FillRect(IntPtr hdc, ref Rect rect, IntPtr brush);
        [DllImport("gdi32.dll")] public static extern int SetBkMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] public static extern uint SetTextColor(IntPtr hdc, uint colour);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool TextOutW(IntPtr hdc, int x, int y, string text, int length);
    }
}
