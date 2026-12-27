using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using static Jarvis.Agent.Native;

namespace Jarvis.Agent;

/// <summary>The windows, screens and installed programs of the person signed in.</summary>
internal static class Windows
{
    public sealed record Open(nint Handle, string App, string AppId, string Title, bool Focused, bool Minimized, bool Maximized, bool Fullscreen, int Monitor, Box Frame, bool Resizable, string Exe);
    private const int Style = -16, ExStyle = -20;
    private const long Caption = 0x00C00000, Sizing = 0x00040000, ToolWindow = 0x80, AppWindow = 0x40000;

    public static List<ScreenInfo> Screens() => [.. All().Select((m, i) => new ScreenInfo(i, (m.Flags & 1) != 0, BoxOf(m.Full), BoxOf(m.Work), Virtual: VirtualScreen.Is(m.Device)))];

    private static List<MonitorInfo> All()
    {
        var all = new List<MonitorInfo>();
        bool Each(nint monitor, nint dc, ref Rect at, nint extra) { var i = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; if (GetMonitorInfo(monitor, ref i)) all.Add(i); return true; }
        EnumDisplayMonitors(0, 0, Each, 0);
        return [.. all.OrderBy(m => m.Full.Left).ThenBy(m => m.Full.Top)]; // from left to right, as he sees them
    }

    private static Box BoxOf(Rect r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    /// <summary>What he sees of a window: Windows adds an invisible border around most of them.</summary>
    public static Box Frame(nint w) => DwmGetWindowAttribute(w, 9, out Rect seen, 16) == 0 && seen.Right > seen.Left ? BoxOf(seen) : GetWindowRect(w, out var r) ? BoxOf(r) : new(0, 0, 0, 0);

    private static string Text(nint w) { var t = new StringBuilder(512); GetWindowText(w, t, 512); return t.ToString(); }
    private static string Class(nint w) { var t = new StringBuilder(128); GetClassName(w, t, 128); return t.ToString(); }

    /// <summary>In the order they lie on each other, the one used last first.</summary>
    public static List<Open> List()
    {
        var (front, screens, found) = (GetForegroundWindow(), Screens(), new List<Open>());
        EnumWindows((w, _) =>
        {
            if (!IsWindowVisible(w) || GetWindow(w, 4) != 0 && (GetWindowLong(w, ExStyle) & AppWindow) == 0 || (GetWindowLong(w, ExStyle) & ToolWindow) != 0) return true;
            if (DwmGetWindowAttribute(w, 14, out int cloaked, 4) == 0 && cloaked != 0) return true; // on another virtual desktop, or a sleeping Store app
            var title = Text(w);
            if (title.Length == 0 || Class(w) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow") return true;
            var exe = ExeOf(w);
            var app = Programs.Of(w, exe, title);
            var (frame, minimized) = (Frame(w), IsIconic(w));
            var on = screens.FindIndex(s => frame.X + frame.Width / 2 >= s.Full.X && frame.X + frame.Width / 2 < s.Full.Right && frame.Y + frame.Height / 2 >= s.Full.Y && frame.Y + frame.Height / 2 < s.Full.Bottom);
            var style = GetWindowLong(w, Style);
            var full = !minimized && on >= 0 && frame.X <= screens[on].Full.X && frame.Y <= screens[on].Full.Y && frame.Right >= screens[on].Full.Right && frame.Bottom >= screens[on].Full.Bottom && (style & Caption) != Caption;
            found.Add(new(w, app.Name, app.Id, title, w == front, minimized, IsZoomed(w), full, Math.Max(0, on), frame, (style & Sizing) != 0, exe));
            return true;
        }, 0);
        return found;
    }

    public static string ExeOf(nint w)
    {
        GetWindowThreadProcessId(w, out var id);
        var p = OpenProcess(0x1000, false, id);
        if (p == 0) return "";
        try { var (name, size) = (new StringBuilder(1024), 1024); return QueryFullProcessImageName(p, 0, name, ref size) ? name.ToString() : ""; }
        finally { CloseHandle(p); }
    }

    public static JsonObject State(bool apps)
    {
        static JsonObject Of(Box b) => new() { ["x"] = b.X, ["y"] = b.Y, ["width"] = b.Width, ["height"] = b.Height };
        var screens = Screens();
        var o = new JsonObject
        {
            ["windows"] = new JsonArray([.. List().Select(w => (JsonNode)new JsonObject
            {
                ["id"] = ((long)w.Handle).ToString(), ["app"] = w.App, ["app_id"] = w.AppId, ["title"] = w.Title, ["focused"] = w.Focused, ["minimized"] = w.Minimized, ["maximized"] = w.Maximized && !w.Minimized,
                ["fullscreen"] = w.Fullscreen, ["monitor"] = w.Monitor, ["frame"] = w.Minimized ? null : Of(w.Frame), ["workspace"] = 0, ["resizable"] = w.Resizable,
            })]),
            ["screen"] = new JsonObject { ["monitors"] = screens.Count, ["list"] = new JsonArray([.. screens.Select(s => { var j = Of(s.Full); j["virtual"] = s.Virtual; (j["index"], j["primary"], j["work"], j["scale"]) = (s.Index, s.Primary, Of(s.Work), 1.0); return (JsonNode)j; })]) },
            ["workspaces"] = new JsonObject { ["count"] = 1, ["active"] = 0 },
        };
        if (apps) o["apps"] = new JsonArray([.. Programs.All().Select(a => (JsonNode)new JsonObject { ["id"] = a.Id, ["name"] = a.Name })]);
        return o;
    }

    public static async Task<bool> FrontAsync(nint w, CancellationToken ct)
    {
        if (IsIconic(w)) ShowWindowAsync(w, 9);
        for (var i = 0; i < 4; i++)
        {
            // Windows lets a program bring something to the front only right after input of its own: a mouse that doesn't move is enough.
            Hands.Nudge();
            SetForegroundWindow(w);
            await Task.Delay(120, ct);
            if (GetForegroundWindow() == w) return true;
        }
        return false;
    }

    public static async Task PlaceAsync(nint w, Box to, CancellationToken ct)
    {
        if (IsIconic(w) || IsZoomed(w)) { ShowWindowAsync(w, 9); await Task.Delay(150, ct); }
        // Twice: moving to a screen with another scale changes the size on the way.
        for (var i = 0; i < 2; i++)
        {
            GetWindowRect(w, out var r);
            var (all, seen) = (BoxOf(r), Frame(w));
            SetWindowPos(w, 0, to.X - (seen.X - all.X), to.Y - (seen.Y - all.Y), to.Width + all.Width - seen.Width, to.Height + all.Height - seen.Height, 0x0014);
            await Task.Delay(80, ct);
        }
    }
}

/// <summary>What's in the Start menu, by the names he sees there: the only programs that are ever opened.</summary>
internal static class Programs
{
    public sealed record Program(string Id, string Name);
    private static List<Program> _all = [];
    private static DateTime _at;
    private static readonly Lock _lock = new();
    private static readonly ConcurrentDictionary<string, string> _names = new();

    public static IReadOnlyList<Program> All()
    {
        lock (_lock)
        {
            if (DateTime.UtcNow - _at < TimeSpan.FromMinutes(10)) return _all;
            _at = DateTime.UtcNow;
            // Windows' own list, desktop programs and Store apps alike.
            var r = Run.PowerShell("[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | Select-Object Name,AppID | ConvertTo-Json -Compress", TimeSpan.FromSeconds(20), CancellationToken.None).GetAwaiter().GetResult();
            try
            {
                var list = JsonNode.Parse(r.Output);
                var some = (list as JsonArray ?? [list?.DeepClone()]).Select(a => new Program(a?["AppID"]?.ToString() ?? "", a?["Name"]?.ToString() ?? "")).Where(a => a.Id.Length > 0 && a.Name.Length > 0).ToList();
                if (some.Count > 0) _all = some;
            }
            catch (System.Text.Json.JsonException) { }
            return _all;
        }
    }

    /// <summary>Which of them a window belongs to: by the id it carries, by its program's file, by its name.</summary>
    public static Program Of(nint window, string exe, string title)
    {
        var all = All();
        if (IdOf(window) is { Length: > 0 } id && all.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        var file = Path.GetFileName(exe);
        if (file.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return all.FirstOrDefault(a => title.EndsWith(a.Name, StringComparison.OrdinalIgnoreCase)) ?? new("store:" + title, title);
        if (file.Length > 0 && all.FirstOrDefault(a => a.Id.EndsWith("\\" + file, StringComparison.OrdinalIgnoreCase)) is { } byFile) return byFile;
        var name = _names.GetOrAdd(exe, e =>
        {
            try { return File.Exists(e) && FileVersionInfo.GetVersionInfo(e).FileDescription is { Length: > 0 } d ? d.Trim() : Path.GetFileNameWithoutExtension(e); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Path.GetFileNameWithoutExtension(e); }
        });
        return all.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? new("exe:" + file.ToLowerInvariant(), name.Length > 0 ? name : title);
    }

    private static string IdOf(nint window)
    {
        try
        {
            var id = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(window, ref id, out var store) != 0) return "";
            var key = new PropertyKey { Set = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            if (store.GetValue(ref key, out var v) != 0) return "";
            try { return v.Type == 31 ? Marshal.PtrToStringUni(v.Text) ?? "" : ""; } finally { PropVariantClear(ref v); }
        }
        catch (COMException) { return ""; }
    }
}

/// <summary>Programs with a time limit and their output.</summary>
internal static class Run
{
    public static async Task<(int Exit, string Output, bool TimedOut)> PowerShell(string command, TimeSpan limit, CancellationToken ct)
    {
        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + command)) }) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        p.StandardInput.Close();
        var text = new StringBuilder();
        void Add(string? line) { lock (text) if (line is not null && text.Length < 64 * 1024) text.AppendLine(line); }
        p.OutputDataReceived += (_, e) => Add(e.Data);
        p.ErrorDataReceived += (_, e) => Add(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(limit);
        try { await p.WaitForExitAsync(within.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            lock (text) return (-1, text.ToString(), true);
        }
        lock (text) return (p.ExitCode, text.ToString().TrimEnd(), false);
    }
}
