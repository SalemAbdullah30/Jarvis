using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using Jarvis.Server;

[assembly: SupportedOSPlatform("linux")]

// jarvis-server run          the service (systemd starts it)
// jarvis-server <command>    talks to the running service from the server's own command line (the "jarvis" wrapper)
var paths = ServerPaths.Find();
var command = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
var rest = args.Skip(1).ToArray();

if (command == "desktop")
{
    // The desktop helper: started by the user's own systemd (jarvis-desktop.service) inside the Ubuntu desktop session.
    var config = ServerConfig.LoadOrDefault(ServerPaths.ConfigFile(paths), out _);
    Jarvis.Core.Config.Owner.Name = config.OwnerName;
    string key;
    try { key = File.ReadAllText(ServerPaths.DesktopKeyFile(paths)).Trim(); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Log.Write($"Desktop helper: can't read {ServerPaths.DesktopKeyFile(paths)} ({ex.Message}). It should belong to you (sudo chown $USER:jarvis /opt/jarvis/desktop.key) or run the installer again.");
        return 1;
    }
    if (key.Length < 32) { Log.Write("Desktop helper: the key is too short; run the installer again."); return 1; }
    return await new DesktopHelper(config, key).RunAsync();
}

if (command == "agent") return await UbuntuWorker.RunAsync(rest, paths); // on another Ubuntu desktop, started by its own systemd

if (command is "run" or "check")
{
    var config = ServerConfig.LoadOrDefault(ServerPaths.ConfigFile(paths), out var problem);
    Jarvis.Core.Config.Owner.Name = config.OwnerName;
    if (problem is not null) Log.Write($"Settings: {problem}");
    var problems = config.Validate();
    foreach (var p in problems) Log.Write($"Settings: {p}");
    if (command == "check") return await Cli.CheckAsync(config, paths, problems.Count);
    if (problems.Count > 0)
    {
        Log.Write($"Fix {ServerPaths.ConfigFile(paths)} and restart (sudo systemctl restart jarvis).");
        return 2;
    }
    using var app = new ServerApp(config, paths);
    return await app.RunAsync();
}
if (command == "cameras") return await Cli.CamerasAsync(ServerConfig.LoadOrDefault(ServerPaths.ConfigFile(paths), out _), rest);
return await Cli.RunAsync(command, rest, paths);

namespace Jarvis.Server
{
    /// <summary>The "jarvis" command on the server: plain words in, plain words out.</summary>
    internal static class Cli
    {
        private const string Help = """
            JARVIS home server

              jarvis status              how JARVIS and the server are doing
              jarvis pair                a 6-digit code to pair the iPhone app or the Windows JARVIS
              jarvis pair-pc IP CODE     link to JARVIS on your PC (code from the PC's HUD: Voice & mic > Phone > Pair a phone)
              jarvis pair-agent          a code to add a computer JARVIS may control, and how to install his agent there
              jarvis computers           the computers he controls;  jarvis forget ID  to remove one
              jarvis enroll              record your voice (3 times) so only you can give orders
              jarvis ask "open Steam"    type a request (add --speak to hear the reply)
              jarvis say "hello"         test the speaker and the voice
              jarvis mic                 the room's microphone and speaker, and what can be chosen
              jarvis mic use L80         that microphone, "Hey Jarvis" and then a conversation;  jarvis mic output tv | L80  where sound comes out;  jarvis mic volume 0-100
              jarvis mic mode wake | addressed | name | off;  sensitivity low | normal | high;  conversation SECONDS;  interrupt on | off
              jarvis tv                  the TV: connected, on, what it shows, which computer you're on
              jarvis tv input 1 | 2;  power on | off;  volume up | down | 0-100;  mute on | off;  app youtube;  key home;  seen yes | no
              jarvis tv learn            opens the TV's inputs one by one and asks which number it shows;  jarvis tv plugged server1 2
              jarvis tv pair [ADDRESS]   pairs with the TV (it shows a code);  jarvis tv sound NAME | none  his speaker while the TV shows something else
              jarvis mute | unmute       close or reopen the room mic (until the next restart)
              jarvis servers             measures his machines now (config/devices.json)
              jarvis alerts              incidents, notifications and the phones that get them
              jarvis alerts pair         a code to sign an iPhone up for notifications;  jarvis alerts test | forget ID
              jarvis connect             read-only Gmail, Google Calendar and Canvas;  jarvis disconnect google | canvas
              jarvis automations         the n8n workflows he may run (config/automations.json)
              jarvis cameras             the cameras on this server, what they can do;  jarvis cameras test  takes a picture with each (kept nowhere)
              jarvis devices             paired devices;  jarvis forget ID  to remove one
              jarvis check               check the settings and files without the service
              jarvis desktop             (started for you at login: lets JARVIS control this desktop)
              jarvis logs                follow the log (journalctl)
            """;

        public static async Task<int> RunAsync(string command, string[] args, Jarvis.Core.Infrastructure.AppPaths paths)
        {
            switch (command)
            {
                case "help" or "--help" or "-h":
                    Console.WriteLine(Help);
                    return 0;
                case "--version" or "version":
                    Console.WriteLine(typeof(Cli).Assembly.GetName().Version?.ToString(3));
                    return 0;
                case "logs":
                    Console.WriteLine("journalctl -u jarvis -f");
                    return 0;
            }
            var config = ServerConfig.LoadOrDefault(ServerPaths.ConfigFile(paths), out _);
            string key;
            try
            {
                key = File.ReadAllText(ServerPaths.ControlKeyFile(paths)).Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("Can't read JARVIS's control key. Use the \"jarvis\" command (it runs as the jarvis account), and check the service runs: sudo systemctl status jarvis");
                return 1;
            }
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{config.Link.Port}/"), Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.Add(ServerApp.ControlHeader, key);
            try
            {
                return command switch
                {
                    "status" => Status(await Get(http, "local/status")),
                    "pair" or "pair-phone" => Pair(await Post(http, "local/pair", new JsonObject()), config.Link.Port),
                    "pair-agent" => PairAgent(await Post(http, "local/pair-agent", new JsonObject())),
                    "computers" => Computers(await Get(http, "local/status")),
                    "pair-pc" => await PairPcAsync(http, args),
                    "enroll" => await EnrollAsync(http),
                    "ask" => Ask(await Post(http, "local/ask", new JsonObject { ["text"] = string.Join(' ', args.Where(a => a is not ("--speak" or "--check"))), ["speak"] = args.Contains("--speak"), ["check"] = args.Contains("--check") })),
                    "say" => Said(await Post(http, "local/say", new JsonObject { ["text"] = string.Join(' ', args) })),
                    "mute" => Listen(await Post(http, "local/listen", new JsonObject { ["mode"] = "off" })),
                    "unmute" => Listen(await Post(http, "local/listen", new JsonObject { ["mode"] = "" })),
                    "mic" => await MicAsync(http, args),
                    "tv" => await TvAsync(http, args),
                    "devices" => Devices(await Get(http, "local/status")),
                    "servers" => Servers(await Get(http, "local/servers")),
                    "connect" => await ConnectCli.RunAsync(args, body => Post(http, "local/connect", body)),
                    "disconnect" when args is ["google" or "canvas"] => ConnectCli.Tell(await Post(http, "local/disconnect", new JsonObject { ["kind"] = args[0] }), "Disconnected; the sign-in is erased here."),
                    "automations" => Automations(await Get(http, "local/automations")),
                    "alerts" => args switch
                    {
                        ["pair"] => AlertsPair(await Post(http, "local/pair", new JsonObject())),
                        ["test"] => AlertsTest(await Post(http, "local/alerts/test", new JsonObject())),
                        ["forget", var id] => Forgot(await Post(http, "local/alerts/forget", new JsonObject { ["id"] = id })),
                        _ => Alerts(await Get(http, "local/alerts")),
                    },
                    "forget" when args.Length == 1 => Forgot(await Post(http, "local/forget", new JsonObject { ["id"] = args[0] })),
                    _ => Unknown(command),
                };
            }
            catch (HttpRequestException)
            {
                Console.WriteLine("JARVIS isn't running. Start it: sudo systemctl start jarvis   (why it stopped: journalctl -u jarvis -n 50)");
                return 1;
            }
        }

        private static int PairAgent(JsonNode r)
        {
            var at = (r["addresses"] as JsonArray ?? []).Select(a => a!.ToString()).FirstOrDefault(a => a.StartsWith("100.", StringComparison.Ordinal));
            if (at is null) { Console.WriteLine("Tailscale isn't on here, and agents only work through it."); return 1; }
            Console.WriteLine($"""
                Code: {S(r, "code")}     (good for 3 minutes, for one computer)

                If the agent isn't on that computer yet:
                  Ubuntu:   in a terminal on its desktop, without sudo:
                            cd "$(mktemp -d)" && curl -fsS http://{at}:{S(r, "port")}/agent/get/ubuntu | tar xz && bash jarvis-agent/install.sh
                  Windows:  open http://{at}:{S(r, "port")}/agent/get/windows in its browser, unpack the zip, and double-click "Install JARVIS Agent"
                It asks for the code. If it has run out by then: jarvis pair-agent
                """);
            return 0;
        }

        private static int Computers(JsonNode s)
        {
            foreach (var c in s["computers"] as JsonArray ?? []) Console.WriteLine($"  {S(c, "name"),-22} {S(c, "state")}{(S(c, "device") is { Length: > 0 } id ? $"   ({id})" : "")}");
            return 0;
        }

        private static async Task<JsonNode> Get(HttpClient http, string path) =>
            JsonNode.Parse(await http.GetStringAsync(path)) ?? new JsonObject();

        private static async Task<JsonNode> Post(HttpClient http, string path, JsonObject body)
        {
            using var response = await http.PostAsync(path, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
            return JsonNode.Parse(await response.Content.ReadAsStringAsync()) ?? new JsonObject();
        }

        private static string S(JsonNode? node, string name) => node?[name]?.ToString() ?? "";

        private static int Unknown(string command)
        {
            Console.WriteLine($"\"{command}\" isn't a jarvis command.\n");
            Console.WriteLine(Help);
            return 2;
        }

        private static int Status(JsonNode s)
        {
            var pc = s["pc"];
            var h = s["health"];
            Console.WriteLine($"""
                JARVIS server {S(s, "version")}: {S(s, "state")}
                  Listening:   {S(s, "listen_mode") switch { "wake" => "for \"Hey Jarvis\"", "addressed" => "no wake word (requests said to him)", "name" => "only with \"Jarvis\"", "off" => "muted", var m => m }}, room mic {(s["mic"]?.GetValue<bool>() == true ? "on" : "off")}
                  Your voice:  {S(s, "voice_only")}
                  Voice:       {(s["voice_ready"]?.GetValue<bool>() == true ? "ready" : "not set up")}    Speech-to-text: {(s["speech_ready"]?.GetValue<bool>() == true ? "ready" : "not set up")}    Model: {S(s, "model")}{(s["model_ready"]?.GetValue<bool>() == true ? "" : " (not ready: Ollama or the model is missing)")}
                  Memory:      {S(s, "memory_facts")} fact(s)    Dashboard: http://127.0.0.1:{S(s, "port")}/
                  Desktop:     {(s["desktop"]?.GetValue<bool>() == true ? "ready (JARVIS can control the TV desktop)" : "not reachable: log out of Ubuntu and back in once")}
                  PC:          {(pc?["linked"]?.GetValue<bool>() != true ? "not linked (jarvis pair-pc)" : pc?["online"]?.GetValue<bool>() == true ? "on" : "off")}{(pc?["can_wake"]?.GetValue<bool>() == true ? "" : ", Wake-on-LAN not set (pc.mac)")}
                  Server:      CPU {S(h, "cpu_percent")}%, memory {S(h, "mem_used_gb")} of {S(h, "mem_total_gb")} GB, disk {S(h, "disk_free_gb")} GB free{(h?["cpu_temp_c"] is null ? "" : $", {S(h, "cpu_temp_c")} °C")}
                  Address:     {string.Join(", ", (s["addresses"] as JsonArray ?? []).Select(a => a?.ToString()))} port {S(s, "port")}
                  Devices:     {(s["devices"] as JsonArray)?.Count ?? 0} paired
                """);
            if (S(s["last"], "heard") is { Length: > 0 } heard) Console.WriteLine($"  Last:        \"{heard}\" → \"{S(s["last"], "reply")}\"");
            return 0;
        }

        private static int Pair(JsonNode s, int port)
        {
            // iOS lets the iPhone app use plain HTTP to 192.168.x.x and to short names, but not to Tailscale's 100.x
            // addresses, so for Tailscale the app is given this server's name (MagicDNS finds it).
            var all = (s["addresses"] as JsonArray ?? []).Select(a => a?.ToString() ?? "").ToList();
            var addresses = all.Where(a => !a.StartsWith("100.", StringComparison.Ordinal)).ToList();
            var forPhone = addresses.Select(a => $"{a}:{port}   (home Wi-Fi only)").ToList();
            if (all.Count > addresses.Count) forPhone.Insert(0, $"{Environment.MachineName.ToLowerInvariant()}:{port}   (from anywhere, with Tailscale on)");
            Console.WriteLine($"""

                Pairing code:   {S(s, "code")}      (good for 3 minutes, one device)

                In the JARVIS iPhone app, enter this server's address and the code:
                  {string.Join("\n  ", forPhone)}
                For the Windows JARVIS, run in PowerShell in the Jarvis folder:
                  scripts\pair-server.ps1 -Server {addresses.FirstOrDefault() ?? "SERVER-IP"} -Code {S(s, "code")}

                """);
            return 0;
        }

        private static async Task<int> PairPcAsync(HttpClient http, string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("""
                    Usage: jarvis pair-pc PC-IP CODE
                      1. On the PC, open the JARVIS HUD > Voice & mic > Phone, turn the Phone link on, press "Pair a phone".
                      2. Run this with the PC's address and the 6-digit code it shows, e.g.  jarvis pair-pc 192.168.1.20 123456
                    """);
                return 2;
            }
            var result = await Post(http, "local/pair-pc", new JsonObject { ["address"] = args[0], ["code"] = args[1] });
            Console.WriteLine(result["ok"]?.GetValue<bool>() == true
                ? $"Linked to JARVIS on {S(result, "pc")}. Try: jarvis ask \"what's open on my PC?\""
                : $"Not linked: {S(result, "problem")}");
            return result["ok"]?.GetValue<bool>() == true ? 0 : 1;
        }

        private static async Task<int> EnrollAsync(HttpClient http)
        {
            Console.WriteLine("Your voice only: JARVIS learns your voice from three short recordings on the room mic.");
            Console.WriteLine("Speak normally, from where you usually sit, for about 6 seconds each time (read anything aloud).\n");
            for (var i = 1; i <= 3; i++)
            {
                Console.Write($"Recording {i} of 3 starts in 2 seconds... ");
                await Task.Delay(2000);
                Console.WriteLine("talk now.");
                var result = await Post(http, "local/enroll", new JsonObject { ["seconds"] = 6 });
                if (S(result, "problem") is { Length: > 0 } problem)
                {
                    Console.WriteLine($"  That one didn't work: {problem}");
                    i--;
                    Console.Write("  Try again? [Y/n] ");
                    if ((Console.ReadLine() ?? "").Trim().StartsWith('n')) return 1;
                    continue;
                }
                Console.WriteLine($"  Got it ({S(result, "samples")} recordings so far).");
            }
            Console.WriteLine("\nDone. From now on only your voice can give JARVIS orders in the room (the TV and guests can't).");
            return 0;
        }

        private static int Ask(JsonNode s)
        {
            Console.WriteLine($"JARVIS ({S(s, "act")}): {S(s, "reply")}");
            if (S(s, "problem") is { Length: > 0 } problem) Console.WriteLine($"  problem: {problem}");
            return S(s, "problem").Length == 0 ? 0 : 1;
        }

        private static int Said(JsonNode s)
        {
            Console.WriteLine(s["ok"]?.GetValue<bool>() == true ? "Said it on the room speaker." : $"Couldn't say it: {S(s, "problem")}");
            return s["ok"]?.GetValue<bool>() == true ? 0 : 1;
        }

        private static int Listen(JsonNode s)
        {
            Console.WriteLine(S(s, "mode") == "off" ? "Muted: JARVIS ignores the room mic until you run jarvis unmute (or restart him)." : "Listening again.");
            return 0;
        }

        private static async Task<int> TvAsync(HttpClient http, string[] args)
        {
            Task<JsonNode> Tell(string what, string value) => Post(http, "local/tv", new JsonObject { ["what"] = what, ["value"] = value });
            var s = await Tell(args.FirstOrDefault() ?? "", string.Join(' ', args.Skip(1)));
            if (args is ["pair", ..] && s["ok"]?.GetValue<bool>() == true)
            {
                Console.Write("The TV is showing a code. Type it here: ");
                s = await Tell("code", Console.ReadLine() ?? "");
            }
            while (args is ["learn"] && s["learning"]?.GetValue<bool>() == true)
            {
                Console.Write($"{S(s, "say")} ");
                if (Console.ReadLine() is not { } typed) return 1;
                s = await Tell("learn", typed.Trim() is "1" or "2" or "3" or "4" ? typed.Trim() : "none");
            }
            if (S(s, "say") is { Length: > 0 } say) Console.WriteLine(say);
            if (args.Length > 0) return s["ok"]?.GetValue<bool>() == true ? 0 : 1;
            bool Yes(string name) => s[name]?.GetValue<bool>() == true;
            Console.WriteLine($"""
                TV:            {(Yes("paired") ? S(s, "name") : "not paired (jarvis tv pair)")}: {(!Yes("connected") ? S(s, "problem") : Yes("on") ? $"on, showing {S(s, "front")}, volume {S(s, "volume")}{(Yes("muted") ? ", muted" : "")}" : "off")}
                You're on:     {S(s, "active_name")}{(Yes("confirmed") ? "" : " (you haven't confirmed seeing it since the last switch)")}
                Inputs:        {string.Join(", ", (s["inputs"] as JsonArray ?? []).Select(i => $"HDMI {S(i, "port")} {S(i, "name")}{(i?["seen"]?.GetValue<bool>() == true ? "" : i?["known"]?.GetValue<bool>() == true ? " (not confirmed)" : " (not learned: jarvis tv learn)")}"))}
                His voice:     {(S(s, "away_sound") is { Length: > 0 } away ? $"{away} while the TV shows something else" : "only heard while the TV shows Server 2 (jarvis tv sound NAME)")}
                """);
            return 0;
        }

        private static async Task<int> MicAsync(HttpClient http, string[] args)
        {
            if (args.Length == 1) { Console.WriteLine(Help); return 2; }
            JsonNode s;
            if (args.Length == 0) s = await Post(http, "local/room", new JsonObject());
            else
            {
                var value = string.Join(' ', args.Skip(1));
                s = await Post(http, "local/room", new JsonObject { ["what"] = args[0] == "use" ? "microphone" : args[0], ["value"] = value });
                // Choosing a microphone means wanting to be heard: from off, it goes on with the wake word.
                if (args[0] == "use" && S(s, "problem_change").Length == 0 && S(s, "mode") is "off") s = await Post(http, "local/room", new JsonObject { ["what"] = "mode", ["value"] = "wake" });
            }
            if (S(s, "problem_change") is { Length: > 0 } no) { Console.WriteLine(no); return 1; }
            bool Yes(string name) => s[name]?.GetValue<bool>() == true;
            string List(string name) => string.Join(", ", (s[name] as JsonArray ?? []).Select(x => S(x, "name") + (x?["current"]?.GetValue<bool>() == true || (S(x, "id") is { Length: > 0 } id && id == S(s, "microphone_id")) ? " (in use)" : "")));
            Console.WriteLine($"""
                Microphone:    {(S(s, "microphone") is { Length: > 0 } m ? m : "none chosen (jarvis mic use NAME)")}: {(Yes("hearing") ? $"on{(Yes("echo_cancelled") ? ", echo and noise removed" : ", without the echo canceller")}" : S(s, "problem") is { Length: > 0 } p ? p : "off")}
                  can be:      {List("microphones")}
                Sound out:     {List("outputs")}, volume {S(s, "volume")}%
                Listening:     {S(s, "mode")}{(S(s, "mode") == "wake" ? Yes("wake_ready") ? $", for \"Hey Jarvis\" (sensitivity {S(s, "sensitivity")}), then {S(s, "conversation_seconds")} s after the last word" : $", but the wake word isn't working: {S(s, "wake_problem")}" : "")}
                Interrupting:  {(Yes("interrupt") ? "talk over him and he stops" : "only the wake word stops him")}
                Your voice:    {(Yes("voice_only") ? "only yours gives orders" : "not recorded: anyone can give orders (jarvis enroll)")}
                """);
            return Yes("hearing") || S(s, "mode") == "off" ? 0 : 1;
        }

        private static int Servers(JsonNode s)
        {
            Console.WriteLine(s.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }

        private static int Automations(JsonNode s)
        {
            var all = s["workflows"] as JsonArray ?? [];
            Console.WriteLine($"n8n at {S(s, "n8n")}, key {(s["key"]?.GetValue<bool>() == true ? "in place" : "missing")}. {(all.Count == 0 ? "No approved workflows." : "Approved workflows:")}");
            foreach (var w in all)
            {
                Console.WriteLine($"  {S(w, "id")}{(w?["enabled"]?.GetValue<bool>() == true ? "" : " (off)")}: {S(w, "description")}\n      permission: {S(w, "permission")}{(S(w, "parameters") is { Length: > 0 } p ? $"\n      parameters: {p}" : "")}\n      say: {S(w, "phrases")}");
            }
            return 0;
        }

        private static int AlertsPair(JsonNode s)
        {
            Console.WriteLine($"""

                Code:   {S(s, "code")}      (good for 3 minutes, one phone)

                On the iPhone, with Tailscale on, open Jarvis Alerts from the Home Screen and type it.
                Not there yet? In Safari open this server's Tailscale address (https://…, see: tailscale serve status), then Share > Add to Home Screen.

                """);
            return 0;
        }

        private static int AlertsTest(JsonNode s)
        {
            var (sent, arrived) = (s["sent"]?.GetValue<bool>() == true, s["arrived"]?.GetValue<bool>() == true);
            Console.WriteLine(arrived ? "Arrived: the phone confirmed it." : sent ? "The push service took it, but the phone hasn't confirmed it (it needs Tailscale on for that)." : $"Not sent: {S(s, "problem")}.");
            return arrived ? 0 : 1;
        }

        private static int Alerts(JsonNode s)
        {
            Console.WriteLine($"Last check: {S(s, "last_round")}. {S(s, "delivery")}");
            foreach (var (title, name) in new[] { ("Phones", "phones"), ("Incidents", "incidents"), ("Notifications", "notices") })
            {
                var rows = s[name] as JsonArray ?? [];
                Console.WriteLine($"\n{title}:{(rows.Count == 0 ? " none" : "")}");
                foreach (var row in rows) Console.WriteLine(row is JsonObject p ? $"  {S(p, "id")}  {S(p, "name")}, since {S(p, "since")}" : $"  {row}");
            }
            return 0;
        }

        private static int Devices(JsonNode s)
        {
            var devices = s["devices"] as JsonArray ?? [];
            if (devices.Count == 0) Console.WriteLine("No devices paired. Run: jarvis pair");
            foreach (var d in devices) Console.WriteLine($"  {S(d, "id")}  {S(d, "kind"),-6} {S(d, "name")}");
            return 0;
        }

        private static int Forgot(JsonNode s)
        {
            Console.WriteLine(s["forgotten"]?.GetValue<bool>() == true ? "Forgotten: it has to pair again to use JARVIS." : "No device with that ID (jarvis devices lists them).");
            return 0;
        }

        /// <summary>"jarvis cameras": what's plugged in, by what it is; "test" also takes one picture with each camera that has a job.</summary>
        public static async Task<int> CamerasAsync(ServerConfig config, string[] args)
        {
            var plugged = V4l2Cameras.Plugged();
            if (plugged.Count == 0) Console.WriteLine("No USB camera is plugged in.");
            foreach (var c in plugged)
            {
                var job = config.Vision.Cameras.Find(s => s.Usb.Equals($"{c.Vendor}:{c.Product}", StringComparison.OrdinalIgnoreCase) && (s.Serial.Length == 0 || s.Serial == c.Serial));
                Console.WriteLine($"{c.Name}\n  usb {c.Vendor}:{c.Product}{(c.Serial.Length > 0 ? $", serial {c.Serial}" : ", no serial number")}, port {c.Port}, now {c.Device}\n  role: {job?.Role ?? "none"}");
                foreach (var a in V4l2Cameras.Abilities(c.Device)) Console.WriteLine($"  {a}");
            }
            if (args is not ["test", ..]) return 0;
            using var cameras = new V4l2Cameras(config.Vision.Cameras);
            var book = new Jarvis.Core.Vision.CameraBook(cameras);
            var bad = 0;
            foreach (var c in book.All())
                foreach (var fine in new[] { false, true })
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var shot = await book.TakeAsync(c, fine, CancellationToken.None);
                    if (shot.Jpeg is null) bad++;
                    var p = shot.Jpeg is { } j ? Jarvis.Core.Vision.JpegPicture.Read(j) : null;
                    Console.WriteLine(p is null ? $"FAIL  {c.Role}: {shot.Problem}" : $"ok    {c.Role}: {p.Width}x{p.Height}, {shot.Jpeg!.Length / 1024} KB, brightness {p.Brightness:0}, contrast {p.Contrast:0}, {clock.ElapsedMilliseconds} ms");
                    if (args is [_, var folder] && shot.Jpeg is { } picture && Directory.Exists(folder)) await File.WriteAllBytesAsync(Path.Combine(folder, $"{c.Role}{(fine ? "-fine" : "")}.jpg"), picture);
                }
            return bad == 0 ? 0 : 1;
        }

        /// <summary>"jarvis check": the settings, the files and the tools, without starting anything.</summary>
        public static async Task<int> CheckAsync(ServerConfig config, Jarvis.Core.Infrastructure.AppPaths paths, int settingProblems)
        {
            var bad = settingProblems;
            void Line(bool ok, string what, string detail)
            {
                if (!ok) bad++;
                Console.WriteLine($"  {(ok ? "OK  " : "FIX ")} {what}: {detail}");
            }
            Console.WriteLine($"JARVIS server check ({paths.Root})");
            Line(settingProblems == 0, "settings", settingProblems == 0 ? ServerPaths.ConfigFile(paths) : $"{settingProblems} problem(s) above");
            Line(File.Exists(paths.Resolve(config.Speech.ServerExe)), "speech program", paths.Resolve(config.Speech.ServerExe));
            Line(File.Exists(paths.Resolve(config.Speech.Model)), "speech model", paths.Resolve(config.Speech.Model));
            var native = paths.Resolve(config.Voice.NativeFolder);
            Line(File.Exists(Path.Combine(native, "libsherpa-onnx-c-api.so")), "sherpa-onnx", native);
            Line(File.Exists(Path.Combine(paths.Resolve(config.Voice.KokoroFolder), "voices.bin")), "Kokoro voice", paths.Resolve(config.Voice.KokoroFolder));
            Line(File.Exists(paths.Resolve(config.Listen.VadModel)), "voice detector", paths.Resolve(config.Listen.VadModel));
            Line(File.Exists(paths.Resolve(config.VoiceOnly.Model)), "voice check model", paths.Resolve(config.VoiceOnly.Model));
            Line(Which("arecord") && Which("aplay"), "ALSA tools", Which("arecord") ? "arecord and aplay found" : "sudo apt install alsa-utils");
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var tags = await http.GetFromJsonAsync<JsonObject>(config.Model.OllamaUrl.TrimEnd('/') + "/api/tags");
                var has = (tags?["models"] as JsonArray)?.Any(m => S(m, "name") is var n && (n == config.Model.Name || n == config.Model.Name + ":latest")) == true;
                Line(has, "model", has ? $"{config.Model.Name} in Ollama" : $"{config.Model.Name} missing: ollama pull {config.Model.Name}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                Line(false, "model", $"Ollama isn't answering at {config.Model.OllamaUrl}");
            }
            Line(WakeOnLan.TryParseMac(config.Pc.Mac, out _), "Wake-on-LAN", string.IsNullOrEmpty(config.Pc.Mac) ? "set pc.mac to wake the PC by voice" : config.Pc.Mac);
            Console.WriteLine(bad == 0 ? "\nAll good." : $"\n{bad} thing(s) to fix. The installer adds missing files: rerun it.");
            return bad == 0 ? 0 : 1;
        }

        private static bool Which(string tool) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':').Any(d => File.Exists(Path.Combine(d, tool)));
    }
}
