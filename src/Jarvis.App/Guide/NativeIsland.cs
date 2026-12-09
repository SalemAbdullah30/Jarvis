using System.Runtime.InteropServices;

namespace Jarvis.App;

/// <summary>Per-pixel-alpha drawing for the island (the mini HUD at the top of the screen).</summary>
internal static partial class Native
{
    public const uint WM_LBUTTONDOWN = 0x0201, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP_ISLAND = 0x0205, WM_CAPTURECHANGED = 0x0215;
    public const uint CS_DBLCLKS = 0x0008, SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002;
    public const uint ULW_ALPHA = 0x2;
    public const byte AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
    public const uint DIB_RGB_COLORS = 0;
    public const uint ANTIALIASED_QUALITY = 4;
    public const uint DT_CALCRECT = 0x400;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    /// <summary>Keeps a window out of screenshots and screen recordings (Windows 10 2004 and later).</summary>
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int CX; public int CY; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BLENDFUNCTION { public byte BlendOp; public byte BlendFlags; public byte SourceConstantAlpha; public byte AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screenDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src,
        uint key, ref BLENDFUNCTION blend, uint flags);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")] public static extern bool GdiFlush();

    public const uint CF_DIB = 8;
    public const uint GMEM_MOVEABLE = 0x0002;
    [DllImport("user32.dll")] public static extern bool EmptyClipboard();
    [DllImport("user32.dll")] public static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("kernel32.dll")] public static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] public static extern UIntPtr GlobalSize(IntPtr mem);
    [DllImport("kernel32.dll")] public static extern IntPtr GlobalFree(IntPtr mem);
    [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr GetCapture();

    // The notch: hover in and out, and files dropped on it (the owner's own drag; JARVIS never drags).
    public const uint WM_MOUSELEAVE = 0x02A3, WM_DROPFILES = 0x0233, TME_LEAVE = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT { public uint cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT track);
    [DllImport("shell32.dll")] public static extern void DragAcceptFiles(IntPtr hwnd, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint DragQueryFileW(IntPtr drop, uint index, char[]? file, uint size);
    [DllImport("shell32.dll")] public static extern void DragFinish(IntPtr drop);

    // The island's eyes: a thin strip of the screen read at half size (his own window is left out of the capture).
    public const int COLORONCOLOR_MODE = 3;
    public const uint SRCCOPY_ROP = 0x00CC0020;
    public const int VK_LBUTTON = 0x01;

    [DllImport("gdi32.dll")]
    public static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);

    [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);

    // His size follows each monitor's scaling (125%, 150%...).
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
