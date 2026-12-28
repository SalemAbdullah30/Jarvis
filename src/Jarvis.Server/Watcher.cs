using System.Diagnostics;
using System.Net.Sockets;
using Jarvis.Core.Devices;
using Jarvis.Core.Phone;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// Watches his machines: a light reading every minute, containers and the SSH report every other one. Finds the cause when something
/// lasts, writes it down, and tells his phone when it matters. It only ever reads; nothing here can change a machine.
/// </summary>
internal sealed class Watcher(DeviceRegistry registry, DeviceMonitor monitor, WatchSettings settings, Incidents incidents, Trend trend, PushSender push, ApnsSender apns, Readings readings) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private DateTime _savedAt;
    public DateTime? LastRound { get; private set; }
    /// <summary>Every reading, for his own alerts and for what's usual on each machine.</summary>
    public Func<DeviceAnswer, DateTime, Task>? Seen { get; set; }
    /// <summary>Whether he said he doesn't want to hear about this again (critical is always told).</summary>
    public Func<Incident, bool>? Hushed { get; set; }
    /// <summary>The last incident his phone was told about, for "stop sending that".</summary>
    public (string Key, string Title, DateTime At)? LastTold { get; private set; }

    /// <summary>Where the server's guard (scripts/linux/guard) writes what it notices. JARVIS himself can't read those logs, and only reads this.</summary>
    private const string GuardFolder = "/var/lib/jarvis-guard";
    private readonly Strangers _strange = new();

    /// <summary>Somebody signed a request wrongly or typed a wrong pairing code.</summary>
    public void Stranger(System.Net.IPAddress from, DateTime now) { lock (_strange) _strange.Saw(from.ToString(), now); }

    public void Start()
    {
        if (!settings.Enabled) { Log.Write("Watch: off (config/watch.json)."); return; }
        Log.Write($"Watch: {string.Join(", ", registry.All.Where(d => d.ExpectedUp || d.IsSelf).Select(d => d.Name))}, every {settings.EverySeconds} seconds. {push.Targets.Count} phone(s) signed up for notifications.");
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        for (var round = 0; !_stop.IsCancellationRequested; round++)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                await RoundAsync(round % settings.FullEvery == 0, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Log.Write($"Watch: a round failed ({ex.GetType().Name}: {ex.Message}). Going on.");
            }
            var rest = TimeSpan.FromSeconds(settings.EverySeconds) - clock.Elapsed;
            try { await Task.Delay(rest < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : rest, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task RoundAsync(bool full, CancellationToken ct)
    {
        var watched = registry.All.Where(d => d.ExpectedUp || d.IsSelf || d.Kind == "pc").ToList();
        var read = await Task.WhenAll(watched.Select(d => full ? monitor.ReadAsync(d, ct) : monitor.ReadLightAsync(d, ct))).ConfigureAwait(false);
        var now = DateTime.Now;
        // When this server itself is offline, everything looks down. That says nothing about the others.
        var trouble = read.Any(a => !a.Device.IsSelf && a.Reading is null || a.Services?.Any(s => !s.Ok) == true);
        var online = !trouble || await OnlineAsync(ct).ConfigureAwait(false);
        if (!online) Log.Write("Watch: this server has no internet connection now, so the others aren't judged.");
        var news = false;
        foreach (var a in read)
        {
            if (!online && !a.Device.IsSelf) continue;
            news |= Judge(a, now);
            if (Seen is not null) await Seen(a, now).ConfigureAwait(false);
        }
        await SendWaitingAsync(now, ct).ConfigureAwait(false);
        LastRound = now;
        if (news || now - _savedAt > TimeSpan.FromMinutes(15)) Save(now);
    }

    private void Save(DateTime now)
    {
        _savedAt = now;
        if (incidents.Save() is { } problem) Log.Write($"Watch: the history couldn't be written ({problem}).");
    }

    private bool Judge(DeviceAnswer a, DateTime now)
    {
        var id = a.Device.Id;
        var memory = incidents.Memory(id);
        var (wrong, judged) = Checks.Look(a, settings, memory, (k, s) => incidents.IsOpen(id, k, s), now);
        var moments = Checks.Moments(a, memory, now);
        if (a.Device.IsSelf)
        {
            moments.AddRange(SecurityEvents.New(GuardFolder, memory));
            lock (_strange) { moments.AddRange(_strange.Told); _strange.Told.Clear(); }
            if (SecurityEvents.Asleep(GuardFolder, now) is { } asleep) { judged.Add(Kinds.Security); if (asleep) wrong.Add(new(Kinds.Security, "guard", Level.Warning, 1, "security watch has stopped")); }
        }
        var changes = incidents.Observe(id, wrong, judged, moments, settings, now);
        foreach (var c in changes)
        {
            var i = c.Incident;
            if (c.Kind != ChangeKind.Over) Explain(i, a, now);
            Log.Write($"Watch: {c.Kind.ToString().ToLowerInvariant()}: {id}, {i.What} [{i.Level.ToString().ToLowerInvariant()}{(i.Maintenance ? ", maintenance" : "")}{(i.Known.Length > 0 ? ", known" : "")}]{(c.Kind == ChangeKind.Over ? $", after {Telling.Lasted(i, now)}" : $". {i.Why}")}");
        }
        if (a.Reading is { } r) { trend.Add(id, r, now); readings.Add(id, r, now); }

        // Ones held back earlier (night, cooldown, mute) join in once they may be told.
        // Without a phone to tell they're still in the app's own list.
        var tell = changes.Concat(incidents.Held(id).Where(h => changes.All(c => c.Incident.Id != h.Incident.Id))).Where(c => (c.Incident.Level >= Level.Critical || Hushed?.Invoke(c.Incident) != true) && incidents.Tell(c, settings, now)).ToList();
        if (tell.Count > 0)
        {
            incidents.Add(Telling.Message(tell, a.Device.Name, i => incidents.Before(i, now).Count, now));
            if (tell.Find(c => c.Kind != ChangeKind.Over) is { } first) LastTold = (first.Incident.Key, Telling.Title(first.Incident, a.Device.Name), now);
        }
        return changes.Count > 0 || tell.Count > 0;
    }

    private void Explain(Incident i, DeviceAnswer a, DateTime now)
    {
        var others = incidents.OpenNow.Where(o => o.Device == i.Device && o.Id != i.Id).ToList();
        var c = Causes.Find(i.Kind, i.Subject, a, others, trend.Earlier(i.Device, now), i.Known);
        incidents.Edit(() => (i.Why, i.Serious, i.Do, i.Details) = (c.Why, c.Serious, c.Do, c.Details));
    }

    // ------------------------------------------------------------ the notifications

    /// <summary>What he only wants to find in the app, by its group: kept there, never sent.</summary>
    public Func<string, bool>? InAppOnly { get; set; }
    public int Unread => incidents.Notices.Count(n => n.Read is null && n.Topic != "test");

    /// <summary>Apple's own notification when the app can get it; until then, or when that fails, the Jarvis Alerts page as before. Never both.</summary>
    private async Task<string?> DeliverAsync(Notice n, CancellationToken ct)
    {
        if (InAppOnly?.Invoke(n.Group) == true && !n.Urgent) return null;
        var apple = apns.Ready ? await apns.SendAsync(n, Unread, ct).ConfigureAwait(false) : "";
        return apple is null ? null : push.Targets.Count > 0 ? await push.SendAsync(n, ct).ConfigureAwait(false) : apple.Length > 0 ? apple : "only in the app: no phone is signed up for notifications";
    }

    private async Task SendWaitingAsync(DateTime now, CancellationToken ct)
    {
        foreach (var n in incidents.Notices.Where(n => n.Sent is null && now - n.Made < TimeSpan.FromHours(6)))
        {
            var problem = await DeliverAsync(n, ct).ConfigureAwait(false);
            if (problem is null) Log.Write($"Notification sent: {n.Title}");
            else if (problem != n.Problem) Log.Write($"Notification not sent yet ({problem}): {n.Title}");
            incidents.Edit(() => { n.Problem = problem ?? ""; if (problem is null) n.Sent = DateTime.Now; });
        }
    }

    /// <summary>Told straight away, not at the next round.</summary>
    public async Task<Notice> TestAsync(CancellationToken ct)
    {
        var n = new Notice
        {
            Id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant(), Made = DateTime.Now, Topic = "test", Title = "Jarvis: test",
            Body = "Notifications work, sir. You'll hear from me when something important happens on your servers.", Details = "This was only a test.",
        };
        // In the list before it goes: the phone can confirm it sooner than the push service has answered here.
        n.Sent = DateTime.Now;
        incidents.Add(n);
        var problem = await DeliverAsync(n, ct).ConfigureAwait(false);
        // Made to look old when it failed, so a test never arrives hours later.
        if (problem is not null) incidents.Edit(() => (n.Problem, n.Sent, n.Made) = (problem, null, DateTime.Now.AddDays(-1)));
        incidents.Save();
        Log.Write(problem is null ? "Test notification sent." : $"Test notification not sent: {problem}.");
        return n;
    }

    /// <summary>Something for his phone that isn't an incident: a reminder, a briefing. Not sent now, it's tried again with the next rounds.</summary>
    public async Task NotifyAsync(string title, string body, string topic, bool urgent, CancellationToken ct, string category = "")
    {
        var n = new Notice { Id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant(), Made = DateTime.Now, Topic = topic, Category = category, Title = title, Body = body, Details = body.Length > 500 ? body : "", Urgent = urgent, Sent = DateTime.Now };
        incidents.Add(n);
        var problem = await DeliverAsync(n, ct).ConfigureAwait(false);
        if (problem is not null) incidents.Edit(() => (n.Problem, n.Sent) = (problem, null));
        incidents.Save();
        Log.Write(problem is null ? $"Sent to the phone: {topic}." : $"Not on the phone yet ({problem}): {topic}.");
    }

    /// <summary>The phone says it showed one.</summary>
    public bool Arrived(string id)
    {
        if (id.Length != 24 || !incidents.Arrived(id, DateTime.Now)) return false;
        incidents.Save();
        Log.Write($"Notification arrived on the phone: {incidents.Notices.FirstOrDefault(n => n.Id == id)?.Title}");
        return true;
    }

    /// <summary>Whether there's a phone to tell.</summary>
    public bool Reaches => true;

    public string Delivery(DateTime now)
    {
        if (push.Targets.Count == 0 && !apns.Ready) return "Notices are kept in the app. No phone is signed up to be notified while it's closed.";
        var last = incidents.Notices.LastOrDefault();
        if (last is null) return "Your phone is signed up, but I haven't sent anything yet. Say: send a test notification.";
        var name = last.Title.Length > 0 ? $"\"{last.Title}\"" : "the last one";
        return last.Arrived is { } at ? $"Yes. Your phone confirmed the last one, {name}, {Telling.When(at, now)}."
            : last.Sent is { } sent ? $"The last one, {name}, was handed to the push service {Telling.When(sent, now)}, but your phone hasn't confirmed it. It can only do that with Tailscale on."
            : $"The last one, {name}, couldn't be sent: {last.Problem}.";
    }

    /// <summary>Whether this server reaches the internet: a bare connection to the push service, with nothing said.</summary>
    private static async Task<bool> OnlineAsync(CancellationToken ct)
    {
        foreach (var host in new[] { "web.push.apple.com", "one.one.one.one" })
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var c = new TcpClient();
                await c.ConnectAsync(host, 443, limit.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
        }
        return false;
    }

    public void Dispose()
    {
        _stop.Cancel();
        incidents.Save();
    }
}
