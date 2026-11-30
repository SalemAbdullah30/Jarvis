using System.Diagnostics;
using System.Text.Json;
using Jarvis.Core.Hud;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;
using Jarvis.Core.Update;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Updating JARVIS from GitHub without PowerShell: checks for changes every few hours (a fetch, nothing is changed),
/// says so once, and "update yourself" (or the Update button in Settings) pulls, rebuilds and restarts. The work is
/// done by scripts\update.ps1, which waits for this copy to close first, since a running JARVIS.exe is locked.
/// </summary>
internal sealed partial class JarvisApp
{

    private void RegisterUpdateTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("check_update",
            "Check GitHub for a new JARVIS update and say whether there is one. Nothing is changed.",
            [], Risk.Read,
            async (_, ct) =>
            {
                var status = await CheckForUpdateAsync(ct).ConfigureAwait(false);
                return status.State is UpdateState.CantCheck or UpdateState.Blocked ? ToolResult.Fail(status.Say) : ToolResult.Done(status.Say, status.Say);
            }, QuickAction: true));

        r.Add(new ToolSpec("jarvis_version",
            "Say which version of JARVIS is running: the git commit it was built from and when it was built. Use it to check an update took effect.",
            [], Risk.Read,
            async (_, ct) =>
            {
                var head = await GitAsync("rev-parse --short HEAD", 10, ct).ConfigureAwait(false);
                var commit = head.Ok && head.Output.Trim().Length > 0 ? head.Output.Trim() : "unknown";
                var built = Environment.ProcessPath is { } exe ? File.GetLastWriteTime(exe) : DateTime.Now;
                var text = $"JARVIS is running commit {commit}, built {built:d MMM yyyy} at {built:h:mm tt}.";
                return ToolResult.Done(text, text);
            }, QuickAction: true));

        r.Add(new ToolSpec("update_jarvis",
            "Update JARVIS from GitHub and restart it: pulls the latest changes, rebuilds, and starts again (about a minute). Use only when Salem asks to update JARVIS.",
            [], Risk.Change,
            async (_, ct) => await ApplyUpdateAsync(ct).ConfigureAwait(false), QuickAction: true));
    }

    /// <summary>Fetches from GitHub (no password prompt, a time limit) and works out whether this copy is behind.</summary>
    private async Task<UpdateStatus> CheckForUpdateAsync(CancellationToken ct)
    {
        if (!IsGitCheckout) return await CheckForNewReleaseAsync(ct).ConfigureAwait(false);
        var fetch = await GitAsync("fetch --quiet origin", 90, ct).ConfigureAwait(false);
        var counts = await GitAsync("rev-list --left-right --count HEAD...origin/main", 20, ct).ConfigureAwait(false);
        var numstat = await GitAsync("-c core.fileMode=false diff --ignore-cr-at-eol --numstat", 60, ct).ConfigureAwait(false);
        return UpdateCheck.Decide(fetch.Ok, counts.Output, numstat.Output);
    }

    /// <summary>For a portable or ZIP copy: asks GitHub for the newest published release. Only when updates are on in settings.</summary>
    private async Task<UpdateStatus> CheckForNewReleaseAsync(CancellationToken ct)
    {
        if (!_config.Updates.Check)
            return new UpdateStatus(UpdateState.CantCheck, 0, "Update checks are turned off in settings, so I haven't looked.");
        var url = Releases.LatestUrl(_config.Updates.Repo);
        if (url is null)
            return new UpdateStatus(UpdateState.CantCheck, 0, "The update repository in settings isn't valid (updates.repo).");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("JARVIS/" + RunningVersion());
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await ReleaseHttp.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return ReleaseCheck.Decide(false, null, RunningVersion());
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ReleaseCheck.Decide(true, Releases.Parse(json), RunningVersion());
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            _log.Write($"Release check failed: {ex.Message}");
            return ReleaseCheck.Decide(false, null, RunningVersion());
        }
    }

    /// <summary>Starts scripts\update.ps1 with this process's id, then closes JARVIS so the build can replace its files.</summary>
    private async Task<ToolResult> ApplyUpdateAsync(CancellationToken ct)
    {
        if (!IsGitCheckout) return ReleaseUpdateAnswer();
        var status = await CheckForUpdateAsync(ct).ConfigureAwait(false);
        if (status.State == UpdateState.Blocked) return ToolResult.Fail(status.Say);
        var pull = status.State == UpdateState.Available;
        var script = Path.Combine(_paths.Root, "scripts", "update.ps1");
        if (!File.Exists(script)) return ToolResult.Fail("The update script is missing from the Jarvis folder, so I can't update.");

        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _paths.Root };
        foreach (var arg in new[] { "-NoProfile", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass", "-File", script, "-WaitPid", Environment.ProcessId.ToString() })
            info.ArgumentList.Add(arg);
        if (pull) info.ArgumentList.Add("-Pull");
        Process.Start(info);

        var message = pull
            ? $"Updating now: {UpdateCheck.Changes(status.Behind)} from GitHub. I'll be back in a minute or two."
            : "Rebuilding JARVIS from this PC's copy now. I'll be back in a minute or two.";
        _log.Write($"Update: JARVIS closes so the update can run (pull: {pull}).");
        await OnUi(() => { SpeakAside(SleepLine, chime: false, new IslandCard("Updating", SleepLine, [], "sleep")); return true; }).ConfigureAwait(false);
        _ = Task.Delay(TimeSpan.FromSeconds(7)).ContinueWith(_ => OnUi(() => { DestroyWindow(_window); return true; }));
        return ToolResult.Done(message, message);
    }

    private const string SleepLine = "Let me sleep. I'll wake up stronger.";
    private const string WakeLine = "I'm back, sir, and stronger than before.";

    /// <summary>
    /// Checks GitHub's latest release every ten minutes (first check a minute after start) for every install, cloned or
    /// downloaded. Pushing code does nothing by itself; publishing a GitHub release is what tells people.
    /// </summary>
    private void StartUpdateWatch()
    {
        // The copy that came back from an update says so (scripts\update.ps1 passes --updated only after a good build).
        if (Environment.GetCommandLineArgs().Contains("--updated"))
            _ = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ => OnUi(() => { SpeakAside(WakeLine, chime: true, new IslandCard("Back online", WakeLine, [], "wake")); return true; }));
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            while (true)
            {
                try { await CheckReleaseAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
                {
                    _log.Write($"Update check failed: {e.Message}");
                }
                await Task.Delay(ReleaseEvery).ConfigureAwait(false);
            }
        });
    }

    /// <summary>Runs git in the Jarvis folder with no password prompt and a time limit.</summary>
    private async Task<(bool Ok, string Output)> GitAsync(string arguments, int seconds, CancellationToken ct)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = _paths.Root };
        // core.safecrlf=false: no line-ending warning per file (it was 180 lines of noise on every check).
        foreach (var part in new[] { "-c", $"safe.directory={_paths.Root}", "-c", "core.safecrlf=false" }.Concat(arguments.Split(' '))) info.ArgumentList.Add(part);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            using var process = Process.Start(info);
            if (process is null) return (false, "");
            var output = process.StandardOutput.ReadToEndAsync(ct);
            // Read the errors too: git writes a line-ending warning per file there, and an unread pipe fills and stalls it.
            var errors = process.StandardError.ReadToEndAsync(ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                _log.Write($"git {arguments.Split(' ')[0]} took longer than {seconds} s and was stopped.");
                return (false, "");
            }
            _ = await errors.ConfigureAwait(false);
            return (process.ExitCode == 0, await output.ConfigureAwait(false));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Write($"git {arguments.Split(' ')[0]}: {e.Message}");
            return (false, "");
        }
    }
}
