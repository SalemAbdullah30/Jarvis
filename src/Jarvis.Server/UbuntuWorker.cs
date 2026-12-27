using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>
/// JARVIS's agent on another Ubuntu desktop ("jarvis-server agent"): the same hands as on JARVIS's own server (<see cref="DesktopOrders"/>), given orders through the one
/// connection it opens itself. No model, no microphone, no memory of what was said, and nothing that listens. Runs as the person signed in, inside their session.
/// </summary>
internal sealed class UbuntuWorker(ServerDesktopSettings settings) : IAgentWorker
{
    private readonly DesktopOrders _orders = new(settings, Environment.UserName);
    public static string Version => typeof(UbuntuWorker).Assembly.GetName().Version?.ToString(3) ?? "?";

    public async Task<JsonObject> HelloAsync(CancellationToken ct)
    {
        var o = await DesktopSession.InfoAsync(ct, settings);
        (o["agent"], o["card"], o["production"]) = (Version, AgentHealth.Card(), settings.Production);
        o["screens"] = (await Desktop.StateAsync(ct))?["screen"]?["list"]?.DeepClone();
        return o;
    }

    public Task<(int Status, JsonObject Body)> DoAsync(string method, string path, JsonObject body, CancellationToken ct) => (method, path) == ("POST", "/desktop/update") ? UpdateAsync(body, ct) : _orders.AnswerAsync(method, path, body, ct);

    private AgentPairing? _to;

    /// <summary>
    /// Its own update, after his yes: the package from the JARVIS it's paired with and nobody else, and only if it's exactly the one the signed order names. The
    /// installer runs beside this program, because it stops it; the pairing and everything else on this computer stay.
    /// </summary>
    private async Task<(int, JsonObject)> UpdateAsync(JsonObject order, CancellationToken ct)
    {
        static (int, JsonObject) No(string why) => (200, new() { ["ok"] = false, ["say"] = why });
        var (want, root) = (order["sha256"]?.ToString() ?? "", Environment.GetEnvironmentVariable("JARVIS_HOME") ?? "");
        if (order["confirmed"]?.GetValue<bool>() != true || _to is null || root.Length == 0 || want.Length != 64) return No("That isn't an update I can do.");
        var folder = Path.Combine(root, "update");
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var file = Path.Combine(folder, "agent.tar.gz");
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(80) };
            await using (var from = await http.GetStreamAsync($"http://{_to.Server}:{_to.Port}/agent/get/ubuntu", ct)) await using (var to = File.Create(file)) await from.CopyToAsync(to, ct);
            string got;
            await using (var made = File.OpenRead(file)) got = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(made, ct)).ToLowerInvariant();
            if (got != want) { Directory.Delete(folder, true); return No("The package isn't the one I was told to install, so I didn't."); }
            if ((await Tool.RunAsync("tar", ["xzf", file, "-C", folder], TimeSpan.FromSeconds(60), ct)).Exit != 0) return No("The package can't be unpacked.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException) { return No("The package can't be fetched."); }
        var run = await Tool.RunAsync("systemd-run", ["--user", "--collect", "--quiet", "--unit=jarvis-agent-update", "bash", "-c", "sleep 1; bash \"$0/jarvis-agent/install.sh\" && rm -rf \"$0\"", folder], TimeSpan.FromSeconds(10), ct);
        Log.Write(run.Exit == 0 ? "Updating myself, as he said." : "The update couldn't be started.");
        return run.Exit == 0 ? (200, new() { ["ok"] = true, ["say"] = "Installing." }) : No("The update couldn't be started there.");
    }
    public Task StreamAsync(JsonObject order, Stream to, CancellationToken ct) => _orders.StreamAsync(order, to, ct);

    // ------------------------------------------------------------ the command

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>agent                                         runs (its systemd service starts it)
    /// agent check                                   what this desktop lets it do, without JARVIS
    /// agent pair SERVER CODE NAME [--production] [--cameras]  pairs this computer; the key stays in this account's own folder</summary>
    public static async Task<int> RunAsync(string[] args, AppPaths paths)
    {
        var (key, config) = (Path.Combine(paths.Root, "pairing.json"), ServerPaths.ConfigFile(paths));
        if (args is ["pair", var server, var code, var name, .. var more])
        {
            var production = more.Contains("--production");
            var (desk, _, problem) = await AgentRunner.PairAsync(server, 47830, code, name, "ubuntu", production, system: false, CancellationToken.None);
            if (desk is null) { Console.WriteLine(problem); return 1; }
            ServerPaths.WritePrivate(key, JsonSerializer.Serialize(desk, Options));
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, new JsonObject { ["desktop"] = new JsonObject { ["production"] = production, ["cameras"] = more.Contains("--cameras") } }.ToJsonString(Options));
            Console.WriteLine($"Paired: JARVIS calls this computer {name}.");
            return 0;
        }
        var worker = new UbuntuWorker(ServerConfig.LoadOrDefault(config, out _).Desktop);
        if (args is ["check"]) { Console.WriteLine((await worker.HelloAsync(CancellationToken.None)).ToJsonString(Options)); return 0; }
        AgentPairing? to = null;
        try { if (File.Exists(key)) to = JsonSerializer.Deserialize<AgentPairing>(File.ReadAllText(key), Options); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        if (to is null) { Log.Write("Not paired with JARVIS yet: run install.sh again."); return 1; }
        worker._to = to;
        using var stop = new CancellationTokenSource();
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        Log.Write($"JARVIS agent {Version} for {to.Computer}, as {Environment.UserName}.");
        await new AgentRunner(to, worker, Log.Write).RunAsync(stop.Token);
        return 0;
    }
}
