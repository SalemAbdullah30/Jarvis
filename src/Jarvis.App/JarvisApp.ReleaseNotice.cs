using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Config;
using Jarvis.Core.Hud;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;
using Jarvis.Core.Update;

namespace Jarvis.App;

/// <summary>
/// For everyone (cloned or downloaded): with updates turned on in settings, JARVIS checks GitHub's latest published
/// release every ten minutes. When a newer one appears, it shows a notification by the clock and a card in the HUD,
/// and says one line out loud once it is allowed to speak (not while a game runs, and not when muted or quiet).
/// It never downloads or installs anything itself, and it never moves focus.
/// </summary>
internal sealed partial class JarvisApp
{
    private static readonly HttpClient ReleaseHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan ReleaseEvery = TimeSpan.FromMinutes(10);
    private ReleaseInfo? _release; // the newest release, when it is newer than the copy running
    private readonly Lock _releaseLock = new();
    private string? _releaseEtag; // GitHub's version tag for the answer we last got: unchanged means a cheap 304
    private string? _trayNoticeFor; // the version the notification by the clock was already shown for

    private bool IsGitCheckout => Directory.Exists(Path.Combine(_paths.Root, ".git"));

    private static string RunningVersion() =>
        typeof(JarvisApp).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    private void RegisterReleaseTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("whats_new",
            "Say what's new in the latest JARVIS release, or that this copy is the latest. Nothing is downloaded or changed.",
            [], Risk.Read,
            (_, _) =>
            {
                ReleaseInfo? release;
                lock (_releaseLock) release = _release;
                if (release is null) return Task.FromResult(ToolResult.Done("You have the latest JARVIS.", "You have the latest JARVIS."));
                var notes = Releases.Summary(release.Notes);
                var say = $"JARVIS {release.Version} is out. {(notes.Length > 0 ? notes : "Get it from the release page.")}";
                return Task.FromResult(ToolResult.Done($"{say} Get it from {release.Url}.", say));
            }, QuickAction: true));
    }

    /// <summary>What "update JARVIS" says for a copy installed from a release: where to get the new one. It never installs.</summary>
    private ToolResult ReleaseUpdateAnswer()
    {
        ReleaseInfo? release;
        lock (_releaseLock) release = _release;
        if (release is null)
            return ToolResult.Done("You have the latest JARVIS, or updates are turned off in settings.", "You have the latest JARVIS.");
        var say = $"JARVIS {release.Version} is ready. Close JARVIS, get it from the release page, and start it again. I won't install it myself.";
        return ToolResult.Done($"{say} Release page: {release.Url}", say);
    }

    /// <summary>One release check. Quiet when updates are off or GitHub can't be reached; the log says why.</summary>
    private int _releaseFailCode; // the last failing answer, so a lasting one is logged once

    private async Task CheckReleaseAsync(CancellationToken ct)
    {
        if (!_config.Updates.Check) return;
        var url = Releases.LatestUrl(_config.Updates.Repo);
        if (url is null) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("JARVIS/" + RunningVersion());
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (_releaseEtag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", _releaseEtag);
        using var response = await ReleaseHttp.SendAsync(request, ct).ConfigureAwait(false);
        ReleaseInfo? release;
        if (response.StatusCode == System.Net.HttpStatusCode.NotModified)
        {
            // Nothing new on GitHub since the last check: use what we already know.
            lock (_releaseLock) release = _release;
        }
        else
        {
            if (!response.IsSuccessStatusCode)
            {
                // Said once, not every ten minutes: 404 is what GitHub answers while the repository has no published
                // release yet (or is private), which is normal, so it isn't an error.
                var code = (int)response.StatusCode;
                if (code != _releaseFailCode)
                    _log.Write(code == 404
                        ? $"Update check: {_config.Updates.Repo} has no published release on GitHub yet (or is private). I'll keep checking quietly."
                        : $"Update check: GitHub answered {code}; trying again in ten minutes (said once until it changes).");
                _releaseFailCode = code;
                return;
            }
            _releaseFailCode = 0;
            _releaseEtag = response.Headers.ETag?.ToString();
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (json.Length > 512 * 1024) return; // a release answer is never this big: refuse rather than parse it
            release = Releases.Parse(json, "https://github.com/" + _config.Updates.Repo + "/releases");
            if (release is not null && !Releases.IsNewer(release.Version, RunningVersion())) release = null;
            lock (_releaseLock) _release = release;
            if (release is not null) _log.Write($"Update available: JARVIS {release.Version} (this copy is {RunningVersion()}), {release.Url}");
        }
        if (release is null) return;
        if (_trayNoticeFor != release.Version)
        {
            _trayNoticeFor = release.Version;
            await OnUi(() =>
            {
                _tray?.ShowMessage("JARVIS update", $"JARVIS {release.Version} is available. Say \"what's new\" to hear the changes.");
                return true;
            }).ConfigureAwait(false);
        }
        // Spoken once per version. If a game or quiet mode blocks it now, it waits here and is said at a later check.
        if (AnnouncedVersion() == release.Version) return;
        if (_mode == PerformanceMode.Gaming || _modes.Muted || _modes.EffectivelyQuiet) return;
        RememberAnnounced(release.Version);
        await AnnounceReleaseAsync(release).ConfigureAwait(false);
    }

    /// <summary>One spoken line and a HUD card. The caller has already checked that speaking is allowed right now.</summary>
    private async Task AnnounceReleaseAsync(ReleaseInfo release)
    {
        var line = $"Good news, {Jarvis.Core.Config.Owner.Name}. JARVIS {release.Version} is out. Say what's new to hear the changes.";
        await OnUi(() =>
        {
            SpeakAside(line, chime: true, new IslandCard("JARVIS update", line, []));
            return true;
        }).ConfigureAwait(false);
    }

    private string AnnouncedFile => Path.Combine(_paths.Data, "updates.json");

    /// <summary>The version JARVIS last announced, so each release is said once, not at every start.</summary>
    private string? AnnouncedVersion()
    {
        try
        {
            if (!File.Exists(AnnouncedFile)) return null;
            return JsonNode.Parse(File.ReadAllText(AnnouncedFile))?["announced"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private void RememberAnnounced(string version)
    {
        try
        {
            Directory.CreateDirectory(_paths.Data);
            File.WriteAllText(AnnouncedFile, new JsonObject { ["announced"] = version }.ToJsonString());
        }
        catch (IOException ex)
        {
            _log.Write($"Couldn't save the update note: {ex.Message}");
        }
    }
}
