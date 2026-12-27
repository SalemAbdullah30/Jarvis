using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using static Jarvis.Agent.Native;

namespace Jarvis.Agent;

/// <summary>What's on the screens: as a picture, live, and read (Windows' own text recognition, on this PC). Nothing is written anywhere.</summary>
internal static class Eyes
{
    private static byte[]? Pixels(Box from, int width, int height, bool pointer)
    {
        var screen = GetDC(0);
        if (screen == 0) return null;
        nint dc = 0, map = 0;
        try
        {
            dc = CreateCompatibleDC(screen);
            var head = new BitmapHead { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            map = CreateDIBSection(dc, ref head, 0, out var bits, 0, 0);
            if (map == 0) return null;
            var old = SelectObject(dc, map);
            SetStretchBltMode(dc, 4);
            if (!StretchBlt(dc, 0, 0, width, height, screen, from.X, from.Y, from.Width, from.Height, 0x40CC0020)) return null;
            var c = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
            if (pointer && GetCursorInfo(ref c) && c.Flags == 1) DrawIconEx(dc, (c.At.X - from.X) * width / from.Width, (c.At.Y - from.Y) * height / from.Height, c.Cursor, 0, 0, 0, 0, 0x0003);
            var data = new byte[width * height * 4];
            Marshal.Copy(bits, data, 0, data.Length);
            SelectObject(dc, old);
            return data;
        }
        finally { if (map != 0) DeleteObject(map); if (dc != 0) DeleteDC(dc); ReleaseDC(0, screen); }
    }

    public static async Task<byte[]?> JpegAsync(Box from, int most, double quality, bool pointer)
    {
        var (w, h) = from.Width > most ? (most, from.Height * most / from.Width / 2 * 2) : (from.Width, from.Height);
        if (Pixels(from, w, h, pointer) is not { } data) return null;
        using var memory = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, memory, new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(quality, global::Windows.Foundation.PropertyType.Single) });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, data);
        await encoder.FlushAsync();
        var jpeg = new byte[memory.Size];
        memory.Seek(0);
        await memory.AsStreamForRead().ReadExactlyAsync(jpeg);
        return jpeg;
    }

    /// <summary>One screen, live, until the other side has enough. A screen that stands still is sent twice a second.</summary>
    public static async Task<string?> StreamAsync(string source, int width, int fps, Stream to, CancellationToken ct)
    {
        if (source.StartsWith("camera", StringComparison.Ordinal)) return "that PC's cameras belong to JARVIS Camera, the other program";
        var gap = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(fps, 2, 20));
        var (last, sent, quiet) = (0, DateTime.MinValue, false);
        while (!ct.IsCancellationRequested)
        {
            var next = Task.Delay(gap, ct);
            var screens = Windows.Screens();
            var s = source.StartsWith("screen:", StringComparison.Ordinal) && int.TryParse(source.AsSpan(7), out var n) ? screens.ElementAtOrDefault(n) : screens.Find(x => x.Primary) ?? screens.FirstOrDefault();
            if (s is null) return "there's no such screen";
            if (Hands.Locked()) return "that PC is locked";
            // A game needs all of the PC: a picture now and then, no more.
            if (Hands.Gaming()) { if (!quiet) next = Task.Delay(1000, ct); quiet = !quiet; }
            var taken = DateTime.UtcNow;
            if (await JpegAsync(s.Full, Math.Clamp(width, 320, 1920), 0.75, true) is not { } jpeg) return "Windows didn't give the picture of that screen";
            var hash = new HashCode();
            hash.AddBytes(jpeg);
            if (hash.ToHashCode() != last || taken - sent > TimeSpan.FromMilliseconds(500))
            {
                (last, sent) = (hash.ToHashCode(), taken);
                await to.WriteAsync(AgentWire.Picture(jpeg, taken), ct);
            }
            await next;
        }
        return null;
    }

    /// <summary>The lines of text in a window, with where each one is on the screen.</summary>
    public static async Task<List<(string Text, Box At)>?> ReadAsync(Box from)
    {
        if (OcrEngine.TryCreateFromUserProfileLanguages() is not { } ocr) return null;
        var scale = Math.Min(1.0, OcrEngine.MaxImageDimension / (double)Math.Max(from.Width, from.Height));
        var (w, h) = ((int)(from.Width * scale), (int)(from.Height * scale));
        if (w < 1 || h < 1 || Pixels(from, w, h, false) is not { } data) return null;
        using var picture = SoftwareBitmap.CreateCopyFromBuffer(data.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        var lines = new List<(string, Box)>();
        foreach (var line in (await ocr.RecognizeAsync(picture)).Lines)
        {
            var (x, y) = (line.Words.Min(r => r.BoundingRect.X), line.Words.Min(r => r.BoundingRect.Y));
            lines.Add((line.Text, new(from.X + (int)(x / scale), from.Y + (int)(y / scale), (int)((line.Words.Max(r => r.BoundingRect.Right) - x) / scale), (int)((line.Words.Max(r => r.BoundingRect.Bottom) - y) / scale))));
        }
        return lines;
    }
}
