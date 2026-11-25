using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Screen;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>Screenshots (for the local vision model only) and the clipboard text. Read-only.</summary>
internal static class ScreenTools
{
    /// <summary>The pixels of a screen area as a PNG (longer side at most 1280 px).</summary>
    public static byte[]? Capture(ScreenRect area)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, area.Width, area.Height);
        var old = SelectObject(mem, bitmap);
        try
        {
            if (!BitBlt(mem, 0, 0, area.Width, area.Height, screen, area.Left, area.Top, SRCCOPY | CAPTUREBLT)) return null;
            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = area.Width, biHeight = -area.Height, // top-down
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            };
            var pixels = new byte[area.Width * area.Height * 4];
            SelectObject(mem, old);
            if (GetDIBits(mem, bitmap, 0, (uint)area.Height, pixels, ref header, 0) == 0) return null;
            return Png.Encode(pixels, area.Width, area.Height);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(bitmap);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static string? ClipboardText()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
                    var handle = GetClipboardData(CF_UNICODETEXT);
                    if (handle == IntPtr.Zero) return null;
                    var ptr = GlobalLock(handle);
                    try
                    {
                        return ptr == IntPtr.Zero ? null : Marshal.PtrToStringUni(ptr);
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(60); // another app has it open for a moment
        }
        return null;
    }
}
