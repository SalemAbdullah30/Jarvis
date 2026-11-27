using System.Runtime.InteropServices;

namespace Jarvis.App.Tools;

/// <summary>
/// The Windows Runtime called by hand (no projection packages): activation factories, vtable slots,
/// HSTRINGs and polling an async operation. Slot numbers come from Microsoft's generated bindings.
/// </summary>
internal static unsafe class WinRt
{
    private const int Release = 2;
    public const int GetResults = 8;
    private const int AsyncStatus = 7;
    private static readonly Guid AsyncInfoIid = new("00000036-0000-0000-c000-000000000046");

    /// <summary>Runs work on its own multithreaded-apartment thread and waits for it (null on timeout).</summary>
    public static T? OnMta<T>(Func<T> work, int timeoutMs)
    {
        T? result = default;
        var thread = new Thread(() =>
        {
            RoInitialize(1);
            result = work();
        }) { IsBackground = true, Name = "JARVIS WinRT" };
        thread.Start();
        return thread.Join(timeoutMs) ? result : default;
    }

    public static IntPtr Factory(string cls, Guid iid)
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

    public static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    public static void Rel(IntPtr obj)
    {
        if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, uint>)Slot(obj, Release))(obj);
    }

    public static bool Get(IntPtr obj, int slot, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (obj == IntPtr.Zero) return false;
        var r = IntPtr.Zero;
        var hr = ((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(obj, slot))(obj, &r);
        result = hr >= 0 ? r : IntPtr.Zero;
        return result != IntPtr.Zero;
    }

    public static bool GetInt(IntPtr obj, int slot, out int value)
    {
        int v = 0;
        var hr = obj == IntPtr.Zero ? -1 : ((delegate* unmanaged<IntPtr, int*, int>)Slot(obj, slot))(obj, &v);
        value = v;
        return hr >= 0;
    }

    public static string GetString(IntPtr obj, int slot)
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

    public static uint Size(IntPtr vector)
    {
        uint n = 0;
        return ((delegate* unmanaged<IntPtr, uint*, int>)Slot(vector, 7))(vector, &n) >= 0 ? n : 0;
    }

    public static bool GetAt(IntPtr vector, uint index, out IntPtr item)
    {
        var r = IntPtr.Zero;
        var hr = ((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Slot(vector, 6))(vector, index, &r);
        item = hr >= 0 ? r : IntPtr.Zero;
        return item != IntPtr.Zero;
    }

    /// <summary>Waits until an async operation has finished. True when it completed.</summary>
    public static bool WaitDone(IntPtr operation, int timeoutMs)
    {
        if (operation == IntPtr.Zero) return false;
        var iid = AsyncInfoIid;
        if (Marshal.QueryInterface(operation, in iid, out var info) < 0 || info == IntPtr.Zero) return false;
        try
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                if (!GetInt(info, AsyncStatus, out var status)) return false;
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

    /// <summary>An IAsyncOperation whose result is an object: waits and takes it (release it).</summary>
    public static bool Await(IntPtr operation, int timeoutMs, out IntPtr result)
    {
        result = IntPtr.Zero;
        return WaitDone(operation, timeoutMs) && Get(operation, GetResults, out result);
    }

    /// <summary>An IAsyncOperation whose result is an enum (32-bit).</summary>
    public static bool AwaitInt(IntPtr operation, int timeoutMs, out int result)
    {
        result = 0;
        return WaitDone(operation, timeoutMs) && GetInt(operation, GetResults, out result);
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}
