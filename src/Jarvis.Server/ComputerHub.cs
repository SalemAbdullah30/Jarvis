using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Jarvis.Core.Devices;
using Jarvis.Core.Server;
using Jarvis.Core.Vision;

namespace Jarvis.Server;

/// <summary>One agent on the line.</summary>
internal sealed class AgentLine(string device, bool system, JsonObject first, AgentWire wire, CancellationTokenSource over)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _asked = new();
    private long _count;
    public string Device => device;
    /// <summary>The one that runs without anybody signed in (Windows): power and health, never the desktop.</summary>
    public bool System => system;
    /// <summary>What it said about itself, last asked: a part of it may have started since it connected.</summary>
    public JsonObject Hello { get; private set; } = first;
    public DateTime Since { get; } = DateTime.Now;
    public CancellationToken Over => over.Token;

    /// <summary>Null: no answer came (the line was lost, or it took too long).</summary>
    public async Task<JsonObject?> AskAsync(string method, string path, JsonObject? body, TimeSpan limit, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _count);
        var answer = _asked[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct, over.Token);
        within.CancelAfter(limit);
        try
        {
            await wire.SendAsync(new() { ["id"] = id, ["method"] = method, ["path"] = path, ["body"] = body?.DeepClone() ?? new JsonObject() }, within.Token).ConfigureAwait(false);
            return await answer.Task.WaitAsync(within.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return null; }
        catch (OperationCanceledException)
        {
            if (!over.IsCancellationRequested) _ = Task.Run(async () => { try { await wire.SendAsync(new() { ["cancel"] = id }, CancellationToken.None).ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } }, CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            return null;
        }
        finally { _asked.TryRemove(id, out _); }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        if (await AskAsync("GET", "/desktop/status", null, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false) is not { } now || now["abilities"] is null) return;
        var all = (JsonObject)Hello.DeepClone();
        foreach (var (key, value) in now) all[key] = value?.DeepClone();
        Hello = all;
    }

    public bool Can(string ability) => (Hello["abilities"] as JsonArray)?.Any(a => a?.ToString() == ability) == true;

    /// <summary>Until the line is lost.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            try { while (true) { await Task.Delay(AgentWire.Beat, over.Token).ConfigureAwait(false); await wire.SendAsync(new() { ["ping"] = true }, over.Token).ConfigureAwait(false); } }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }, CancellationToken.None);
        while (await wire.ReceiveAsync(ct).ConfigureAwait(false) is { } m)
            if (m["answer"]?.GetValue<long>() is { } id && _asked.TryGetValue(id, out var waiting)) waiting.TrySetResult(m["body"] as JsonObject ?? []);
    }

    public void End() { try { over.Cancel(); } catch (ObjectDisposedException) { } }
}

/// <summary>A computer as the brain works with it: its desktop, and what was done there. "It" and "undo that" never cross from one computer to another.</summary>
internal sealed record Seat(string Id, DesktopLink Desktop, ActionMemory Actions, DesktopDialog Dialog, FileTalk Files);

/// <summary>
/// Every computer JARVIS works on: which there are (<see cref="ComputerBook"/>), which are on the line, and a <see cref="Seat"/> for each. All the thinking is here on this
/// server; an agent only does one checked order at a time. An order for a computer that isn't there is answered with why, and never done somewhere else.
/// </summary>
/// <param name="watched">Which of the machines he has watched is at this address: its id and what it's called.</param>
internal sealed class ComputerHub(ComputerBook book, DeviceStore devices, Func<string, DesktopLink, Seat> seat, Func<IPAddress, Task<(string Id, string[] Names)?>> watched, DeviceCards cards)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, AgentLine> _lines = []; // by pairing
    private readonly Dictionary<string, Seat> _seats = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (TaskCompletionSource<Stream> Line, TaskCompletionSource Done, string Computer)> _streams = new();

    public ComputerBook Book => book;
    public ComputerFocus Focus { get; } = new();

    public string NameOf(string id) => id == ComputerBook.Home ? "Server 2" : book.Find(id)?.Name ?? (id == "server1" ? "Server 1" : id == ComputerBook.Pc ? "your main PC" : id);
    public AgentLine? Desk(string id) { lock (_lock) return book.Find(id) is { } c ? _lines.GetValueOrDefault(c.Desk) : null; }
    public AgentLine? System(string id) { lock (_lock) return book.Find(id) is { System.Length: > 0 } c ? _lines.GetValueOrDefault(c.System) : null; }

    /// <summary>Why nothing can be done on its desktop now, in words for him; null when it's there.</summary>
    public string? Away(string id)
    {
        if (id == ComputerBook.Home) return null;
        var name = Jarvis.Core.Vision.VisionTalk.Capital(NameOf(id));
        if (book.Find(id) is not { } c) return $"{name} isn't connected to me: my agent isn't installed there yet. In the app, or with \"jarvis pair-agent\" on Server 2, you get the code for it.";
        if (Desk(id) is not null) return null;
        return System(id) is not null ? $"{name} is on, but nobody is signed in to its desktop, so I can't open anything there."
            : $"{name} is offline: its agent isn't connected{(c.Seen is { } seen ? $"; I last had it at {seen:HH:mm}{(seen.Date == DateTime.Today ? "" : $" on {seen:d MMMM}")}" : "")}. It's off, asleep, or without Tailscale.";
    }

    /// <summary>This server's own desktop, which isn't on the line but here.</summary>
    public void Here(DesktopLink desktop) { lock (_lock) _seats[ComputerBook.Home] = seat(ComputerBook.Home, desktop); }

    /// <summary>His stop, everywhere at once.</summary>
    public Task HaltAsync() { lock (_lock) return Task.WhenAll(_seats.Values.Where(s => Away(s.Id) is null).Select(s => s.Desktop.HaltAsync())); }

    /// <summary>Its agent is there, but not the part inside GNOME that sees and moves windows.</summary>
    public string? NoWindows(string id) => Desk(id) is { } line && !line.Can(AgentAbility.Windows)
        ? $"{Jarvis.Core.Vision.VisionTalk.Capital(NameOf(id))} is connected, but the JARVIS window extension isn't running in its desktop, so I can't see or move windows there. Run its installer again; it turns it on." : null;

    /// <summary>What he forbade there in the app, said once more; null: it's allowed.</summary>
    public string? Forbidden(string id, string path, JsonObject? body)
    {
        if (AgentRights.Of(path, body?["kind"]?.ToString() ?? "", body?["source"]?.ToString() ?? "") is not { } right || Allowed(id, right)) return null;
        var no = AgentRights.No(NameOf(id), right);
        _forbade[id] = (no, DateTime.UtcNow);
        return no;
    }
    public bool Allowed(string id, string right) => cards.Allowed($"computer:{book.Now(id)}", right);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Why, DateTime At)> _forbade = new();
    private string? JustForbade(string id) => _forbade.TryGetValue(id, out var f) && DateTime.UtcNow - f.At < TimeSpan.FromSeconds(3) ? f.Why : null;
    /// <summary>An answer in the shape every caller knows.</summary>
    public static JsonObject Refusal(string why) => new() { ["ok"] = false, ["say"] = why, ["error"] = why };

    /// <summary>What it says it can do, without what he forbade.</summary>
    public JsonArray Abilities(string id, JsonNode? said) => new([.. (said as JsonArray ?? []).Select(a => a!.ToString()).Where(a => Allowed(id, a)).Select(a => (JsonNode)a)]);

    /// <summary>All of them asked again what they can do now.</summary>
    public Task RefreshAsync(CancellationToken ct) => Task.WhenAll(book.All.Select(c => Desk(c.Id)).OfType<AgentLine>().Select(l => l.RefreshAsync(ct)));

    public Seat SeatOf(string id)
    {
        id = book.Now(id);
        lock (_lock)
        {
            if (_seats.TryGetValue(id, out var s)) return s;
            var link = new DesktopLink((method, path, body, ct) => AskAsync(id, method, path, body, ct), () => Away(id) ?? JustForbade(id) ?? NoWindows(id) ?? $"{Jarvis.Core.Vision.VisionTalk.Capital(NameOf(id))} is connected, but didn't answer that in time.");
            return _seats[id] = seat(id, link);
        }
    }

    private async Task<JsonNode?> AskAsync(string id, string method, string path, JsonObject? body, CancellationToken ct)
    {
        var line = path is "/desktop/power" or "/desktop/health" ? Desk(id) ?? System(id) : Desk(id);
        if (line is null) return null;
        if (Forbidden(id, path, body) is { } no) return Refusal(no);
        var said = await line.AskAsync(method, path, body, path == "/desktop/run" ? TimeSpan.FromSeconds(140) : TimeSpan.FromSeconds(path == "/desktop/update" ? 90 : 30), ct).ConfigureAwait(false);
        if (path == "/desktop/status" && said is not null) said["abilities"] = Abilities(id, said["abilities"]);
        return said;
    }

    public Task<JsonNode?> AskAsync(string id, string path, JsonObject? body, CancellationToken ct) => AskAsync(id, body is null ? "GET" : "POST", path, body, ct);

    // ------------------------------------------------------------ the agents' own updates

    /// <summary>Where the packages are that "deploy" makes, and the version of this server and so of them.</summary>
    public string Packages { get; init; } = "";
    public static string Newest => typeof(ComputerHub).Assembly.GetName().Version?.ToString(3) ?? "?";
    public string? VersionOf(string id) => (Desk(id) ?? System(id))?.Hello["agent"]?.ToString();
    public bool Older(string id) => Version.TryParse(VersionOf(id), out var its) && Version.TryParse(Newest, out var here) && its < here;

    /// <summary>Why it can't or needn't be updated from here, or null.</summary>
    public string? WhyNoUpdate(string id)
    {
        var name = Jarvis.Core.Vision.VisionTalk.Capital(NameOf(id));
        if (book.Find(id) is not { } c || Desk(id) is null) return Away(id) ?? $"{name} isn't there.";
        if (!Older(id)) return $"{name}'s agent is the newest already: {VersionOf(id)}.";
        if (c.Platform == "windows") return $"{name} has agent {VersionOf(id)}. On Windows an administrator there has to say yes, so I can't do that from here: fetch the package again from the app and run Install JARVIS Agent. It stays paired.";
        // Updating itself came with 3.7.0.
        return Version.Parse(VersionOf(id)!) < new Version(3, 7, 0) ? $"{name} has agent {VersionOf(id)}, which can't update itself yet. Run the install command from the app there once; it stays paired, and after that I can do it." : File.Exists(Path.Combine(Packages, "jarvis-agent-ubuntu.tar.gz")) ? null : "The agent's package isn't on Server 2.";
    }

    public string AskUpdate(string id) => $"{Jarvis.Core.Vision.VisionTalk.Capital(NameOf(id))} has agent {VersionOf(id)}; version {Newest} is here. Only my agent there restarts, nothing else. Shall I update it?";

    /// <summary>The agent fetches the package from here itself, and installs it only if it's the very one this order names. Null: it's back, and newer.</summary>
    public async Task<string?> UpdateAsync(string id, CancellationToken ct)
    {
        if (WhyNoUpdate(id) is { } no) return no;
        string print;
        await using (var file = File.OpenRead(Path.Combine(Packages, "jarvis-agent-ubuntu.tar.gz"))) print = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)).ToLowerInvariant();
        var r = await AskAsync(id, "/desktop/update", new JsonObject { ["sha256"] = print, ["confirmed"] = true }, ct).ConfigureAwait(false);
        if (r is not null && r["ok"]?.GetValue<bool>() != true) return r["say"]?.ToString() ?? r["error"]?.ToString() ?? "It didn't do that.";
        for (var clock = global::System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(50); await Task.Delay(1000, ct).ConfigureAwait(false)) if (Desk(id) is not null && !Older(id)) return null;
        return Desk(id) is null ? $"I asked for it, but {NameOf(id)} hasn't called back yet." : $"{Jarvis.Core.Vision.VisionTalk.Capital(NameOf(id))} still has agent {VersionOf(id)}. On that computer, journalctl --user -u jarvis-agent-update says why.";
    }

    // ------------------------------------------------------------ pairing, and the line

    /// <summary>The code was right. The same name again takes the place of the old pairing.</summary>
    public async Task<(JsonObject? Answer, string? Problem)> PairAsync(string name, string platform, bool production, bool system, IPAddress from)
    {
        name = Text(name);
        var machine = await watched(from).ConfigureAwait(false);
        var id = machine?.Id ?? ComputerBook.IdFor(name);
        if (book.Refuse(id, name) is { } no) return (null, no);
        var old = book.Find(id);
        foreach (var gone in new[] { old?.Desk, old?.System }) if (gone is { Length: > 0 }) Drop(gone);
        var desk = devices.Add(name, AgentWire.Kind);
        var under = system ? devices.Add(name + " (before signing in)", AgentWire.Kind) : null;
        book.Put((old ?? new Computer(id, name) { Added = DateTime.Now }) with { Name = name, Platform = platform == "windows" ? "windows" : "ubuntu", Production = production, Desk = desk.Id, System = under?.Id ?? "" });
        if (machine is { } its) book.Identify(id, its.Id, its.Names);
        Log.Write($"Computers: {name} ({id}) is paired.");
        var o = new JsonObject { ["id"] = desk.Id, ["token"] = desk.Token, ["computer"] = id };
        if (under is not null) (o["system_id"], o["system_token"]) = (under.Id, under.Token);
        return (o, null);
    }

    private static string Text(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private void Drop(string device)
    {
        devices.Forget(device);
        lock (_lock) if (_lines.TryGetValue(device, out var line)) line.End();
    }

    /// <summary>Its key is worthless from now on and its line is cut. What's installed there is taken away there.</summary>
    public bool Remove(string id)
    {
        if (book.Find(id) is not { } c) return false;
        id = c.Id;
        Drop(c.Desk);
        if (c.System.Length > 0) Drop(c.System);
        lock (_lock) _seats.Remove(id);
        cards.Forget($"computer:{id}");
        Log.Write($"Computers: {c.Name} was removed.");
        return book.Remove(id);
    }

    /// <summary>Removed with "jarvis forget" as well: nothing of it stays connected.</summary>
    public void Forgotten(string device) { if (book.Of(device) is { } c) Remove(c.Id); }

    public Reply Connect(Device who, string nonce, string path, IPAddress from)
    {
        if (book.Of(who.Id) is not { } c) return Reply.Error(401, "that computer was removed");
        if (path.StartsWith(AgentWire.StreamPrefix, StringComparison.Ordinal))
        {
            // Only a line that was asked for, only once, and only from the computer it was asked of.
            if (!_streams.TryGetValue(path[AgentWire.StreamPrefix.Length..], out var wanted) || wanted.Computer != c.Id) return Reply.Error(404, "nobody asked for that");
            return new Reply(200, "application/octet-stream", []) { Goes = async (stream, ct) => { if (wanted.Line.TrySetResult(stream)) await wanted.Done.Task.WaitAsync(ct).ConfigureAwait(false); } };
        }
        return path != AgentWire.LinkPath ? Reply.Error(404, "not found") : new Reply(200, "application/octet-stream", []) { Goes = (stream, ct) => ServeAsync(c, who, nonce, from, stream, ct) };
    }

    private async Task ServeAsync(Computer c, Device who, string nonce, IPAddress from, Stream stream, CancellationToken ct)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var wire = new AgentWire(stream, who.Token, nonce, server: true);
        var why = "it hung up";
        AgentLine? line = null;
        try
        {
            if ((await wire.ReceiveAsync(over.Token).ConfigureAwait(false))?["hello"] is not JsonObject hello) return;
            if (await watched(from).ConfigureAwait(false) is { } machine)
            {
                var before = c.Id;
                if (!book.Identify(before, machine.Id, machine.Names)) Log.Write($"Computers: {c.Name} is the machine {machine.Id}, which is paired under another name already. Remove one of the two.");
                else if (before != machine.Id) { cards.Move($"computer:{before}", $"computer:{machine.Id}"); lock (_lock) _seats.Remove(before); Log.Write($"Computers: {c.Name} is the watched machine {machine.Names[0]}: one computer now, {machine.Id}."); }
                c = book.Of(who.Id) ?? c;
            }
            line = new(who.Id, who.Id == c.System, (JsonObject)hello.DeepClone(), wire, over);
            lock (_lock) { if (_lines.TryGetValue(who.Id, out var before)) before.End(); _lines[who.Id] = line; } // it called again: the old line is dead
            var card = hello["card"];
            c = book.Find(c.Id) ?? c;
            book.Put(c with { Seen = DateTime.Now, At = from.MapToIPv4().ToString(), Mac = card?["mac"]?.ToString() is { Length: 12 } mac ? mac : c.Mac, Broadcast = card?["broadcast"]?.ToString() is { } b && IPAddress.TryParse(b, out _) ? b : c.Broadcast });
            Log.Write($"Computers: {c.Name} is connected{(line.System ? " (before signing in)" : "")}: {hello["platform"]}, {hello["desktop"]} on {hello["session"]}, agent {hello["agent"]}.");
            Changed?.Invoke(c.Id);
            await line.ServeAsync(over.Token).ConfigureAwait(false);
        }
        catch (InvalidDataException ex) { why = $"refused, {ex.Message}"; }
        catch (IOException ex) { why = ex.Message; }
        catch (OperationCanceledException) { why = "closed here"; }
        finally
        {
            await over.CancelAsync().ConfigureAwait(false);
            var mine = false;
            lock (_lock) if (line is not null && _lines.GetValueOrDefault(who.Id) == line) mine = _lines.Remove(who.Id);
            if (mine)
            {
                if (book.Find(c.Id) is { } now) book.Put(now with { Seen = DateTime.Now });
                Log.Write($"Computers: {c.Name} is gone ({why}).");
                Changed?.Invoke(c.Id);
            }
        }
    }

    public event Action<string>? Changed;
    public async Task<bool> CheckHealthAsync(string id, CancellationToken ct) => (id == ComputerBook.Home ? await SeatOf(id).Desktop.HealthAsync(ct).ConfigureAwait(false) : await AskAsync(id, "/desktop/health", null, ct).ConfigureAwait(false))?["cpu"] is not null;

    /// <summary>The line cut and waited for again: an agent calls back within seconds. Null: it's there.</summary>
    public async Task<string?> ReconnectAsync(string id, CancellationToken ct)
    {
        Desk(id)?.End();
        System(id)?.End();
        await Task.Delay(1000, ct).ConfigureAwait(false);
        return await UntilAsync(id, true, TimeSpan.FromSeconds(35), ct).ConfigureAwait(false) ? null : Away(id);
    }

    /// <summary>Waits for it to come or go: how JARVIS knows that waking or shutting down really happened.</summary>
    public async Task<bool> UntilAsync(string id, bool there, TimeSpan patience, CancellationToken ct)
    {
        for (var clock = global::System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < patience; await Task.Delay(500, ct).ConfigureAwait(false))
            if ((Desk(id) ?? System(id)) is not null == there) return true;
        return false;
    }

    /// <summary>The wake-up packet for a computer that's off. Null when it was sent; it only gets there on the same home network.</summary>
    public async Task<string?> WakeAsync(string id)
    {
        if (book.Find(id) is not { } c || !WakeOnLan.TryParseMac(c.Mac, out var mac) || !IPAddress.TryParse(c.Broadcast, out var all)) return $"I don't know {NameOf(id)}'s network card yet; I learn it the first time its agent connects";
        var here = global::System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == global::System.Net.Sockets.AddressFamily.InterNetwork)
            .Any(a => a.Address.GetAddressBytes().Select((x, i) => (byte)(x | ~a.IPv4Mask.GetAddressBytes()[i])).SequenceEqual(all.GetAddressBytes()));
        if (!here) return $"{NameOf(id)} is on another network than Server 2, and a wake-up packet doesn't travel through Tailscale";
        using var udp = new global::System.Net.Sockets.UdpClient { EnableBroadcast = true };
        foreach (var port in new[] { WakeOnLan.Port, 7, WakeOnLan.Port, 7 }) { await udp.SendAsync(WakeOnLan.MagicPacket(mac), new IPEndPoint(all, port)).ConfigureAwait(false); await Task.Delay(60).ConfigureAwait(false); }
        return null;
    }

    // ------------------------------------------------------------ live pictures

    public const string ScreenRole = "screen";
    /// <summary>"screen:server1", "screen:server1:1" (its second screen), "cam:server1:0": for the app's live view.</summary>
    public CameraInfo? Live(string id)
    {
        if (id.Split(':') is not [("screen" or "cam") and var kind, var computer, ..] parts || parts.Length > 3 || parts.Length == 3 && !(parts[2].Length == 1 && char.IsDigit(parts[2][0])) || kind == "cam" && parts.Length != 3) return null;
        if (computer != ComputerBook.Home && book.Find(computer) is null) return null;
        var info = computer == ComputerBook.Home ? null : Desk(computer)?.Hello;
        var problem = Away(computer) is { } away ? away.TrimEnd('.') : !Allowed(computer, kind == "cam" ? AgentAbility.Cameras : AgentAbility.Live) ? AgentRights.No(NameOf(computer), kind == "cam" ? AgentAbility.Cameras : AgentAbility.Live).TrimEnd('.') : info is not null && (info["abilities"] as JsonArray)?.Any(a => a?.ToString() == (kind == "cam" ? AgentAbility.Cameras : AgentAbility.Live)) != true ? $"{NameOf(computer)} can't do that: {(kind == "cam" ? "its cameras aren't allowed in its agent's settings" : "it can't give a live picture of its screen")}" : null;
        return new(id, ScreenRole, kind == "screen" ? NameOf(computer) : $"{NameOf(computer)}, camera {parts[2]}", "", problem);
    }

    /// <summary>Every picture as it comes, until it's cancelled (null) or it ends there (why).</summary>
    public async Task<string?> WatchAsync(CameraInfo what, Action<CameraShot> frame, CancellationToken ct)
    {
        var parts = what.Id.Split(':');
        parts[1] = book.Now(parts[1]);
        if (Forbidden(parts[1], "/desktop/watch", new() { ["source"] = parts[0] == "cam" ? "camera" : "screen" }) is { } no) return no.TrimEnd('.');
        var order = new JsonObject { ["source"] = parts[0] == "cam" ? $"camera:{parts[2]}" : parts.Length == 3 ? $"screen:{parts[2]}" : "screen", ["width"] = 1280, ["fps"] = 20 };
        if (parts[1] == ComputerBook.Home) return await SeatOf(ComputerBook.Home).Desktop.StreamAsync(order, frame, ct).ConfigureAwait(false);
        if (Desk(parts[1]) is not { } line) return Away(parts[1])?.TrimEnd('.') ?? "it isn't connected";
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var mine = (Line: new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously), Done: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Computer: parts[1]);
        _streams[key] = mine;
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct, line.Over);
        try
        {
            order["key"] = key;
            if (await line.AskAsync("POST", "/desktop/watch", order, TimeSpan.FromSeconds(15), within.Token).ConfigureAwait(false) is not { } said) return $"{NameOf(parts[1])} didn't answer";
            if (said["ok"]?.GetValue<bool>() != true) return said["error"]?.ToString() ?? "it can't do that";
            var from = await mine.Line.Task.WaitAsync(TimeSpan.FromSeconds(10), within.Token).ConfigureAwait(false);
            return await PicturesAsync(from, frame, within.Token).ConfigureAwait(false);
        }
        catch (TimeoutException) { return "its picture didn't come"; }
        catch (OperationCanceledException) { return ct.IsCancellationRequested ? null : $"{NameOf(parts[1])} went offline"; }
        finally { _streams.TryRemove(key, out _); mine.Done.TrySetResult(); }
    }

    public static async Task<string?> PicturesAsync(Stream from, Action<CameraShot> frame, CancellationToken ct)
    {
        try
        {
            while (await AgentWire.NextPictureAsync(from, ct).ConfigureAwait(false) is var (data, _, words))
            {
                if (words) return global::System.Text.Encoding.UTF8.GetString(data);
                frame(new(data, null) { Taken = DateTime.UtcNow }); // by this clock: the other computer's may be off
            }
            return "the live picture stopped";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return ct.IsCancellationRequested ? null : "the live picture was cut off"; }
        catch (OperationCanceledException) { return null; }
    }
}
