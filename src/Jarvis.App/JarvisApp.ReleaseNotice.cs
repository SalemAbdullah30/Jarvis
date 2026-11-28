using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Config;
using Jarvis.Core.Hud;
using Jarvis.Core.Modes;
using Jarvis.Core.Tools;
using Jarvis.Core.Update;

namespace Jarvis.App;

/// <summary>
/// For people who installed JARVIS from a release (no git folder): with updates turned on in settings, JARVIS
/// checks GitHub's latest release every six hours and, once per version, tells you: a notification by the clock,
/// one spoken line, and a card in the HUD. It never downloads or installs anything itself, and it never moves focus.
/// </summary>
internal sealed partial class JarvisApp
{
    private static readonly HttpClient ReleaseHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private ReleaseInfo? _release; // the newest release, when it is newer than the copy running
    private readonly Lock _releaseLock = new();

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
    private async Task CheckReleaseAsync(CancellationToken ct)
    {
        if (!_config.Updates.Check) return;
        var url = Releases.LatestUrl(_config.Updates.Repo);
        if (url is null) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("JARVIS/" + RunningVersion());
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await ReleaseHttp.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _log.Write($"Update check: GitHub answered {(int)response.StatusCode}; trying again in six hours.");
            return;
        }
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (json.Length > 512 * 1024) return; // a release answer is never this big: refuse rather than parse it
        var release = Releases.Parse(json, "https://github.com/" + _config.Updates.Repo + "/releases");
        if (release is null || !Releases.IsNewer(release.Version, RunningVersion()))
        {
            lock (_releaseLock) _release = null;
            return;
        }
        lock (_releaseLock) _release = release;
        _log.Write($"Update available: JARVIS {release.Version} (this copy is {RunningVersion()}), {release.Url}");
        if (AnnouncedVersion() == release.Version) return; // already said once for this version
        RememberAnnounced(release.Version);
        await AnnounceReleaseAsync(release).ConfigureAwait(false);
    }

    /// <summary>The notification by the clock, one spoken line (not in gaming or when quiet), and a HUD card.</summary>
    private async Task AnnounceReleaseAsync(ReleaseInfo release)
    {
        var line = $"Good news, {Jarvis.Core.Config.Owner.Name}. JARVIS {release.Version} is out. Say what's new to hear the changes.";
        await OnUi(() =>
        {
            _tray?.ShowMessage("JARVIS update", $"JARVIS {release.Version} is available. Say \"what's new\" to hear the changes.");
            if (_mode != PerformanceMode.Gaming && !_modes.Muted && !_modes.EffectivelyQuiet)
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
