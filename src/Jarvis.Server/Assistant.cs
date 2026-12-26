using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Jarvis.Core.Assistant;
using Jarvis.Core.Automations;
using Jarvis.Core.Devices;
using Jarvis.Core.Watch;

namespace Jarvis.Server;

/// <summary>
/// What JARVIS does without being spoken to: reminders and timers, scheduled requests, the briefings, and advice when something needs
/// looking after. A look at the clock every few seconds; the model isn't involved.
/// </summary>
internal sealed class Assistant(Agenda agenda, AgendaTalk talk, AutomationDialog automations, Watcher watcher, Incidents incidents, DeviceRegistry registry,
    RecallTalk recall, RoomVoice voice, string owner) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Carries out a request as if he had said it; wired up by the server.</summary>
    public Func<string, bool, CancellationToken, Task<TurnResult>>? Do { get; set; }
    public Func<string, bool>? Runnable { get; set; }

    public void Start()
    {
        Log.Write($"Agenda: {agenda.Items.Count} entries; the next is {(agenda.Items.FirstOrDefault() is { } next ? $"\"{ServerBrain.Loggable(next.Text)}\", {TimeWords.Say(next.Due, DateTime.Now)}" : "nothing")}.");
        _ = Task.Run(LoopAsync);
    }

    /// <summary>At night only the phone is told, except for what he set for that very moment.</summary>
    private static bool Night(DateTime now) => now.Hour is >= 23 or < 7;

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.Now;
                foreach (var (item, late) in agenda.TakeDue(now)) _ = Task.Run(() => SafelyAsync(() => FireAsync(item, late, now)));
                if (now.Hour == 11 && agenda.Proactive && agenda.FirstIn("upkeep-day", TimeSpan.FromHours(20), now)) await SafelyAsync(() => LookAfterAsync(now)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Agenda: {ex.Message}"); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static async Task SafelyAsync(Func<Task> what)
    {
        try { await what().ConfigureAwait(false); }
        catch (Exception ex) { Log.Write($"Assistant: that failed ({ex.GetType().Name}: {ex.Message})."); }
    }

    private async Task FireAsync(AgendaItem item, TimeSpan late, DateTime now)
    {
        var ct = _stop.Token;
        if (item.Kind == AgendaItem.Do)
        {
            Log.Write($"Scheduled: \"{ServerBrain.Loggable(item.Text)}\"");
            var done = await Do!(item.Text, agenda.Aloud && !Night(now), ct).ConfigureAwait(false);
            var brief = done.Act == Core.Server.ServerAct.Briefing;
            // A desktop order that worked shows by itself; anything with something to say, or that failed, goes to the phone too.
            if (done.Problem is not null || done.Act != Core.Server.ServerAct.Desktop)
                await watcher.NotifyAsync(brief ? item.Text == DayBrief.EveningRequest ? "Evening briefing" : "Morning briefing" : done.Problem is null ? $"Jarvis: {item.Text}" : $"Not done: {item.Text}", done.Reply, "agenda-" + item.Id, false, ct).ConfigureAwait(false);
            return;
        }
        talk.Fired(item, now);
        var words = item.Text + (late > TimeSpan.FromMinutes(5) ? $" (it was due {TimeWords.Say(item.Due, now)}; I was off)" : "");
        var timed = item.Kind == AgendaItem.Timer || item.Text is AgendaTalk.Alarm or AgendaTalk.Wake;
        Log.Write($"Reminder: \"{ServerBrain.Loggable(item.Text)}\"");
        var told = watcher.NotifyAsync(item.Kind == AgendaItem.Timer ? "Timer" : timed ? "Alarm" : "Reminder", words, "agenda-" + item.Id, true, ct);
        if (agenda.Aloud && (timed || !Night(now)) && await voice.SayAsync(timed ? $"{owner}, {char.ToLowerInvariant(words[0])}{words[1..]}." : $"{owner}, a reminder: {words}.", ct).ConfigureAwait(false) is { } problem) Log.Write($"Voice: {problem}");
        await told.ConfigureAwait(false);
    }

    private async Task LookAfterAsync(DateTime now)
    {
        foreach (var (key, say, _) in Upkeep.Advice(await FactsAsync(_stop.Token).ConfigureAwait(false), now).Where(a => a.Urgent))
            if (agenda.FirstIn("upkeep-" + key, TimeSpan.FromDays(7), now)) await watcher.NotifyAsync("Maintenance on your server", say, "upkeep-" + key, false, _stop.Token).ConfigureAwait(false);
    }

    public async Task<string> UpkeepAsync(CancellationToken ct) => Upkeep.Say(await FactsAsync(ct).ConfigureAwait(false), DateTime.Now);

    private static async Task<UpkeepFacts> FactsAsync(CancellationToken ct)
    {
        var h = await HealthReader.ReadAsync(ct).ConfigureAwait(false);
        string? updates = null;
        try { updates = await File.ReadAllTextAsync("/var/lib/update-notifier/updates-available", ct).ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var (all, security) = Upkeep.Waiting(updates);
        return new(h.DiskFreeGb, h.DiskTotalGb, h.Uptime, File.Exists("/run/reboot-required"), all, security, await BackupAsync(ct).ConfigureAwait(false));
    }

    /// <summary>How n8n's nightly backup went, from systemd; reading that needs no rights.</summary>
    private static async Task<(DateTime, bool)?> BackupAsync(CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("systemctl", ["show", "n8n-backup.service", "-p", "Result", "-p", "ExecMainExitTimestamp", "--timestamp=unix"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var said = await p.StandardOutput.ReadToEndAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return Regex.Match(said, @"ExecMainExitTimestamp=@(\d+)") is { Success: true } at
                ? (DateTimeOffset.FromUnixTimeSeconds(long.Parse(at.Groups[1].Value, CultureInfo.InvariantCulture)).LocalDateTime, said.Contains("Result=success")) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException or IOException) { return null; }
    }

    public async Task<string> BriefAsync(Brief kind, bool arabic, CancellationToken ct)
    {
        var now = DateTime.Now;
        var evening = kind == Brief.Evening;
        var weather = automations.FetchAsync("weather", new() { ["day"] = evening ? "tomorrow" : "today" }, arabic, ct);
        var news = automations.FetchAsync("news", new(), arabic, ct);
        var facts = FactsAsync(ct);
        await Task.WhenAll(weather, news, facts).ConfigureAwait(false);

        string Name(string id) => registry.Find(id)?.Name ?? id;
        var fresh = watcher.LastRound is { } round && now - round < TimeSpan.FromMinutes(10);
        var wrong = incidents.OpenNow.Where(i => !i.Maintenance && i.Known.Length == 0 && i.Level > Level.Notice).OrderByDescending(i => i.Level).Select(i => Telling.Title(i, Name(i.Device))).ToList();
        var over = incidents.All.Where(i => !i.Open && !i.Maintenance && i.Level > Level.Notice && i.Ended is { } e && now - e < TimeSpan.FromHours(12)).Select(i => Telling.Title(i, Name(i.Device))).Distinct().ToList();
        var advice = Upkeep.Advice(await facts.ConfigureAwait(false), now).Where(a => a.Urgent).Select(a => a.Say).ToList();
        if (evening && agenda.Proactive && Runnable is { } runnable && recall.Habit(now, runnable) is { } habit
            && !agenda.Items.Any(i => i.Text.Equals(habit.Request, StringComparison.OrdinalIgnoreCase)) && agenda.FirstIn("habit-" + habit.Request, TimeSpan.FromDays(30), now))
            advice.Add($"By the way, on {habit.Days} days lately you said \"{habit.Request}\" around {TimeWords.Clock(habit.At)}. Say \"every day at {TimeWords.Clock(habit.At)} {habit.Request}\" and I'll do it by myself.");
        return DayBrief.Compose(kind, new(now, (await weather.ConfigureAwait(false))?.Say, (await news.ConfigureAwait(false))?.Titles, talk.On(evening ? now.Date.AddDays(1) : now.Date, now), fresh ? wrong : null, over, advice), owner, arabic);
    }

    public void Dispose() => _stop.Cancel();
}
