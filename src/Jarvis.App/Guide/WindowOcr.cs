using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Screen;

namespace Jarvis.App.Guide;

/// <summary>
/// Windows' built-in OCR (Windows.Media.Ocr), reached through the Windows Runtime by hand like the
/// media controls: pixels → CryptographicBuffer → SoftwareBitmap → OcrEngine.RecognizeAsync → lines
/// and words with their boxes. Uses the languages in the owner's Windows settings. Runs on its own
/// thread; nothing leaves the PC.
/// </summary>
internal static unsafe class WindowOcr
{
    private const int Release = 2;
    private const int GetResults = 8, AsyncStatus = 7;
    // Windows.Security.Cryptography.ICryptographicBufferStatics
    private const string BufferClass = "Windows.Security.Cryptography.CryptographicBuffer";
    private static readonly Guid BufferStaticsIid = new("320b7e22-3cb0-4cdf-8663-1d28910065eb");
    private const int CreateFromByteArray = 9;
    // Windows.Graphics.Imaging.ISoftwareBitmapStatics
    private const string BitmapClass = "Windows.Graphics.Imaging.SoftwareBitmap";
    private static readonly Guid BitmapStaticsIid = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private const int CreateCopyFromBuffer = 9;
    private const int Bgra8 = 87;
    // Windows.Media.Ocr
    private const string EngineClass = "Windows.Media.Ocr.OcrEngine";
    private static readonly Guid EngineStaticsIid = new("5bffa85a-3384-3540-9940-699120d428a8");
    private const int MaxImageDimension = 6, TryCreateFromUserProfileLanguages = 10;
    private const int RecognizeAsync = 6;
    private const int ResultLines = 6;
    private const int LineWords = 6, LineText = 7;
    private const int WordRect = 6, WordText = 7;
    // IVectorView<T>
    private const int VectorGetAt = 6, VectorSize = 7;
    private static readonly Guid AsyncInfoIid = new("00000036-0000-0000-c000-000000000046");

    /// <summary>The text in a screen area, with boxes in screen pixels. Null when OCR isn't available.</summary>
    public static IReadOnlyList<OcrLine>? Read(ScreenRect area)
    {
        if (ScreenTools.Pixels(area) is not { } g) return null;
        IReadOnlyList<OcrLine>? lines = null;
        var thread = new Thread(() => lines = Recognize(g.Pixels, g.Width, g.Height)) { IsBackground = true, Name = "JARVIS OCR" };
        thread.Start();
        if (!thread.Join(8000)) return null;
        return lines is null ? null : OcrText.Offset(lines, area.Left, area.Top);
    }

    /// <summary>The text in an image (top-down BGRA), with boxes in its own pixels.</summary>
    public static IReadOnlyList<OcrLine>? ReadPixels(byte[] bgra, int width, int height)
    {
        IReadOnlyList<OcrLine>? lines = null;
        var thread = new Thread(() => lines = Recognize(bgra, width, height)) { IsBackground = true, Name = "JARVIS OCR" };
        thread.Start();
        return thread.Join(8000) ? lines : null;
    }

    private static IReadOnlyList<OcrLine>? Recognize(byte[] bgra, int width, int height)
    {
        RoInitialize(1); // multithreaded; fine if this thread already was
        IntPtr bufferStatics = Factory(BufferClass, BufferStaticsIid), bitmapStatics = Factory(BitmapClass, BitmapStaticsIid), engineStatics = Factory(EngineClass, EngineStaticsIid);
        IntPtr buffer = IntPtr.Zero, bitmap = IntPtr.Zero, engine = IntPtr.Zero, op = IntPtr.Zero, result = IntPtr.Zero;
        try
        {
            if (bufferStatics == IntPtr.Zero || bitmapStatics == IntPtr.Zero || engineStatics == IntPtr.Zero) return null;
            uint max = 0;
            ((delegate* unmanaged<IntPtr, uint*, int>)Slot(engineStatics, MaxImageDimension))(engineStatics, &max);
            if (max > 0 && (width > max || height > max)) (bgra, width, height) = Shrink(bgra, width, height, (int)max);
            fixed (byte* p = bgra)
            {
                IntPtr b;
                if (((delegate* unmanaged<IntPtr, uint, byte*, IntPtr*, int>)Slot(bufferStatics, CreateFromByteArray))(bufferStatics, (uint)bgra.Length, p, &b) < 0) return null;
                buffer = b;
            }
            IntPtr bmp;
            if (((delegate* unmanaged<IntPtr, IntPtr, int, int, int, IntPtr*, int>)Slot(bitmapStatics, CreateCopyFromBuffer))(bitmapStatics, buffer, Bgra8, width, height, &bmp) < 0) return null;
            bitmap = bmp;
            if (!Get(engineStatics, TryCreateFromUserProfileLanguages, out engine)) return null; // no OCR language installed
            IntPtr o;
            if (((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(engine, RecognizeAsync))(engine, bitmap, &o) < 0) return null;
            op = o;
            if (!WaitDone(op, 7000) || !Get(op, GetResults, out result)) return null;
            return Lines(result);
        }
        finally
        {
            Rel(result); Rel(op); Rel(engine); Rel(bitmap); Rel(buffer);
            Rel(engineStatics); Rel(bitmapStatics); Rel(bufferStatics);
        }
    }

    private static List<OcrLine> Lines(IntPtr result)
    {
        var lines = new List<OcrLine>();
        if (!Get(result, ResultLines, out var lineVector)) return lines;
        try
        {
            for (uint i = 0; i < Size(lineVector) && i < 400; i++)
            {
                if (!GetAt(lineVector, i, out var line)) continue;
                try
                {
                    var words = new List<OcrWord>();
                    if (Get(line, LineWords, out var wordVector))
                    {
                        try
                        {
                            for (uint j = 0; j < Size(wordVector) && j < 200; j++)
                            {
                                if (!GetAt(wordVector, j, out var word)) continue;
                                try
                                {
                                    WinRect r;
                                    if (((delegate* unmanaged<IntPtr, WinRect*, int>)Slot(word, WordRect))(word, &r) < 0) continue;
                                    words.Add(new OcrWord(GetString(word, WordText),
                                        new ScreenRect((int)r.X, (int)r.Y, (int)Math.Ceiling(r.X + r.Width), (int)Math.Ceiling(r.Y + r.Height))));
                                }
                                finally { Rel(word); }
                            }
                        }
                        finally { Rel(wordVector); }
                    }
                    var text = GetString(line, LineText);
                    if (text.Length > 0 && words.Count > 0) lines.Add(new OcrLine(text, words));
                }
                finally { Rel(line); }
            }
        }
        finally { Rel(lineVector); }
        return lines;
    }

    /// <summary>Halves the image until it fits OCR's size limit.</summary>
    private static (byte[], int, int) Shrink(byte[] bgra, int width, int height, int max)
    {
        while (width > max || height > max)
        {
            int w = width / 2, h = height / 2;
            var small = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    Buffer.BlockCopy(bgra, ((y * 2) * width + x * 2) * 4, small, (y * w + x) * 4, 4);
            (bgra, width, height) = (small, w, h);
        }
        return (bgra, width, height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect { public float X, Y, Width, Height; }

    // ------------------------------------------------------------ Windows Runtime by hand

    private static IntPtr Factory(string cls, Guid iid)
    {
        if (WindowsCreateString(cls, cls.Length, out var name) < 0) return IntPtr.Zero;
        try
        {
            return RoGetActivationFactory(name, ref iid, out var factory) < 0 ? IntPtr.Zero : factory;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    private static void Rel(IntPtr obj)
    {
        if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, uint>)Slot(obj, Release))(obj);
    }

    private static bool Get(IntPtr obj, int slot, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (obj == IntPtr.Zero) return false;
        var r = IntPtr.Zero;
        var hr = ((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(obj, slot))(obj, &r);
        result = hr >= 0 ? r : IntPtr.Zero;
        return result != IntPtr.Zero;
    }

    private static uint Size(IntPtr vector)
    {
        uint n = 0;
        return ((delegate* unmanaged<IntPtr, uint*, int>)Slot(vector, VectorSize))(vector, &n) >= 0 ? n : 0;
    }

    private static bool GetAt(IntPtr vector, uint index, out IntPtr item)
    {
        var r = IntPtr.Zero;
        var hr = ((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(vector, VectorGetAt))(vector, index, &r);
        item = hr >= 0 ? r : IntPtr.Zero;
        return item != IntPtr.Zero;
    }

    private static string GetString(IntPtr obj, int slot)
    {
        if (!Get(obj, slot, out var hstring)) return "";
        try
        {
            var raw = WindowsGetStringRawBuffer(hstring, out var length);
            return raw == IntPtr.Zero ? "" : Marshal.PtrToStringUni(raw, (int)length) ?? "";
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    private static bool WaitDone(IntPtr operation, int timeoutMs)
    {
        var iid = AsyncInfoIid;
        if (Marshal.QueryInterface(operation, in iid, out var info) < 0 || info == IntPtr.Zero) return false;
        try
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                int status = 0;
                if (((delegate* unmanaged<IntPtr, int*, int>)Slot(info, AsyncStatus))(info, &status) < 0) return false;
                if (status == 1) return true;
                if (status is 2 or 3 || Environment.TickCount64 > deadline) return false;
                Thread.Sleep(10);
            }
        }
        finally
        {
            Marshal.Release(info);
        }
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}
