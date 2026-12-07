using System.Runtime.InteropServices;
using System.Text;
using Jarvis.Core.Desktop;
using Jarvis.Core.Input;

namespace Jarvis.App.Tools;

/// <summary>
/// Keys and text for PowerShell, Command Prompt and Windows Terminal, written straight into the shell's console input
/// (AttachConsole + WriteConsoleInput). The window isn't brought forward and no keystroke or mouse move is made, so
/// what the owner is doing keeps the focus. An elevated (administrator) console refuses it; the caller falls back.
/// </summary>
internal static class ConsoleInput
{
    private static readonly Lock Gate = new();

    /// <summary>A PowerShell, Command Prompt or Windows Terminal window, whose keys can go straight into its console.</summary>
    public static bool IsConsole(WindowInfo window) => ConsoleKeys.IsConsoleWindow(window.Process, ClassOf((IntPtr)window.Handle));

    private static string ClassOf(IntPtr hwnd)
    {
        var cls = new StringBuilder(256);
        GetClassNameW(hwnd, cls, cls.Capacity);
        return cls.ToString();
    }

    /// <summary>True when the keys went into that window's console. <paramref name="why"/> says why not.</summary>
    public static bool TryWrite(WindowInfo window, IReadOnlyList<ConsoleKeyPress> keys, out string? why)
    {
        why = null;
        if (keys.Count == 0) return true;
        var className = ClassOf((IntPtr)window.Handle);
        lock (Gate)
        {
            // While attached, a Ctrl+C in that console (his, or one sent for him) must not stop JARVIS.
            SetConsoleCtrlHandler(IntPtr.Zero, true);
            var hwnd = (IntPtr)window.Handle;
            GetWindowThreadProcessId(hwnd, out var windowPid);
            var pid = ShellFor(hwnd, windowPid, window.Title, className);
            if (pid == 0)
            {
                why = "I couldn't find the shell in that window (an administrator window keeps me out).";
                return false;
            }
            FreeConsole();
            if (!AttachConsole(pid))
            {
                why = "Windows didn't let me into that console (it may be running as administrator).";
                return false;
            }
            try
            {
                var input = CreateFileW("CONIN$", GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (input == IntPtr.Zero || input == new IntPtr(-1))
                {
                    why = "That console's input couldn't be opened.";
                    return false;
                }
                try
                {
                    var records = new List<InputRecord>(keys.Count * 2);
                    foreach (var k in keys)
                    {
                        records.Add(Record(k, down: true));
                        records.Add(Record(k, down: false));
                    }
                    var all = records.ToArray();
                    for (var at = 0; at < all.Length; at += 512)
                    {
                        var part = all.AsSpan(at, Math.Min(512, all.Length - at)).ToArray();
                        if (!WriteConsoleInputW(input, part, (uint)part.Length, out var written) || written != part.Length)
                        {
                            why = "The console stopped taking keys part way.";
                            return false;
                        }
                    }
                    return true;
                }
                finally
                {
                    CloseHandle(input);
                }
            }
            finally
            {
                FreeConsole();
            }
        }
    }

    /// <summary>
    /// The shell behind the window. A classic console window is its own console; in Windows Terminal each tab is a
    /// shell started by the terminal, and the tab in front is the one whose console title is the window's title.
    /// </summary>
    private static uint ShellFor(IntPtr hwnd, uint windowPid, string title, string className)
    {
        var candidates = new List<uint>();
        if (!ConsoleKeys.IsHost(ProcessNames.PathOf(windowPid) ?? "")) candidates.Add(windowPid);
        candidates.AddRange(Children(windowPid).Where(c => !ConsoleKeys.IsHost(ProcessNames.PathOf(c) ?? "")));
        uint byTitle = 0, attachable = 0;
        var attachableCount = 0;
        var buffer = new StringBuilder(1024);
        foreach (var c in candidates.Distinct())
        {
            FreeConsole();
            if (!AttachConsole(c)) continue;
            try
            {
                attachableCount++;
                attachable = c;
                if (className == "ConsoleWindowClass" && GetConsoleWindow() == hwnd) return c;
                buffer.Clear();
                if (GetConsoleTitleW(buffer, (uint)buffer.Capacity) > 0 && ConsoleKeys.SameTitle(title, buffer.ToString()) && byTitle == 0) byTitle = c;
            }
            finally
            {
                FreeConsole();
            }
        }
        return byTitle != 0 ? byTitle : attachableCount == 1 ? attachable : 0;
    }

    private static List<uint> Children(uint parent)
    {
        var result = new List<uint>();
        var snap = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snap == new IntPtr(-1)) return result;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32FirstW(snap, ref entry); ok; ok = Process32NextW(snap, ref entry))
                if (entry.ParentId == parent && entry.ProcessId != 0) result.Add(entry.ProcessId);
        }
        finally
        {
            CloseHandle(snap);
        }
        return result;
    }

    private static InputRecord Record(ConsoleKeyPress k, bool down)
    {
        var vk = k.Vk != 0 ? k.Vk : (ushort)(VkKeyScanW(k.Char) & 0xFF);
        if (vk == 0xFF) vk = 0;
        return new InputRecord
        {
            EventType = KeyEvent,
            KeyDown = down ? 1 : 0,
            RepeatCount = 1,
            VirtualKeyCode = vk,
            VirtualScanCode = (ushort)MapVirtualKeyW(vk, 0),
            UnicodeChar = k.Char,
            ControlKeyState = k.Ctrl ? LeftCtrlPressed : 0,
        };
    }

    private const ushort KeyEvent = 0x0001;
    private const uint LeftCtrlPressed = 0x0008;
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;
    private const uint SnapProcess = 0x00000002;

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct InputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(8)] public ushort RepeatCount;
        [FieldOffset(10)] public ushort VirtualKeyCode;
        [FieldOffset(12)] public ushort VirtualScanCode;
        [FieldOffset(14)] public char UnicodeChar;
        [FieldOffset(16)] public uint ControlKeyState;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetConsoleTitleW(StringBuilder title, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteConsoleInputW(IntPtr input, [In] InputRecord[] buffer, uint length, out uint written);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScanW(char ch);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, [MarshalAs(UnmanagedType.Bool)] bool add);
}
