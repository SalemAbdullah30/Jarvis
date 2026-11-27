using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Everyday;

namespace Jarvis.App;

/// <summary>
/// The colour picker: a frozen picture of one monitor with a magnifier that follows the mouse. A click takes the
/// colour under the pointer; a right-click cancels. Like the markup window it never takes focus and sends no input.
/// </summary>
internal sealed class ColorLoupeWindow : IDisposable
{
    private delegate IntPtr WinProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_SETCURSOR = 0x0020, WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONUP = 0x0205;
    private const uint WM_PAINT = 0x000F, WM_DESTROY = 0x0002, WM_MOUSEACTIVATE = 0x0021;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000;
    private const int SW_SHOWNOACTIVATE = 4, MA_NOACTIVATE = 3, COLORONCOLOR = 3, HollowBrushStock = 5;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint PanelColour = 0x00262626;
    private const string ClassName = "JarvisColorLoupe";
    private static readonly IntPtr CrossCursor = new(32515); // IDC_CROSS
    private static readonly Dictionary<IntPtr, ColorLoupeWindow> Windows = [];
    private static readonly WinProc Proc = WindowProc; // kept alive: Windows calls it for the life of the process
    private static bool _classRegistered;

    private readonly byte[] _pixels;
    private readonly int _width, _height;
    private readonly Action<(byte R, byte G, byte B)?> _onPicked;
    private readonly IntPtr _hwnd;
    private IntPtr _baseDc, _baseBitmap, _oldBitmap;
    private (int X, int Y) _pointer;
    private bool _closed, _finished;

    /// <param name="area">The monitor's rectangle on the desktop; the window sits exactly over it.</param>
    /// <param name="pixels">The screenshot, top-down BGRA, opaque.</param>
    /// <param name="onPicked">Called once: the colour that was clicked, or null when cancelled or closed.</param>
    public ColorLoupeWindow(ScreenRect area, byte[] pixels, int width, int height, Action<(byte R, byte G, byte B)?> onPicked)
    {
        _pixels = pixels;
        _width = width;
        _height = height;
        _onPicked = onPicked;
        RegisterClass();
        _hwnd = MarkupWindow.MarkupGdi.CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, "JARVIS colour picker", WS_POPUP,
            area.Left, area.Top, width, height, IntPtr.Zero, IntPtr.Zero, MarkupWindow.MarkupGdi.GetModuleHandleW(null), IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("Windows wouldn't open the colour picker.");
        Windows[_hwnd] = this;
        BuildBase();
        _pointer = (width / 2, height / 2);
        MarkupWindow.MarkupGdi.ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
    }

    public bool IsOpen => !_closed;

    public void Close()
    {
        if (!_closed && _hwnd != IntPtr.Zero) MarkupWindow.MarkupGdi.DestroyWindow(_hwnd);
    }

    public void Dispose() => Close();

    private static void RegisterClass()
    {
        if (_classRegistered) return;
        var wc = new MarkupWindow.MarkupGdi.WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<MarkupWindow.MarkupGdi.WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
            hInstance = MarkupWindow.MarkupGdi.GetModuleHandleW(null),
            lpszClassName = ClassName,
        };
        MarkupWindow.MarkupGdi.RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private void BuildBase()
    {
        var header = new MarkupWindow.MarkupGdi.BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<MarkupWindow.MarkupGdi.BitmapInfoHeader>(),
            biWidth = _width,
            biHeight = -_height, // top-down rows, the same order as the pixels
            biPlanes = 1,
            biBitCount = 32,
        };
        var screen = MarkupWindow.MarkupGdi.GetDC(IntPtr.Zero);
        IntPtr bits;
        try
        {
            _baseBitmap = MarkupWindow.MarkupGdi.CreateDIBSection(screen, ref header, 0, out bits, IntPtr.Zero, 0);
            _baseDc = MarkupWindow.MarkupGdi.CreateCompatibleDC(screen);
        }
        finally
        {
            MarkupWindow.MarkupGdi.ReleaseDC(IntPtr.Zero, screen);
        }
        if (_baseBitmap == IntPtr.Zero || _baseDc == IntPtr.Zero) throw new InvalidOperationException("Windows wouldn't give me memory for the screenshot.");
        Marshal.Copy(_pixels, 0, bits, _pixels.Length);
        _oldBitmap = MarkupWindow.MarkupGdi.SelectObject(_baseDc, _baseBitmap);
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (Windows.TryGetValue(hwnd, out var window)) return window.OnMessage(msg, wParam, lParam);
        return MarkupWindow.MarkupGdi.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private IntPtr OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        var (x, y) = Point(lParam);
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_NOACTIVATE); // a click on the picker never takes focus
            case WM_SETCURSOR:
                MarkupWindow.MarkupGdi.SetCursor(MarkupWindow.MarkupGdi.LoadCursorW(IntPtr.Zero, CrossCursor));
                return new IntPtr(1);
            case WM_PAINT:
                Paint();
                return IntPtr.Zero;
            case WM_MOUSEMOVE:
                if (_pointer != (x, y))
                {
                    _pointer = (x, y);
                    Invalidate();
                }
                return IntPtr.Zero;
            case WM_LBUTTONDOWN:
                Finish(ColorLoupe.Sample(_pixels, _width, _height, x, y));
                Close();
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                Finish(null);
                Close();
                return IntPtr.Zero;
            case WM_DESTROY:
                _closed = true;
                Windows.Remove(_hwnd);
                ReleaseGdi();
                Finish(null); // closed by the timeout or the app: a cancel, unless a click already finished it
                return IntPtr.Zero;
            default:
                return MarkupWindow.MarkupGdi.DefWindowProcW(_hwnd, msg, wParam, lParam);
        }
    }

    private void Finish((byte R, byte G, byte B)? colour)
    {
        if (_finished) return;
        _finished = true;
        _onPicked(colour);
    }

    private void Invalidate() => MarkupWindow.MarkupGdi.InvalidateRect(_hwnd, IntPtr.Zero, false);

    private void Paint()
    {
        var hdc = MarkupWindow.MarkupGdi.BeginPaint(_hwnd, out var ps);
        try
        {
            MarkupWindow.MarkupGdi.BitBlt(hdc, 0, 0, _width, _height, _baseDc, 0, 0, SRCCOPY);
            var (left, top) = ColorLoupe.Place(_pointer.X, _pointer.Y, _width, _height);
            var cells = ColorLoupe.Cells;
            var cell = ColorLoupe.CellSize;

            // The magnified view: each pixel becomes a square, so the exact pixel is easy to aim at.
            MarkupWindow.MarkupGdi.SetStretchBltMode(hdc, COLORONCOLOR);
            MarkupWindow.MarkupGdi.StretchBlt(hdc, left, top, ColorLoupe.Size, ColorLoupe.Size,
                _baseDc, _pointer.X - cells / 2, _pointer.Y - cells / 2, cells, cells, SRCCOPY);

            // A white frame round the magnifier, and a white outline on the centre cell: the pixel that gets picked.
            var frame = MarkupWindow.MarkupGdi.CreatePen(0, 2, 0x00FFFFFF);
            var oldPen = MarkupWindow.MarkupGdi.SelectObject(hdc, frame);
            var oldBrush = MarkupWindow.MarkupGdi.SelectObject(hdc, MarkupWindow.MarkupGdi.GetStockObject(HollowBrushStock));
            MarkupWindow.MarkupGdi.Rectangle(hdc, left - 1, top - 1, left + ColorLoupe.Size + 1, top + ColorLoupe.Size + 1);
            var centreX = left + (cells / 2) * cell;
            var centreY = top + (cells / 2) * cell;
            MarkupWindow.MarkupGdi.Rectangle(hdc, centreX, centreY, centreX + cell, centreY + cell);
            MarkupWindow.MarkupGdi.SelectObject(hdc, oldBrush);
            MarkupWindow.MarkupGdi.SelectObject(hdc, oldPen);
            MarkupWindow.MarkupGdi.DeleteObject(frame);

            // The label under the magnifier: a swatch of the colour under the pointer, its hex code and a plain name.
            var (r, g, b) = ColorLoupe.Sample(_pixels, _width, _height, _pointer.X, _pointer.Y) ?? (0, 0, 0);
            var label = new MarkupWindow.MarkupGdi.Rect { Left = left, Top = top + ColorLoupe.Size, Right = left + ColorLoupe.Size, Bottom = top + ColorLoupe.Size + ColorLoupe.LabelHeight };
            var panel = MarkupWindow.MarkupGdi.CreateSolidBrush(PanelColour);
            MarkupWindow.MarkupGdi.FillRect(hdc, ref label, panel);
            MarkupWindow.MarkupGdi.DeleteObject(panel);
            var swatch = new MarkupWindow.MarkupGdi.Rect { Left = label.Left + 4, Top = label.Top + 4, Right = label.Left + 22, Bottom = label.Bottom - 4 };
            var swatchBrush = MarkupWindow.MarkupGdi.CreateSolidBrush((uint)(r | (g << 8) | (b << 16))); // COLORREF is 0x00BBGGRR
            MarkupWindow.MarkupGdi.FillRect(hdc, ref swatch, swatchBrush);
            MarkupWindow.MarkupGdi.DeleteObject(swatchBrush);
            var text = $"{ColorPick.Hex(r, g, b)}  {ColorPick.Name(r, g, b)}";
            MarkupWindow.MarkupGdi.SetBkMode(hdc, 1);
            MarkupWindow.MarkupGdi.SetTextColor(hdc, 0x00FFFFFF);
            MarkupWindow.MarkupGdi.TextOutW(hdc, label.Left + 28, label.Top + 5, text, text.Length);
        }
        finally
        {
            MarkupWindow.MarkupGdi.EndPaint(_hwnd, ref ps);
        }
    }

    private void ReleaseGdi()
    {
        if (_baseDc != IntPtr.Zero)
        {
            MarkupWindow.MarkupGdi.SelectObject(_baseDc, _oldBitmap);
            MarkupWindow.MarkupGdi.DeleteDC(_baseDc);
            _baseDc = IntPtr.Zero;
        }
        if (_baseBitmap != IntPtr.Zero)
        {
            MarkupWindow.MarkupGdi.DeleteObject(_baseBitmap);
            _baseBitmap = IntPtr.Zero;
        }
    }

    /// <summary>The mouse position from a window message (signed 16-bit x and y, in the low and high words).</summary>
    private static (int X, int Y) Point(IntPtr lParam)
    {
        var v = lParam.ToInt64();
        return ((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }
}
