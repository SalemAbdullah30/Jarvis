using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Screen;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>Screenshots (for the local vision model only) and the clipboard text. Read-only.</summary>
internal static class ScreenTools
{
    /// <summary>The pixels of a screen area as a PNG (longer side at most 1280 px).</summary>
    public static byte[]? Capture(ScreenRect area) => Grab(area) is { } g ? Png.Encode(g.Pixels, g.Width, g.Height) : null;

    /// <summary>A screenshot at full size: PNG plus the raw pixels (for the clipboard).</summary>
    public static (byte[] Png, byte[] Pixels, int Width, int Height)? Screenshot(ScreenRect area)
    {
        if (Grab(area) is not { } g) return null;
        return (Png.Encode(g.Pixels, g.Width, g.Height, maxSide: 4096), g.Pixels, g.Width, g.Height);
    }

    /// <summary>Top-down BGRA pixels of a screen area, fully opaque (for OCR).</summary>
    public static (byte[] Pixels, int Width, int Height)? Pixels(ScreenRect area)
    {
        if (Grab(area) is not { } g) return null;
        for (var i = 3; i < g.Pixels.Length; i += 4) g.Pixels[i] = 255;
        return g;
    }

    /// <summary>Top-down 32-bit BGRA pixels of a screen area.</summary>
    private static (byte[] Pixels, int Width, int Height)? Grab(ScreenRect area)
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
            return (pixels, area.Width, area.Height);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(bitmap);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>Puts an image on the clipboard (as a bitmap, and as PNG for apps that prefer it). Like pressing Print Screen.</summary>
    public static bool SetClipboardImage(IntPtr owner, byte[] bgraTopDown, int width, int height, byte[] png)
    {
        var headerSize = Marshal.SizeOf<BITMAPINFOHEADER>();
        var stride = width * 4;
        var dib = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(headerSize + stride * height));
        var pngMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)png.Length);
        if (dib == IntPtr.Zero || pngMem == IntPtr.Zero) return false;
        var p = GlobalLock(dib);
        Marshal.StructureToPtr(new BITMAPINFOHEADER
        {
            biSize = (uint)headerSize, biWidth = width, biHeight = height, // bottom-up, as CF_DIB expects
            biPlanes = 1, biBitCount = 32, biCompression = 0, biSizeImage = (uint)(stride * height),
        }, p, false);
        for (var y = 0; y < height; y++)
            Marshal.Copy(bgraTopDown, (height - 1 - y) * stride, p + headerSize + y * stride, stride);
        GlobalUnlock(dib);
        var q = GlobalLock(pngMem);
        Marshal.Copy(png, 0, q, png.Length);
        GlobalUnlock(pngMem);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (OpenClipboard(owner)) // an owner window is needed, or SetClipboardData fails after EmptyClipboard
            {
                try
                {
                    EmptyClipboard();
                    var ok = SetClipboardData(CF_DIB, dib) != IntPtr.Zero;
                    SetClipboardData(RegisterClipboardFormatW("PNG"), pngMem);
                    return ok;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(60);
        }
        GlobalFree(dib);
        GlobalFree(pngMem);
        return false;
    }

    /// <summary>The image on the clipboard as PNG (from the PNG format if there is one, else the bitmap), or null.</summary>
    public static byte[]? ClipboardImagePng()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero)) { Thread.Sleep(60); continue; }
            try
            {
                var pngFormat = RegisterClipboardFormatW("PNG");
                if (IsClipboardFormatAvailable(pngFormat) && Bytes(GetClipboardData(pngFormat)) is { Length: > 8 } png) return png;
                if (!IsClipboardFormatAvailable(CF_DIB) || Bytes(GetClipboardData(CF_DIB)) is not { } dib) return null;
                var width = BitConverter.ToInt32(dib, 4);
                var rawHeight = BitConverter.ToInt32(dib, 8);
                var bits = BitConverter.ToInt16(dib, 14);
                var compression = BitConverter.ToInt32(dib, 16);
                var headerSize = BitConverter.ToInt32(dib, 0);
                if (bits is not (24 or 32) || width <= 0 || rawHeight == 0) return null;
                var height = Math.Abs(rawHeight);
                var offset = headerSize + (compression == 3 ? 12 : 0); // BI_BITFIELDS: three colour masks follow
                var stride = (width * bits / 8 + 3) & ~3;
                var pixels = new byte[width * height * 4];
                for (var y = 0; y < height; y++)
                {
                    var srcRow = offset + (rawHeight > 0 ? height - 1 - y : y) * stride;
                    for (var x = 0; x < width; x++)
                    {
                        var s = srcRow + x * (bits / 8);
                        var d = (y * width + x) * 4;
                        if (s + 2 >= dib.Length) return null;
                        pixels[d] = dib[s]; pixels[d + 1] = dib[s + 1]; pixels[d + 2] = dib[s + 2]; pixels[d + 3] = 255;
                    }
                }
                return Png.Encode(pixels, width, height, maxSide: 4096);
            }
            finally
            {
                CloseClipboard();
            }
        }
        return null;
    }

    private static byte[]? Bytes(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        var size = (int)(ulong)GlobalSize(handle);
        var p = GlobalLock(handle);
        if (p == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(p, bytes, 0, size);
            return bytes;
        }
        finally
        {
            GlobalUnlock(handle);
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
