using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Camera;
using Jarvis.Core.Vision;

// JarvisCamera                          waits for the JARVIS on the home server to ask for a picture (started at Windows login)
// JarvisCamera list                     the USB cameras on this PC, as JSON
// JarvisCamera pair SERVER CODE         pairs with the server and writes camera.json; cameras are given with --user USB --desk USB
// JarvisCamera test                     one picture with each camera, kept nowhere; then one call to the server
var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JARVIS", "Camera");
var settingsFile = Path.Combine(folder, "camera.json");
var logFile = Path.Combine(folder, "camera.log");
var json = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
Directory.CreateDirectory(folder);
if (args.Length > 0) AttachConsole(-1);

switch (args)
{
    case ["list"]:
        Console.WriteLine(JsonSerializer.Serialize((await WindowsCameras.FindAsync()).Select(c => new { c.Name, c.Usb }), json));
        return 0;
    case ["pair", var server, var code, ..]:
        return await PairAsync(server, code, args[3..]);
    case ["test"]:
        return await TestAsync();
    case []:
        return await RunAsync();
    default:
        Console.WriteLine("JarvisCamera [list | pair SERVER CODE --user USB --desk USB | test]");
        return 2;
}

async Task<int> RunAsync()
{
    using var only = new Mutex(true, @"Local\JarvisCamera", out var first);
    if (!first) return 0;
    if (Load() is not { } s) { Log("Not paired yet: run the installer."); return 1; }
    Log($"Started. Server {s.Server}, cameras: {string.Join(", ", s.Cameras.Select(c => $"{c.Role} = {c.Name}"))}.");
    while (true)
    {
        try
        {
            using var http = CameraClient.TailscaleOnly(TimeSpan.FromSeconds(60));
            await new CameraClient(http, new Uri($"http://{s.Server}:{s.Port}"), s.Id, Open(s.Token), Environment.MachineName, new WindowsCameras(s.Cameras), Log).RunAsync(CancellationToken.None);
        }
        catch (Exception ex) { Log($"Started again after a problem ({ex.GetType().Name}: {ex.Message})."); }
        await Task.Delay(TimeSpan.FromSeconds(15));
    }
}

async Task<int> PairAsync(string server, string code, string[] rest)
{
    var found = await WindowsCameras.FindAsync();
    var jobs = new List<CameraJob>();
    for (var i = 0; i + 1 < rest.Length; i += 2)
        if (rest[i] is "--user" or "--desk" && found.Find(f => f.Usb == rest[i + 1].ToLowerInvariant()) is { } c) jobs.Add(new(rest[i][2..], Short(c), c.Usb));
    if (jobs.Count == 0) { Console.WriteLine("No camera was chosen; nothing was changed."); return 1; }
    try
    {
        using var http = CameraClient.TailscaleOnly(TimeSpan.FromSeconds(20));
        using var answer = await http.PostAsJsonAsync($"http://{server}:47830/phone/pair", new { code, name = Environment.MachineName, kind = "camera" });
        var said = JsonNode.Parse(await answer.Content.ReadAsStringAsync());
        if (!answer.IsSuccessStatusCode) { Console.WriteLine($"Not paired: {said?["error"]}"); return 1; }
        // Sealed for this Windows account: useless when copied to another one.
        var token = Convert.ToBase64String(Dpapi.Seal(Encoding.UTF8.GetBytes(said!["token"]!.GetValue<string>())));
        File.WriteAllText(settingsFile, JsonSerializer.Serialize(new Settings(server, 47830, said["id"]!.GetValue<string>(), token, jobs), json));
        Console.WriteLine("Paired.");
        return 0;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { Console.WriteLine($"Not paired: {ex.Message}"); return 1; }
}

async Task<int> TestAsync()
{
    if (Load() is not { } s) { Console.WriteLine("Not paired yet: run the installer."); return 1; }
    var bad = 0;
    var cameras = new WindowsCameras(s.Cameras);
    var book = new CameraBook(cameras);
    foreach (var c in book.All())
    {
        var shot = await book.TakeAsync(c, true, CancellationToken.None);
        var p = shot.Jpeg is { } j ? JpegPicture.Read(j) : null;
        if (p is null) bad++;
        Console.WriteLine(p is null ? $"FAIL  {c.Role}: {shot.Problem}" : $"ok    {c.Role}: {c.Name}, {p.Width}x{p.Height}");
    }
    try
    {
        using var http = CameraClient.TailscaleOnly(TimeSpan.FromSeconds(60));
        Console.WriteLine("Calling the server (up to 12 seconds)...");
        var problem = await new CameraClient(http, new Uri($"http://{s.Server}:{s.Port}"), s.Id, Open(s.Token), Environment.MachineName, cameras, _ => { }).OnceAsync(CancellationToken.None);
        Console.WriteLine(problem is null ? "ok    the server knows this PC" : $"FAIL  {problem}");
        if (problem is not null) bad++;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Console.WriteLine($"FAIL  {ex.Message}"); bad++; }
    return bad == 0 ? 0 : 1;
}

static string Short(WindowsCameras.Plugged c) => c.Usb[..4] switch { "046d" => "Logitech", "045e" => "Microsoft", _ => new string([.. c.Name.Where(x => char.IsLetterOrDigit(x) || x == ' ').Take(30)]).Trim() };

Settings? Load()
{
    try { return File.Exists(settingsFile) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsFile), json) : null; }
    catch (JsonException) { return null; }
}

static string Open(string token) => Encoding.UTF8.GetString(Dpapi.Unseal(Convert.FromBase64String(token)));

void Log(string line)
{
    try
    {
        if (new FileInfo(logFile) is { Exists: true, Length: > 1_000_000 }) File.Move(logFile, logFile + ".old", true);
        File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
    }
    catch (IOException) { }
}

[DllImport("kernel32.dll")] static extern bool AttachConsole(int process);

internal sealed record Settings(string Server, int Port, string Id, string Token, List<CameraJob> Cameras);

/// <summary>Windows' own sealing (DPAPI) for this account.</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptProtectData(ref Blob input, nint name, nint extra, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref Blob input, nint name, nint extra, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);

    public static byte[] Seal(byte[] data) => Run(data, true);
    public static byte[] Unseal(byte[] data) => Run(data, false);

    private static byte[] Run(byte[] data, bool seal)
    {
        var at = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, at, data.Length);
            var input = new Blob { Size = data.Length, Data = at };
            if (!(seal ? CryptProtectData(ref input, 0, 0, 0, 0, 1, out var output) : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out output)))
                throw new CryptographicException($"Windows couldn't {(seal ? "seal" : "open")} the pairing (error {Marshal.GetLastWin32Error()}).");
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            LocalFree(output.Data);
            return result;
        }
        finally { Marshal.FreeHGlobal(at); }
    }
}
