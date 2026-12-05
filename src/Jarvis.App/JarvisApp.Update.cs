using System.Diagnostics;
using System.Text.Json;
using Jarvis.Core.Hud;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;
using Jarvis.Core.Update;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Updating JARVIS the way apps update themselves. Every copy looks for an update in the background (a Git copy every
/// half hour with a fetch; a ZIP or portable copy every ten minutes against GitHub's latest release). When there is
/// one, a notification by the clock offers it ("click here to install it") and JARVIS says one line, once. Clicking
/// it, saying "update yourself", or the Update button installs it and restarts: a Git copy pulls and rebuilds
/// (scripts\update.ps1); a ZIP copy downloads the release's ZIP, checks it against SHA256SUMS.txt and copies it in
/// (scripts\update-from-zip.ps1), keeping settings, models and data. Nothing is installed without his click or word.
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
            var latest = json.Length > 512 * 1024 ? null : Releases.Parse(json, "https://github.com/" + _config.Updates.Repo + "/releases");
            if (latest is not null && Releases.IsNewer(latest.Version, RunningVersion())) lock (_releaseLock) _release = latest;
            return ReleaseCheck.Decide(true, latest, RunningVersion());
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
        if (!IsGitCheckout) return await InstallReleaseAsync(ct).ConfigureAwait(false);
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
            for (var round = 0; ; round++)
            {
                // A Git copy: a fetch every half hour (every third round). A ZIP copy: GitHub's latest release.
                try
                {
                    if (!IsGitCheckout) await CheckReleaseAsync(CancellationToken.None).ConfigureAwait(false);
                    else if (round % 3 == 0) await CheckGitUpdateAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
                {
                    _log.Write($"Update check failed: {e.Message}");
                }
                await Task.Delay(ReleaseEvery).ConfigureAwait(false);
            }
        });
    }

    private string? _gitBlockedSaid; // said once in the log until it changes

    /// <summary>The background look for a Git copy: new commits on GitHub that pull cleanly are offered once.</summary>
    private async Task CheckGitUpdateAsync(CancellationToken ct)
    {
        if (!_config.Updates.Check) return;
        var status = await CheckForUpdateAsync(ct).ConfigureAwait(false);
        if (status.State == UpdateState.Blocked && status.Say != _gitBlockedSaid)
        {
            _gitBlockedSaid = status.Say;
            _log.Write($"Update check: {status.Say}");
        }
        if (status.State != UpdateState.Available) return;
        var head = await GitAsync("rev-parse --short origin/main", 10, ct).ConfigureAwait(false);
        var key = head.Ok && head.Output.Trim().Length > 0 ? "commit " + head.Output.Trim() : $"{status.Behind} behind";
        _log.Write($"Update available: {UpdateCheck.Changes(status.Behind)} on GitHub ({key}).");
        await OfferUpdateAsync(key, UpdateNotice.What(null, status.Behind)).ConfigureAwait(false);
    }

    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(20) };
    private const long MaxUpdateBytes = 1_500_000_000; // a JARVIS ZIP is far smaller; anything bigger isn't ours

    /// <summary>
    /// A ZIP or portable copy: downloads the new release's ZIP (portable, or source to build here), checks it against
    /// the release's SHA256SUMS.txt, and hands it to scripts\update-from-zip.ps1, which waits for JARVIS to close,
    /// keeps settings, models and data, copies the new files in and starts JARVIS again.
    /// </summary>
    private async Task<ToolResult> InstallReleaseAsync(CancellationToken ct)
    {
        ReleaseInfo? release;
        lock (_releaseLock) release = _release;
        if (release is null)
        {
            var status = await CheckForNewReleaseAsync(ct).ConfigureAwait(false);
            lock (_releaseLock) release = _release;
            if (release is null) return status.State == UpdateState.CantCheck ? ToolResult.Fail(status.Say) : ToolResult.Done(status.Say, status.Say);
        }
        var portable = !File.Exists(Path.Combine(_paths.Root, "Jarvis.slnx"));
        var script = Path.Combine(_paths.Root, "scripts", "update-from-zip.ps1");
        if (!File.Exists(script)) return ToolResult.Fail("The update script is missing from the Jarvis folder, so I can't install the update.");
        if (Releases.UpdateFiles(release, _config.Updates.Repo, portable) is not { } files)
            return ToolResult.Fail($"JARVIS {release.Version} is out, but its release has no {(portable ? "portable" : "source")} ZIP with checksums for me to install. It's at {release.Url}.");
        if (files.Zip.Size > MaxUpdateBytes) return ToolResult.Fail("That update file is far bigger than JARVIS should be, so I didn't download it.");

        _log.Write($"Update: downloading {files.Zip.Name} ({files.Zip.Size / 1_048_576.0:0.0} MB) from GitHub.");
        await OnUi(() => { _tray?.ShowMessage(UpdateNotice.Title, $"Downloading JARVIS {release.Version}. I'll restart when it's ready."); return true; }).ConfigureAwait(false);
        string zipPath;
        try
        {
            var sums = await DownloadHttp.GetStringAsync(files.Sums.Url, ct).ConfigureAwait(false);
            if (sums.Length > 64 * 1024 || Releases.Checksum(sums, files.Zip.Name) is not { } expected)
                return ToolResult.Fail("The release's checksum list doesn't include the update file, so I didn't install it.");
            var folder = Path.Combine(Path.GetTempPath(), "jarvis-update");
            Directory.CreateDirectory(folder);
            zipPath = Path.Combine(folder, Path.GetFileName(files.Zip.Name));
            using (var response = await DownloadHttp.GetAsync(files.Zip.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var to = File.Create(zipPath);
                using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxUpdateBytes) throw new InvalidDataException("the download is bigger than JARVIS should be");
                    sha.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                var got = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (got != expected)
                {
                    to.Close();
                    File.Delete(zipPath);
                    _log.Write($"Update: {files.Zip.Name} didn't match its checksum (expected {expected}, got {got}); deleted, not installed.");
                    return ToolResult.Fail("The download didn't match its checksum, so I deleted it and didn't install anything.");
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.Write($"Update download failed: {ex.Message}");
            return ToolResult.Fail("I couldn't download the update from GitHub. Try again in a bit.");
        }

        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _paths.Root };
        foreach (var arg in new[] { "-NoProfile", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass", "-File", script,
                     "-ZipPath", zipPath, "-WaitPid", Environment.ProcessId.ToString(), "-Restart" })
            info.ArgumentList.Add(arg);
        if (!portable) info.ArgumentList.Add("-Build");
        Process.Start(info);
        var message = $"Installing JARVIS {release.Version} now. I'll be back in a minute or two.";
        _log.Write($"Update: {files.Zip.Name} checked against SHA256SUMS.txt; JARVIS closes so it can be installed.");
        await OnUi(() => { SpeakAside(SleepLine, chime: false, new IslandCard("Updating", SleepLine, [], "sleep")); return true; }).ConfigureAwait(false);
        _ = Task.Delay(TimeSpan.FromSeconds(7)).ContinueWith(_ => OnUi(() => { DestroyWindow(_window); return true; }));
        return ToolResult.Done(message, message);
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
