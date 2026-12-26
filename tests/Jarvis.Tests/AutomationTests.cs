using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Automations;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>n8n's approved workflows: only what's on the list, only with permission, only what n8n really answered, and the key nowhere else.</summary>
internal static class AutomationTests
{
    private const string Key = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
    private static readonly Automation Check = new() { Id = "connection-check", Name = "the connection check", Description = "asks n8n", Path = "jarvis/v1/ping", Permission = "anyone", TimeoutSeconds = 1 };

    private static AutomationRegistry List() => new()
    {
        Workflows =
        [
            Check,
            new() { Id = "shopping", Name = "the shopping list", Description = "adds something", Path = "jarvis/v1/shopping", Phrases = ["add {item} to my shopping list", "put {count} of {item} on the shopping list"],
                Parameters = [new() { Name = "item", MaxLength = 20 }, new() { Name = "count", Type = "number", Min = 1, Max = 9, Default = "1" }] },
            new() { Id = "digest", Name = "the digest", Description = "reads the digest", Path = "d", Permission = "owner", Phrases = ["read me the digest"], Private = true },
            new() { Id = "off", Name = "off", Description = "off", Path = "off", Permission = "anyone", Phrases = ["do the thing that is off"], Enabled = false },
        ],
    };

    private sealed class Talk
    {
        public readonly List<string> Ran = [], Log = [];
        public RunResult Next = R(RunOutcome.Answered, """{"message":"All good"}""");
        public DateTime Now = new(2026, 12, 26, 12, 0, 0);
        private readonly AutomationDialog _d;
        public Talk(AutomationRegistry? r = null) => _d = new(r ?? List(), (w, v, _) => { Ran.Add($"{w.Id} {string.Join(",", v.Select(x => $"{x.Key}={x.Value}"))}".Trim()); return Task.FromResult(Next); }, Log.Add);
        public AutomationReply? Reply(string said, bool his = true, string from = "Phone") => _d.AnswerAsync(said, from, his, Now, default).Result ?? _d.HandleAsync(said, from, his, Now, default).Result;
        public string Say(string said, bool his = true, string from = "Phone") => Reply(said, his, from)?.Say ?? "";
    }

    private static RunResult R(RunOutcome o, string? body = null, int status = 200, double seconds = 0.1) => new(o, body is null ? null : JsonNode.Parse(body), status, TimeSpan.FromSeconds(seconds), "abc");

    /// <summary>A web server that answers one request with exactly this, and keeps what it was sent. Null: takes the request and hangs up.</summary>
    private static (RunResult Result, string Sent) Against(string? answer, Dictionary<string, object?>? values = null, string? key = Key, int waitMs = 0, CancellationToken ct = default)
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var sent = "";
        var serving = Task.Run(async () =>
        {
            using var c = await server.AcceptTcpClientAsync();
            var s = c.GetStream();
            var buffer = new byte[8192];
            while (!sent.Contains("\r\n\r\n") || sent.Split("\r\n\r\n", 2)[1].Length < int.Parse(sent.Split("Content-Length: ")[1].Split("\r\n")[0]))
            {
                var n = await s.ReadAsync(buffer);
                if (n == 0) return;
                sent += Encoding.UTF8.GetString(buffer, 0, n);
            }
            await Task.Delay(waitMs);
            if (answer is not null) try { await s.WriteAsync(Encoding.UTF8.GetBytes(answer)); } catch (IOException) { }
        });
        using var client = new N8nClient($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}", () => key);
        var r = client.RunAsync(Check, values ?? [], ct).Result;
        if (key is not null) serving.Wait(3000);
        server.Stop();
        return (r, sent);
    }

    private static string Http(int status, string body, string type = "application/json") => $"HTTP/1.1 {status} X\r\nContent-Type: {type}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    public static void Add(TestRunner t)
    {
        t.Test("automations: the check is understood in his words, and other things aren't taken for it", () =>
        {
            foreach (var yes in new[] { "Jarvis, check your automation system.", "check your automation system", "Is your automation system connected?", "please test the automation server", "how's your automation system, Jarvis?", "Are you connected to your automation system?", "is my automation working" })
                t.True(AutomationDialog.AsksForCheck(yes), yes);
            foreach (var no in new[] { "check the server", "create an automation to check my email", "remember that my automation system is up", "is n8n running on server one?", "how do automations work?", "restart your automation system", "check the logs of the automation system", "is the automation working on my PC?" })
                t.False(AutomationDialog.AsksForCheck(no), no);
            t.True(ListenGate.IsRequest("Is your automation system connected?"));
        });

        t.Test("automations: what he hears is what n8n answered, and nothing else counts as connected", () =>
        {
            var c = new Talk { Next = R(RunOutcome.Answered, """{"request_id":"x","ok":true,"status":"connected","service":"n8n"}""") };
            t.Equal("My automation system is connected. n8n answered in under a second: status connected, service n8n.", c.Say("Jarvis, check your automation system."));
            t.Equal("connection-check", c.Ran.Single());
            c.Next = R(RunOutcome.Answered, """{"message":"Hello from n8n\n\u0007"}""", seconds: 3);
            t.Equal("My automation system is connected. n8n answered in 3 seconds: Hello from n8n.", c.Say("check your automation system"));
            t.Null(c.Reply("check your automation system")!.Problem);
            foreach (var bad in new[] { """{"status":"error","message":"No database"}""", """{"ok":false}""", """{"error":{"a":1}}""", """{"error":"broken"}""" })
            {
                c.Next = R(RunOutcome.Answered, bad);
                var r = c.Reply("check your automation system")!;
                t.True(r.Problem is not null, bad);
                t.False(r.Say.Contains("is connected"), bad);
            }
            foreach (var o in Enum.GetValues<RunOutcome>().Where(o => o != RunOutcome.Answered))
            {
                c.Next = R(o, status: 0);
                var r = c.Reply("check your automation system")!;
                t.True(r.Problem is not null, o.ToString());
                t.False(r.Say.Contains("is connected"), o.ToString());
            }
            t.Contains("request abc", c.Log[0]);
            t.Contains("isn't set up", new Talk(new()).Say("check your automation system"));
        });

        t.Test("automations: permissions, parameters, and a yes for exactly that, once", () =>
        {
            var c = new Talk();
            t.Equal("Shall I run the shopping list with item Oat milk, count 1?", c.Say("Jarvis, please add Oat milk to my shopping list."));
            t.Equal(0, c.Ran.Count);
            t.Equal("All good.", c.Say("yes"));
            t.Equal("shopping item=Oat milk,count=1", c.Ran.Single());
            t.Equal("", c.Say("yes"));
            c.Say("put 3 of eggs on the shopping list");
            t.Contains("won't run", c.Say("no"));
            c.Say("put 3 of eggs on the shopping list");
            t.Equal("", c.Say("yes", from: "Room")); // a yes from elsewhere isn't his to this
            c.Say("put 3 of eggs on the shopping list");
            t.Equal("", c.Say("what time is it?"));
            t.Equal("", c.Say("yes")); // he went on to something else
            c.Say("put 3 of eggs on the shopping list");
            c.Now = c.Now.AddMinutes(2);
            t.Equal("", c.Say("yes"));
            t.Contains("between 1 and 9", c.Say("put 30 of eggs on the shopping list"));
            t.Contains("has to be a number", c.Say("put lots of eggs on the shopping list"));
            t.Contains("too long", c.Say("add a very long thing that nobody buys to my shopping list"));
            t.Contains("only for the owner", c.Say("add milk to my shopping list", his: false));
            t.Contains("only for the owner", c.Say("read me the digest", his: false));
            t.Equal("", c.Say("do the thing that is off"));
            t.Equal(1, c.Ran.Count);
            t.True(c.Reply("read me the digest")!.Private);
            t.Contains("I have 3 approved workflows", c.Say("what workflows do you have?"));
            c.Next = R(RunOutcome.TimedOut);
            c.Say("add milk to my shopping list");
            t.Contains("may have run", c.Say("yes"));
        });

        t.Test("automations: a list with a mistake isn't used, and n8n is only ever this machine", () =>
        {
            t.Null(List().Problem());
            var file = Path.Combine(AppContext.BaseDirectory, "../../../../../config/automations.example.json");
            t.Null(AutomationRegistry.Load(file, out var problem).Problem());
            t.Null(problem);
            t.NotNull(AutomationRegistry.Load(file, out _).Find(AutomationRegistry.CheckId));
            t.Equal(Automation.Confirm, new Automation().Permission);
            foreach (var url in new[] { "http://192.168.1.20:5678", "https://n8n.example", "http://localhost.example:5678", "http://127.0.0.1:5678/x", "http://a@127.0.0.1:5678", "" })
                t.True(new AutomationRegistry { N8nUrl = url }.Problem() is not null, url);
            void Bad(Action<Automation> change) { var l = List(); change(l.Workflows[1]); t.NotNull(l.Problem()); }
            foreach (var path in new[] { "../rest/users", "a?b", "http://x", "/a", "a b", "" }) Bad(w => w.Path = path);
            Bad(w => w.Id = "connection-check");
            Bad(w => w.Permission = "everyone");
            Bad(w => w.Phrases = ["{item}"]);
            Bad(w => w.Phrases = ["add {thing} to my list"]);
            Bad(w => w.Phrases = ["read me the digest"]);
            Bad(w => w.Parameters[0].Name = "request_id");
            Bad(w => w.Parameters[1].Default = "50");
            Bad(w => w.TimeoutSeconds = 0);
        });

        t.Test("automations: over the wire, every way n8n can answer, without the key coming back", () =>
        {
            var (ok, sent) = Against(Http(200, "[{\"status\":\"ok\",\"headers\":\"" + Key.ToUpperInvariant() + "\"}]"), new() { ["item"] = "milk", ["count"] = 2.0 });
            t.Equal(RunOutcome.Answered, ok.Outcome);
            t.True(sent.StartsWith("POST /webhook/jarvis/v1/ping HTTP/1.1"));
            t.Contains($"X-Jarvis-Key: {Key}", sent);
            t.Contains("\"item\":\"milk\",\"count\":2", sent);
            t.Contains(ok.RequestId, sent);
            t.False((ok.ToString() + ok.Body).Contains(Key, StringComparison.OrdinalIgnoreCase));
            t.Equal(RunOutcome.Started, Against(Http(200, """{"message":"Workflow was started"}""")).Result.Outcome);
            t.Equal(RunOutcome.Refused, Against(Http(403, "Authorization data is wrong!")).Result.Outcome);
            t.Equal(RunOutcome.NotPublished, Against(Http(404, """{"code":404}""")).Result.Outcome);
            t.Equal(RunOutcome.Failed, Against(Http(500, """{"message":"Error in workflow"}""")).Result.Outcome);
            t.Equal(RunOutcome.Unavailable, Against(Http(503, "")).Result.Outcome);
            t.Equal(RunOutcome.Unreadable, Against(Http(200, "<html>hello</html>", "text/html")).Result.Outcome);
            t.Equal(RunOutcome.Unreadable, Against(Http(200, "")).Result.Outcome);
            t.Equal(RunOutcome.Unreadable, Against(Http(200, "{\"a\":\"" + new string('x', 70000) + "\"}")).Result.Outcome);
            t.Equal(RunOutcome.Unreadable, Against("HTTP/1.1 302 X\r\nLocation: http://example.com/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").Result.Outcome);
            t.Equal(RunOutcome.BrokeOff, Against(null).Result.Outcome);
            t.Equal(RunOutcome.TimedOut, Against(Http(200, "{}"), waitMs: 1500).Result.Outcome);
            using (var client = new N8nClient("http://127.0.0.1:1", () => Key)) t.Equal(RunOutcome.Unavailable, client.RunAsync(Check, new Dictionary<string, object?>(), default).Result.Outcome);
            using (var client = new N8nClient("http://127.0.0.1:1", () => null)) t.Equal(RunOutcome.NoKey, client.RunAsync(Check, new Dictionary<string, object?>(), default).Result.Outcome);
        });

        t.Test("automations: his stop ends the wait, and isn't told as a timeout", () =>
        {
            using var stop = new CancellationTokenSource(200);
            try { Against(Http(200, "{}"), waitMs: 900, ct: stop.Token); t.True(false); }
            catch (AggregateException ex) { t.True(ex.InnerException is OperationCanceledException); }
        });
    }
}
