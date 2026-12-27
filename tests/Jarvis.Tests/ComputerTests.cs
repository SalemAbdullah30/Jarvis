using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>Several computers: which one is meant, what's asked first on one with production on it, and the signed line to an agent.</summary>
internal static class ComputerTests
{
    private static readonly Computer One = new("server1", "Server 1", "ubuntu") { Production = true }, Pc = new("pc", "Main PC", "windows"), Laptop = new("living-room-laptop", "Living room laptop", "ubuntu");
    private static readonly Computer[] All = [One, Pc, Laptop];

    public static void Add(TestRunner t)
    {
        t.Test("Computers: which one he names, and the order without it", () =>
        {
            foreach (var (said, id, order) in new[]
            {
                ("Open YouTube on Server 1.", "server1", "Open YouTube"), ("On server one, open the terminal", "server1", "open the terminal"), ("Open the terminal on Server 1 on the right", "server1", "Open the terminal on the right"),
                ("open notepad on my PC", "pc", "open notepad"), ("open notepad on my main pc please", "pc", "open notepad"), ("play something on the living room laptop", "living-room-laptop", "play something"),
                ("open Firefox on Server 2", "server2", "open Firefox"), ("minimize it on your screen", "server2", "minimize it"), ("What's on Server 1's screen?", "server1", "what's on my screen"),
            })
            {
                var n = ComputerTalk.Named(said, All);
                t.Equal($"{id}|{order}", $"{n?.Id}|{n?.Order}");
            }
            foreach (var no in new[] { "put Firefox on the left", "open YouTube", "how is Server 1 doing", "move it to the other screen", "turn on the TV", "put it on the screen" }) t.Null(ComputerTalk.Named(no, All));
            // Not added yet: still that one, never quietly this one.
            t.Equal("server1", ComputerTalk.Named("open Firefox on server 1", [])?.Id); t.Equal("pc", ComputerTalk.Named("open Steam on my pc", [])?.Id);
        });
        t.Test("Computers: a Windows PC without a monitor", () =>
        {
            const string card = @"PCI\VEN_10DE&DEV_2684\4&1", tv = @"DISPLAY\SAM7346\5&1a2b&0&UID4352";
            t.True(MonitorCheck.Real(tv, card));
            t.False(MonitorCheck.Real(@"DISPLAY\Default_Monitor\5&1a2b&0&UID0", card)); // what Windows shows when nothing is there
            foreach (var made in new[] { @"SWD\JarvisScreen\Screen", @"swd\x\y", @"ROOT\DISPLAY\0000" }) t.False(MonitorCheck.Real(@"DISPLAY\MTT1337\1&2", made));
            t.False(MonitorCheck.Virtual(now: false, real: false, same: 1)); t.True(MonitorCheck.Virtual(false, false, 2));
            t.True(MonitorCheck.Virtual(true, true, 1)); t.False(MonitorCheck.Virtual(true, true, 2)); t.True(MonitorCheck.Virtual(true, false, 9));
        });
        t.Test("Computers: power, screen and health", () =>
        {
            t.Equal(("server1", PowerVerb.Restart), ComputerTalk.Power("restart Server 1", All)); t.Equal(("pc", PowerVerb.Wake), ComputerTalk.Power("Turn on my main PC.", All)); t.Equal(("pc", PowerVerb.ShutDown), ComputerTalk.Power("shut my pc down", All));
            t.Equal(("living-room-laptop", PowerVerb.Sleep), ComputerTalk.Power("put the living room laptop to sleep", All));
            foreach (var no in new[] { "restart the container web on server 1", "turn on the tv", "restart nginx on server one", "restart firefox", "turn on server 1's monitoring" }) t.Null(ComputerTalk.Power(no, All));
            t.Equal("server1", ComputerTalk.Screen("show me Server 1's screen", All)); t.Equal("pc", ComputerTalk.Screen("stream the desktop of my PC", All)); t.Equal("", ComputerTalk.Screen("show me the desktop live", All)); t.Equal("server2", ComputerTalk.Screen("show me your screen live", All));
            foreach (var no in new[] { "show me the desktop folder", "show me my desk live", "open the screen settings", "what's on my screen" }) t.Null(ComputerTalk.Screen(no, All));
            t.Equal("pc", ComputerTalk.Health("How is my PC doing?", All)); t.Null(ComputerTalk.Health("how are you doing", All));
        });
        t.Test("Computers: the one spoken of stays meant, until he chooses", () =>
        {
            var (f, now) = (new ComputerFocus(), new DateTime(2026, 12, 27, 15, 0, 0));
            t.Equal("server2", f.For("server2", now));
            f.Name("server1", "server2", now);
            t.Equal("server1", f.For("server2", now.AddMinutes(9))); f.Used("server1", now.AddMinutes(9)); t.Equal("server1", f.For("server2", now.AddMinutes(18)));
            t.Equal("server2", f.For("server2", now.AddMinutes(20))); t.Equal("pc", f.For("pc", now.AddMinutes(10)));
        });
        t.Test("Computers: added and removed without a change to the program", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"computers-{Guid.NewGuid():N}.json");
            try
            {
                var book = new ComputerBook(file);
                t.Equal("server1", ComputerBook.IdFor("Server 1")); t.Equal("pc", ComputerBook.IdFor("Main PC")); t.Equal("living-room-laptop", ComputerBook.IdFor("Living room laptop")); t.True(ComputerBook.IdFor("Server2") != "");
                book.Put(One with { Desk = "aa" }); book.Put(Laptop with { Desk = "bb" });
                t.NotNull(book.Refuse("x", "server one")); t.NotNull(book.Refuse("x", "Jarvis")); t.NotNull(book.Refuse("x", "a/../b")); t.Null(book.Refuse("server1", "Server 1")); t.Null(book.Refuse("x", "Office PC"));
                var again = new ComputerBook(file);
                t.Equal("server1", again.Of("aa")?.Id); t.True(again.Find("server1")!.Production); t.True(again.Remove("server1")); t.Null(new ComputerBook(file).Find("server1")); t.Null(again.Of(""));
            }
            finally { File.Delete(file); }
        });
        t.Test("Computers: the name typed at pairing and the watched machine are one computer", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"computers-{Guid.NewGuid():N}.json");
            try
            {
                var book = new ComputerBook(file);
                book.Put(new Computer("main-server", "Main Server", "ubuntu") { Desk = "aa", Production = true });
                t.True(book.Identify("main-server", "server1", ["Server One", "production server"])); t.True(book.Identify("server1", "server1", ["Server One", "production server"]));
                book = new ComputerBook(file);
                t.Equal(1, book.All.Count); t.Equal("server1", book.Of("aa")?.Id); t.Equal("Main Server", book.Find("server1")?.Name); t.True(book.Find("server1")!.Production); t.Equal("server1", book.Now("main-server")); t.Equal("server1", book.Find("main-server")?.Id);
                foreach (var name in new[] { "Main Server", "Server 1", "server one", "the production server", "my main server" }) { t.Equal("server1", ComputerTalk.Called(name, book.All)?.Id, name); t.Equal("server1|open YouTube", ComputerTalk.Named($"open YouTube on {name}", book.All) is { } n ? $"{n.Id}|{n.Order}" : "", name); }
                t.NotNull(book.Refuse("x", "Server 1")); t.Equal("how full is Server One's disk", ComputerTalk.CalledAs("how full is Main Server's disk", book.Find("server1")!, "Server One")); t.Null(ComputerTalk.CalledAs("how full is the disk", book.Find("server1")!, "Server One"));
                // A second pairing isn't quietly put in the first one's place.
                book.Put(new Computer("other", "Other") { Desk = "bb" }); t.False(book.Identify("other", "server1", ["Server One"])); t.Equal("aa", book.Find("server1")?.Desk);
            }
            finally { File.Delete(file); }
        });
        t.Test("Computers: opening and placing in one sentence, however he says it", () =>
        {
            foreach (var (said, side) in new[]
            {
                ("Open YouTube on Server One and make it to the left side", "left"), ("Open YouTube and move the window to the left side of the screen", "left"), ("open YouTube on Main Server and move it to the left", "left"),
                ("on server 1 open YouTube and put it on the right", "right"), ("open YouTube on the left on Server 1", "left"), ("open YouTube on Server 1 on the left side", "left"), ("Open YouTube then move its window to the right half", "right"),
                ("open YouTube, and make it go to the left", "left"), ("open youtube and snap it to the left", "left"), ("open YouTube and bring it to the left side", "left"), ("Open YouTube on Server 1, then make the window on the left", "left"),
            })
            {
                var order = ComputerTalk.Named(said, [One with { Aliases = ["Main Server"] }])?.Order ?? said;
                var all = ContextOrders.ParseAll(order);
                t.Equal($"Open youtube|Place {side}", all.Count == 2 ? $"{all[0].Kind} {all[0].Target.Name.ToLowerInvariant()}|{all[1].Kind} {(Placement.Spot(all[1].Value) is { H: 1 } p ? p.X == 0 ? "left" : "right" : all[1].Value)}" : $"{all.Count} orders", said);
                t.True(all.Count == 2 && all[1].Target.Kind is RefKind.It or RefKind.This, said);
            }
            foreach (var no in new[] { "make a folder called left", "make it louder", "bring it back", "make it bigger" }) t.True(ContextOrders.ParseAll(no).All(o => o.Kind != DesktopKind.Place || o.Value.StartsWith('~')), no);
        });
        t.Test("Computers: with production on it, some things are asked and some refused", () =>
        {
            WindowInfo term = new("1", "Terminal", "org.gnome.Ptyxis.desktop", Focused: true), web = new("2", "Firefox", "firefox.desktop");
            t.True(AgentGuard.Refuse(new(DesktopKind.Close, WindowId: "1"), [term, web])!.EndsWith(AgentGuard.Asks)); t.Null(AgentGuard.Refuse(new(DesktopKind.Close, Value: AgentGuard.Confirmed, WindowId: "1"), [term, web])); t.Null(AgentGuard.Refuse(new(DesktopKind.Close, WindowId: "2"), [term, web]));
            t.Equal(AgentGuard.NotHere, AgentGuard.Refuse(new(DesktopKind.Type, Value: "docker stop web"), [term, web])); t.Equal(AgentGuard.NotHere, AgentGuard.Refuse(new(DesktopKind.Press, Value: "enter"), [term])); t.Null(AgentGuard.Refuse(new(DesktopKind.Type, Value: "hello"), [term with { Focused = false }, web with { Focused = true }]));
            var home = Directory.CreateTempSubdirectory("home").FullName;
            try
            {
                Directory.CreateDirectory(Path.Combine(home, "Documents", "site", "src")); File.WriteAllText(Path.Combine(home, "Documents", "site", "docker-compose.yml"), ""); Directory.CreateDirectory(Path.Combine(home, "Documents", "letters"));
                t.True(AgentGuard.Project(home, Path.Combine(home, "Documents", "site"))); t.True(AgentGuard.Project(home, Path.Combine(home, "Documents", "site", "src"))); t.True(AgentGuard.Project(home, Path.Combine(home, "Documents"))); t.False(AgentGuard.Project(home, Path.Combine(home, "Documents", "letters")));
            }
            finally { Directory.Delete(home, true); }
        });
        t.Test("Agent line: what's sent arrives, and nothing made up, changed or repeated does", () => LineAsync(t).GetAwaiter().GetResult());
        t.Test("Lights: colours, warmth, rooms and how they are", () =>
        {
            foreach (var (said, verb, level, value) in new[] { ("Dim my bedroom lights to 30 percent.", "level", 30, ""), ("make the lights blue", "color", 0, "0000ff"), ("set the desk lamp to warm white", "warmth", 2700, ""), ("set the lights to 3000 kelvin", "warmth", 3000, ""), ("make the lights brighter", "brighter", 0, ""), ("dim the lights", "dimmer", 0, ""), ("are the bedroom lights on", "state", 0, ""), ("turn off all the lights", "off", 0, "") })
                t.Equal($"{verb} {level} {value}", HomeDevices.Parse(said) is { } o ? $"{o.Verb} {o.Level} {o.Value}" : "nothing");
            var lamps = new Lamps();
            var home = new HomeDevices([new("a", "Bed lamp", "light", "test", Room: "bedroom", Enabled: true), new("b", "Desk lamp", "light", "test", Room: "office", Enabled: true)], [lamps]);
            t.True(home.HandleAsync("dim the bedroom lights to 30 percent", true, default).Result!.Value.Ok); t.Equal("a level", string.Join(",", lamps.Did)); lamps.Did.Clear();
            t.True(home.HandleAsync("turn off all the lights", true, default).Result!.Value.Ok); t.Equal("a off,b off", string.Join(",", lamps.Did)); lamps.Did.Clear();
            t.False(home.HandleAsync("turn on the kitchen lights", true, default).Result!.Value.Ok); t.False(home.HandleAsync("turn on the lights", false, default).Result!.Value.Ok); t.Equal(0, lamps.Did.Count);
        });
    }

    private sealed class Lamps : IHomeDriver
    {
        public List<string> Did { get; } = [];
        public string Name => "test";
        public Task<(bool Ok, string Say)> DoAsync(HomeDevice device, HomeOrder order, CancellationToken ct) { Did.Add($"{device.Id} {order.Verb}"); return Task.FromResult((true, "")); }
    }

    private static async Task LineAsync(TestRunner t)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        async Task<(TcpClient A, TcpClient B)> PairAsync() { var a = new TcpClient(); var b = listener.AcceptTcpClientAsync(); await a.ConnectAsync((IPEndPoint)listener.LocalEndpoint); return (a, await b); }
        async Task<bool> Refused(AgentWire wire) { try { return await wire.ReceiveAsync(default) is null; } catch (InvalidDataException) { return true; } }

        var (x, y) = await PairAsync();
        using (x) using (y)
        {
            using AgentWire server = new(x.GetStream(), "key", "n1", true), agent = new(y.GetStream(), "key", "n1", false);
            await server.SendAsync(new() { ["id"] = 1, ["text"] = new string('ش', 200_000) }, default); await server.SendAsync(new() { ["id"] = 2 }, default);
            t.Equal(200_000, (await agent.ReceiveAsync(default))!["text"]!.ToString().Length); t.Equal(2, (await agent.ReceiveAsync(default))!["id"]!.GetValue<int>());
            await agent.SendAsync(new() { ["answer"] = 1 }, default); t.Equal(1, (await server.ReceiveAsync(default))!["answer"]!.GetValue<int>());
        }
        foreach (var (key, nonce, asServer) in new[] { ("other", "n1", true), ("key", "n2", true), ("key", "n1", false) })
        {
            var (a, b) = await PairAsync();
            using (a) using (b)
            {
                using AgentWire from = new(a.GetStream(), key, nonce, asServer), to = new(b.GetStream(), "key", "n1", false);
                await from.SendAsync(new() { ["id"] = 1 }, default);
                t.True(await Refused(to));
            }
        }
        // The same bytes a second time.
        var (c, d) = await PairAsync();
        using (c) using (d)
        {
            var kept = new MemoryStream();
            using (var from = new AgentWire(kept, "key", "n1", true)) await from.SendAsync(new() { ["id"] = 1 }, default);
            using var to = new AgentWire(d.GetStream(), "key", "n1", false);
            await c.GetStream().WriteAsync(kept.ToArray()); await c.GetStream().WriteAsync(kept.ToArray());
            t.NotNull(await to.ReceiveAsync(default)); t.True(await Refused(to));
        }
        var picture = new MemoryStream(AgentWire.Picture([1, 2, 3], new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc)));
        t.Equal(3, (await AgentWire.NextPictureAsync(picture, default))!.Value.Data.Length); t.Null(await AgentWire.NextPictureAsync(picture, default));
    }
}
