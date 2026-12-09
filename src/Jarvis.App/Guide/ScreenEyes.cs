using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Hud;
using static Jarvis.App.Native;

namespace Jarvis.App.Guide;

/// <summary>
/// The island's eyes. Reads three thin strips of his monitor (the top edge, and the left and right sides) at half
/// size, straight from the screen. His own window is excluded from screen capture (SetWindowDisplayAffinity), so the
/// strips show what is under him, not him. Two small bitmaps are made once and reused; a look takes a few milliseconds
/// and runs only while he's idle, about once a second. Nothing is saved, sent or kept beyond the ink counts.
/// </summary>
internal sealed class ScreenEyes : IDisposable
{
    private const int Half = 2;
    private readonly Strip _across = new(), _down = new();
    private IntPtr _dc;

    /// <summary>Reads the edges of a monitor into <paramref name="ink"/>. False when the screen couldn't be read.</summary>
    public bool Look(MonitorInfo on, int depth, EdgeInk ink)
    {
        try
        {
            if (_dc == IntPtr.Zero)
            {
                var screen = GetDC(IntPtr.Zero);
                _dc = CreateCompatibleDC(screen);
                ReleaseDC(IntPtr.Zero, screen);
                if (_dc == IntPtr.Zero) return false;
                SetStretchBltMode(_dc, COLORONCOLOR_MODE);
            }
            var b = on.Bounds;
            var work = on.Work;
            depth = Math.Clamp(depth, 8, Math.Min(b.Width, b.Height) / 3);
            var tall = Math.Max(1, work.Bottom - b.Top);
            var ok = Read(_across, b.Left, b.Top, b.Width, depth, ink.Top);
            ok &= Read(_down, work.Left, b.Top, depth, tall, ink.LeftSide);
            ok &= Read(_down, work.Right - depth, b.Top, depth, tall, ink.RightSide);
            return ok;
        }
        catch (Exception ex) when (ex is ExternalException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private unsafe bool Read(Strip strip, int x, int y, int w, int h, InkMap map)
    {
        var mw = Math.Max(1, (w + Half - 1) / Half);
        var mh = Math.Max(1, (h + Half - 1) / Half);
        if (!strip.Fit(_dc, mw, mh)) return false;
        var old = SelectObject(_dc, strip.Bitmap);
        var screen = GetDC(IntPtr.Zero);
        var read = StretchBlt(_dc, 0, 0, mw, mh, screen, x, y, w, h, SRCCOPY_ROP);
        ReleaseDC(IntPtr.Zero, screen);
        SelectObject(_dc, old);
        GdiFlush();
        if (!read) return false;
        map.Load(new ReadOnlySpan<uint>((void*)strip.Bits, strip.Width * strip.Height), mw, mh, strip.Width, x, y, w / (double)mw);
        return true;
    }

    public void Dispose()
    {
        _across.Dispose();
        _down.Dispose();
        if (_dc != IntPtr.Zero) DeleteDC(_dc);
        _dc = IntPtr.Zero;
    }

    /// <summary>One reusable 32-bit bitmap, grown (never shrunk) to fit the biggest strip asked of it.</summary>
    private sealed class Strip : IDisposable
    {
        public IntPtr Bitmap, Bits;
        public int Width, Height;

        public bool Fit(IntPtr dc, int w, int h)
        {
            if (Bitmap != IntPtr.Zero && w <= Width && h <= Height) return true;
            Dispose();
            var info = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, // top row first
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            };
            Bitmap = CreateDIBSection(dc, ref info, DIB_RGB_COLORS, out Bits, IntPtr.Zero, 0);
            if (Bitmap == IntPtr.Zero) return false;
            (Width, Height) = (w, h);
            return true;
        }

        public void Dispose()
        {
            if (Bitmap != IntPtr.Zero) DeleteObject(Bitmap);
            (Bitmap, Bits, Width, Height) = (IntPtr.Zero, IntPtr.Zero, 0, 0);
        }
    }
}
