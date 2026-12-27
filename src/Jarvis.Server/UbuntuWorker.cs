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

    public Task<(int Status, JsonObject Body)> DoAsync(string method, string path, JsonObject body, CancellationToken ct) => _orders.AnswerAsync(method, path, body, ct);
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
        using var stop = new CancellationTokenSource();
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        Log.Write($"JARVIS agent {Version} for {to.Computer}, as {Environment.UserName}.");
        await new AgentRunner(to, worker, Log.Write).RunAsync(stop.Token);
        return 0;
    }
}
