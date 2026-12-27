using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Jarvis.Agent;
using Jarvis.Camera;
using Jarvis.Core.Devices;

// JarvisAgent                                    the desktop part: started when he signs in, works on what he sees
// JarvisAgent service                            the part before that: started by Windows as a service, with an account that may do next to nothing
// JarvisAgent pair SERVER CODE NAME [--service]  pairs both parts with one code;  [--production] on a PC with something important running
// JarvisAgent screen                             a second service: gives Windows a screen while no monitor is connected (only with the virtual display driver)
// JarvisAgent check                              what works on this PC, without JARVIS
var mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JARVIS", "Agent");
var everyones = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "JARVIS Agent");
var service = args is ["service"] or ["screen"];
var (key, logFile) = service ? (Path.Combine(everyones, "system.json"), Path.Combine(everyones, args is ["screen"] ? "screen.log" : "service.log")) : (Path.Combine(mine, "agent.json"), Path.Combine(mine, "agent.log"));
var json = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
if (args.Length > 0 && !service) Native.AttachConsole(-1);

switch (args)
{
    case ["service"]: return Service.Run("JarvisAgent", ct => WorkAsync(true, ct), Log);
    case ["screen"]: return Service.Run("JarvisScreen", ct => VirtualScreen.RunAsync(Log, ct), Log);
    case []:
        using (var only = new Mutex(true, @"Local\JarvisAgent", out var first)) return first ? await WorkAsync(false, CancellationToken.None) : 0;
    case ["pair", var server, var code, var name, .. var more]:
        var (desk, system, problem) = await AgentRunner.PairAsync(server, 47830, code, name, "windows", more.Contains("--production"), more.Contains("--service"), CancellationToken.None);
        if (desk is null) { Console.WriteLine(problem); return 1; }
        Directory.CreateDirectory(mine);
        Save(Path.Combine(mine, "agent.json"), desk, false, more.Contains("--production"));
        // Its folder was made by the installer, for administrators and the service only.
        if (system is not null) Save(Path.Combine(everyones, "system.json"), system, true, more.Contains("--production"));
        Console.WriteLine($"Paired: JARVIS calls this PC {name}.");
        return 0;
    case ["check"]:
        Console.WriteLine((await new Worker(false, false, _ => { }).HelloAsync(CancellationToken.None)).ToJsonString(json));
        var screens = Jarvis.Agent.Windows.Screens();
        Console.WriteLine($"Windows open: {Jarvis.Agent.Windows.List().Count}; programs found: {Programs.All().Count}; sound: {(Native.Volume() is null ? "none" : "ok")}");
        Console.WriteLine(screens.Count > 0 && await Eyes.JpegAsync(screens[0].Full, 1280, 0.75, true) is { Length: > 0 } picture ? $"Picture of the screen: ok ({picture.Length / 1024} KB, kept nowhere)" : "Picture of the screen: FAILED");
        Console.WriteLine(screens.Count > 0 && await Eyes.ReadAsync(screens[0].Full) is { } read ? $"Reading the screen: ok ({read.Count} lines)" : "Reading the screen: FAILED (is a language pack with text recognition installed?)");
        return 0;
    default: Console.WriteLine("JarvisAgent [pair SERVER CODE NAME [--service] [--production] | check]"); return 2;
}

async Task<int> WorkAsync(bool system, CancellationToken ct)
{
    Saved? s = null;
    try { if (File.Exists(key)) s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(key), json); }
    catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Log($"The pairing can't be read: {ex.Message}"); }
    if (s is null) { Log("Not paired yet: run the installer."); return 1; }
    var to = new AgentPairing(s.Server, s.Port, s.Id, Encoding.UTF8.GetString(Dpapi.Unseal(Convert.FromBase64String(s.Token))), s.Computer);
    Log($"Agent {Worker.Version} started{(system ? " as a service" : $" for {Environment.UserName}")}.");
    await new AgentRunner(to, new Worker(system, s.Production, Log), Log).RunAsync(ct);
    return 0;
}

void Save(string file, AgentPairing p, bool forMachine, bool production) =>
    File.WriteAllText(file, JsonSerializer.Serialize(new Saved(p.Server, p.Port, p.Id, Convert.ToBase64String(Dpapi.Seal(Encoding.UTF8.GetBytes(p.Token), forMachine)), p.Computer, production), json));

void Log(string line)
{
    try
    {
        if (new FileInfo(logFile) is { Exists: true, Length: > 1_000_000 }) File.Move(logFile, logFile + ".old", true);
        File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
}

/// <param name="Token">Sealed by Windows (DPAPI): useless on another PC.</param>
internal sealed record Saved(string Server, int Port, string Id, string Token, string Computer, bool Production);

/// <summary>What Windows wants of a program it runs as a service.</summary>
internal static class Service
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Entry { [MarshalAs(UnmanagedType.LPWStr)] public string? Name; public Main? Start; }
    [StructLayout(LayoutKind.Sequential)] private struct Status { public uint Type, State, Accepts, Exit, Specific, Check, Wait; }
    private delegate void Main(uint count, nint names);
    private delegate uint Control(uint what, uint kind, nint data, nint context);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool StartServiceCtrlDispatcher([In] Entry[] table);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint RegisterServiceCtrlHandlerEx(string name, Control handler, nint context);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetServiceStatus(nint service, ref Status status);

    private static Main? _main; // kept: Windows calls them long after this method's lines have run
    private static Control? _control;

    public static int Run(string name, Func<CancellationToken, Task> work, Action<string> log)
    {
        using var stop = new CancellationTokenSource();
        nint handle = 0;
        void Say(uint state) { var s = new Status { Type = 0x10, State = state, Accepts = state == 4 ? 5u : 0, Wait = state == 4 ? 0 : 5000u }; SetServiceStatus(handle, ref s); }
        _control = (what, _, _, _) => { if (what is 1 or 5) { Say(3); stop.Cancel(); } return 0; };
        _main = (_, _) =>
        {
            handle = RegisterServiceCtrlHandlerEx(name, _control, 0);
            Say(4);
            try { work(stop.Token).GetAwaiter().GetResult(); }
            catch (Exception ex) { log($"Stopped by a problem: {ex.GetType().Name}: {ex.Message}"); }
            Say(1);
        };
        if (StartServiceCtrlDispatcher([new Entry { Name = name, Start = _main }, default])) return 0;
        log("This part is started by Windows, as a service.");
        return 1;
    }
}
