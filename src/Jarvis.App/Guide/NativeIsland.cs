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
    [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr GetCapture();
}
