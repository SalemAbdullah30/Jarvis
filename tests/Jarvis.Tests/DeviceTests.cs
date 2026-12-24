using Jarvis.Core.Devices;

namespace Jarvis.Tests;

/// <summary>His machines: which one he means, what he asks, and that only measured numbers are ever said.</summary>
internal static class DeviceTests
{
    private static readonly DeviceRegistry Two = new([
        new Device { Id = "server1", Name = "Server One", Aka = ["production server"], Url = "https://one.example", MachineId = "m1", Role = "production", Services = [new() { Name = "WCS", Url = "https://wcs.example" }, new() { Name = "Kuwait Gates", Url = "https://kg.example", Aka = ["KuwaitGates"] }] },
        new Device { Id = "server2", Name = "Server Two", Source = "local", Role = "JARVIS" },
    ]);

    private sealed class Pretend : IDeviceMonitor
    {
        public int Reads;
        public bool Down;
        public double Ram = 5.8;
        public Task<DeviceAnswer> ReadAsync(Device d, CancellationToken ct)
        {
            Reads++;
            if (!d.IsSelf && Down) return Task.FromResult(new DeviceAnswer(d, null, "it doesn't answer over Tailscale"));
            return Task.FromResult(new DeviceAnswer(d, d.IsSelf
                ? new DeviceReading { CpuPercent = 5, CpuTempC = 40, MemUsedGb = 3, MemTotalGb = 6.9, Disks = [new("/", 20, 233, 201)], Uptime = TimeSpan.FromHours(2), Processes = [new("ollama", 1500)], Containers = [] }
                : new DeviceReading
                {
                    CpuPercent = 2, CpuTempC = 28, MemUsedGb = Ram, MemTotalGb = 7.1, SwapUsedGb = 1, SwapTotalGb = 4, Disks = [new("/", 121, 232, 99)], Uptime = TimeSpan.FromDays(3), NetInMbps = 0.005, NetOutMbps = 12,
                    Processes = [new("mysqld", 900), new("node", 400), new("ollama", 100)], Containers = [new("aaaa1111bbbb", "", 0.1, 120), new("cccc2222dddd", "", 0, 60)],
                    Services = [new("WCS", true, "answers"), new("Kuwait Gates", false, "answers with error 502")], Alarms = [],
                }));
        }
    }

    private sealed class Talk
    {
        public readonly Pretend Machines = new();
        private readonly DeviceDialog _dialog;
        public DateTime Now = new(2026, 12, 24, 22, 0, 0);
        public Talk() => _dialog = new(Two, Machines);
        public string Say(string said, double after = 10) => _dialog.HandleAsync(said, Now = Now.AddSeconds(after), default).Result?.Say ?? "";
    }

    public static void Add(TestRunner t)
    {
        t.Test("devices: his own conversation, with a new measurement for every answer", () =>
        {
            var c = new Talk();
            var s = c.Say("How is Server One doing?");
            t.Equal("Server One is running, but Kuwait Gates answers with error 502.", s);
            t.Contains("Server One: processor at 2 percent and 28 degrees, RAM 5.8 of 7.1 gigabytes", c.Say("Tell me more"));
            t.Equal("Server One's processor is at 28 degrees.", c.Say("What is its temperature?"));
            c.Machines.Ram = 6.5;
            t.Equal("Server One is using 6.5 of 7.1 gigabytes of RAM, 92 percent. That's nearly full.", c.Say("And how much RAM is it using?"));
            t.Equal("On Server One, the most RAM goes to mysqld, 900 megabytes, then node with 400 megabytes and ollama with 100 megabytes.", c.Say("What is consuming the most RAM?"));
            t.Equal(5, c.Machines.Reads);
            var both = c.Say("Now compare it with your own server.");
            t.Contains("Temperature: Server One 28 degrees and my server 40 degrees.", both);
            t.Contains("RAM: Server One 6.5 of 7.1 gigabytes, 92 percent and my server 3 of 6.9 gigabytes, 43 percent.", both);
            t.Equal(7, c.Machines.Reads);
        });

        t.Test("devices: every way of naming a machine", () =>
        {
            var talk = new DeviceTalk(Two);
            var now = new DateTime(2026, 12, 24);
            foreach (var (said, ids) in new[]
                     {
                         ("How much RAM does Server 1 use?", "server1"), ("what's the first server's temperature", "server1"), ("How is the 1st server", "server1"), ("server number one status", "server1"),
                         ("is the production server ok", "server1"), ("How is your own server doing?", "server2"), ("how hot is your server", "server2"), ("How's Server Two?", "server2"),
                         ("How much RAM are you using?", "server2"), ("How are both servers doing?", "server1 server2"), ("how are my servers", "server1 server2"), ("temperature of all servers", "server1 server2"),
                         ("How's the server doing?", "server2"), ("CPU usage of server one and server two", "server1 server2"), ("How is server won doing", "server1"), ("Can you check my first server", "server1"), ("cpu temperature", "server2"),
                     })
                t.Equal(ids, string.Join(' ', talk.Parse(said, now)?.Devices.Select(d => d.Id) ?? []), said);
        });

        t.Test("devices: follow-ups keep the machine, the question, or both", () =>
        {
            var c = new Talk();
            c.Say("What's Server One's temperature?");
            t.Equal("My server's processor is at 40 degrees.", c.Say("And yours?"));
            t.Equal("Server One's processor is at 28 degrees.", c.Say("and the other one?"));
            t.Equal("Server One has been up for 3 days.", c.Say("How long has it been up?"));
            t.Contains("1 of 4 gigabytes of swap", c.Say("and swap?"));
            t.Contains("receiving 5 kilobits and sending 12 megabits", c.Say("what about the network"));
            t.Contains("2 containers running", c.Say("how many containers are running there?"));
            t.Contains("can't see their names or health", c.Say("are the containers healthy?"));
            t.Equal("I don't have a measurement of Server One's graphics card.", c.Say("How is its GPU?"));
            t.Contains("My server is hotter", c.Say("Which server is hotter?"));
            t.Contains("99 gigabytes free of 232", c.Say("how much space is left on server one"));
            t.Equal("WCS is up on Server One, sir. It answered just now.", c.Say("Is WCS up?"));
            t.Contains("Kuwait Gates on Server One isn't well", c.Say("Is KuwaitGates working?"));
            t.Contains("Up: WCS", c.Say("Are the production services healthy on the first server?"));
            t.Equal("", c.Say("What's the temperature?", 3600)); // an hour later that's the weather
        });

        t.Test("devices: \"all my projects\" means the pages he runs, not a tour of the machines (24 Dec)", () =>
        {
            var c = new Talk();
            c.Say("Jarvis, how is my first server doing?");
            c.Say("What's its temperature?");
            foreach (var said in new[] { "Are all my projects running correctly?", "are my websites up", "Is every project working?" })
                t.Equal("On Server One, Kuwait Gates isn't well (answers with error 502). Up: WCS.", c.Say(said), said);
            t.Equal("My server is doing well: processor 5 percent, 40 degrees and RAM 43 percent.", c.Say("How is your own server doing?"));
            t.Equal("", c.Say("What are my projects?"));
        });

        t.Test("devices: an unreachable machine is said to be, with no numbers", () =>
        {
            var c = new Talk { Machines = { Down = true } };
            t.Equal("I can't get measurements from Server One right now: it doesn't answer over Tailscale.", c.Say("How is Server One doing?"));
            var s = c.Say("Compare it with your own server");
            t.Contains("My server is doing well", s);
            t.Contains("can't get measurements from Server One", s);
            t.False(s.Contains("28"));
        });

        t.Test("devices: only looking, and never a command meant for another machine run here", () =>
        {
            var c = new Talk();
            foreach (var said in new[] { "Restart server one", "Run the command reboot on server one", "please stop the WCS container on the first server", "update the production server" })
                t.Contains("only look at Server One", c.Say(said));
            t.Equal(0, c.Machines.Reads);
            c.Say("How is server one?");
            t.Contains("only look at Server One", c.Say("Restart it"));
            t.Equal("", c.Say("open firefox"));
            t.Equal("", c.Say("run the command df -h"));
        });

        t.Test("devices: everything else he says stays what it was", () =>
        {
            var c = new Talk();
            c.Say("How is Server One doing?");
            foreach (var said in new[]
                     {
                         "What's the temperature in Kuwait?", "What's the weather?", "How are you?", "how are you doing", "Close it", "Bring it back", "What's the capital of France?", "How much RAM does Chrome need?",
                         "How is my PC doing?", "Remember that server one is in the hall", "What is it?", "how much is it", "What time is it", "What did you just do?", "Undo that", "thanks", "yes", "How do I connect to a server?",
                         "What's in your memory?", "Set the volume to 40 percent", "Is it going to be hot tomorrow?", "Which one do you prefer?", "What's wrong with my car?", "what do you think of it",
                     })
                t.Equal("", c.Say(said), said);
        });

        t.Test("devices: Netdata's answers are read, and old or missing ones aren't used", () =>
        {
            const string data = """{"labels":["time","softirq","user","system","iowait"],"data":[[1000,0.1,2.5,0.4,7]]}""";
            t.Equal(2.5, Netdata.Values(data, 1010)!["user"]);
            t.Null(Netdata.Values(data, 1100));
            t.Null(Netdata.Values("""{"labels":["time","user"],"data":[[1000,null]]}""", 1000));
            t.Null(Netdata.Values("not json", 1000));
            var charts = Netdata.Charts("""
                {"app.mysqld_mem_private_usage":{"last_updated":1000,"dimensions":{"mem":{"value":900.5}}},"app.node_mem_private_usage":{"last_updated":1000,"dimensions":{"mem":{"value":950}}},
                 "app.old_mem_private_usage":{"last_updated":5,"dimensions":{"mem":{"value":9999}}},"app.none_mem_private_usage":{"last_updated":1000,"dimensions":{"mem":{"value":null}}},
                 "sensors.temperature_coretemp-isa-0000_temp2_Core_0_input":{"last_updated":1000,"dimensions":{"input":{"value":31}}},
                 "sensors.temperature_coretemp-isa-0000_temp1_Package_id_0_input":{"last_updated":1000,"dimensions":{"input":{"value":28}}}}
                """, 1010);
            t.Equal("node mysqld", string.Join(' ', Netdata.Processes(charts).Select(p => p.Name)));
            t.Equal(28.0, Netdata.CpuTemp(charts));
            t.Equal(1.5, Netdata.Containers("""{"columns":{"Name":{"index":0},"CPU":{"index":3},"RAM":{"index":5}},"data":[["aaaa1111bbbb","cgroup",23,18,0,117.4]]}""", Netdata.Cores("""{"cores_total":"12"}"""))!.Single().CpuPercent);
            t.Equal("Memory inventory loss", Netdata.Alarms("""{"alarms":{"a":{"summary":"Memory inventory loss","status":"CRITICAL"},"b":{"summary":"fine","status":"CLEAR"}}}""", [])!.Single());
            t.Equal(0, Netdata.Alarms("""{"alarms":{"a":{"summary":"Memory inventory loss","status":"CRITICAL"}}}""", ["memory inventory loss"])!.Count);
            // Windows: drives by letter, no "available" and no "/".
            var pc = Netdata.Charts("""{"system.ram":{"last_updated":1000,"dimensions":{"free":{"value":24576},"used":{"value":8192}}},"disk_space.C:":{"last_updated":1000,"dimensions":{"avail":{"value":300},"used":{"value":700}}},"disk_space./etc/netdata":{"last_updated":1000,"dimensions":{"avail":{"value":1},"used":{"value":1}}}}""", 1000);
            t.Equal((8d, 32d), (Netdata.Memory(pc).Used!.Value, Netdata.Memory(pc).Total!.Value));
            t.Equal("C:", Netdata.Disks(pc)!.Single().Name);
        });

        t.Test("devices: the report over SSH adds the graphics card and the containers' names and health", () =>
        {
            const string text = "jarvis-monitor|1\ntime|1000\ngpu|NVIDIA GeForce GTX 1660 SUPER|12|45|1024|6144\ndisk|/|107374182400|53687091200|214748364800\nfailed|foo.service\nnews|x\ncollected|990\n" +
                "container|aaaa1111bbbb0000|wcs-web|running|Up 2 hours (healthy)\ncontainer|cccc2222dddd0000|wcs-db|running|Up 2 hours (unhealthy)\ncontainer|aaaaaaaaaaaaaaaa|old|exited|Exited (0) 3 days ago\n";
            var r = MonitorReport.Parse(text)!;
            t.Equal(1.0, r.Gpu!.VramUsedGb);
            var all = new DeviceReading { Containers = [new("aaaa1111bbbb", "", 0.5, 120), new("cccc2222dddd", "", 0, 60)] }.With(r);
            var s = DeviceSpeech.Say("Server One", all, Metric.Containers);
            t.Contains("2 of 3 containers running, using 180 megabytes", s);
            t.Contains("wcs-db is unhealthy", s);
            t.Contains("wcs-web, 120 megabytes", s);
            t.Contains("at 12 percent, at 45 degrees and using 1 of 6 gigabytes of video memory", DeviceSpeech.Say("Server One", all, Metric.Gpu));
            t.Null(MonitorReport.Parse(text.Replace("collected|990", "collected|900"))!.Containers); // the collector stopped: not used
            t.Null(MonitorReport.Parse("Permission denied"));
        });

        t.Test("devices: the list is checked, so a reading can only come from the machine it's said to", () =>
        {
            Device Far(string url = "https://a.example", string id = "x", string host = "a", string key = "ssh-ed25519 AAAA") => new() { Id = "a", Name = "A", Url = url, MachineId = id, Report = new() { Host = host, HostKey = key } };
            var self = new Device { Id = "s", Name = "S", Source = "local" };
            t.Null(DeviceRegistry.Problem([Far(), self]));
            t.NotNull(DeviceRegistry.Problem([Far("http://a.example"), self]));
            t.NotNull(DeviceRegistry.Problem([Far(id: ""), self]));
            t.NotNull(DeviceRegistry.Problem([Far(host: "-oProxyCommand=x"), self]));
            t.NotNull(DeviceRegistry.Problem([Far(key: "none"), self]));
            t.NotNull(DeviceRegistry.Problem([Far()]));
            t.Equal(1, DeviceRegistry.Load("/nowhere/devices.json", out _).All.Count);
        });

        t.Test("devices: his main PC is one more entry, and what he wants done on it still goes to it", () =>
        {
            var now = new DateTime(2026, 12, 24);
            var three = new DeviceTalk(new([.. Two.All, new Device { Id = "pc", Name = "Main PC", Kind = "pc", Url = "https://pc.example", MachineId = "m3" }]));
            string Ids(string said) => string.Join(' ', three.Parse(said, now)?.Devices.Select(d => d.Id) ?? []);
            foreach (var said in new[] { "How is my PC doing?", "How much RAM is my gaming PC using?", "is my pc on", "what's the main pc's temperature" }) t.Equal("pc", Ids(said), said);
            t.Equal("server1 pc", Ids("compare server one with my PC"));
            t.Equal("server1 server2", Ids("how are both servers"));
            foreach (var said in new[] { "Turn on my PC", "Turn off my PC", "Restart my PC", "Open Steam on my PC", "what's playing on my PC" }) t.Equal("", Ids(said), said);
            t.Null(new DeviceTalk(Two).Parse("How is my PC doing?", now)); // not in the list: as before
        });

        t.Test("devices: this machine's own files", () =>
        {
            t.Equal(0.5, LocalReading.Swap("MemTotal: 1 kB\nSwapTotal:  1048576 kB\nSwapFree: 524288 kB\n").Used);
            t.Equal(new ProcessReading("ollama", 2), LocalReading.Process("Name:\tollama\nVmRSS:\t9999 kB\nRssAnon:\t    2048 kB\n"));
            t.Null(LocalReading.Process("Name:\tkthreadd\n"));
            t.Equal((1000d, 500d), LocalReading.Traffic("Inter-|\n  lo: 7 0 0 0 0 0 0 0 7 0\n eth0: 1000 1 0 0 0 0 0 0 500 1 0\n", n => n == "eth0"));
        });
    }
}
