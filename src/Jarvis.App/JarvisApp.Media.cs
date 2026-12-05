using System.Text.Json.Nodes;
using Jarvis.Core.Desktop;
using Jarvis.Core.Files;
using Jarvis.Core.Tools;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Videos and songs on the PC, and "pause" / "play" for whatever is actually playing. "Pause" used to mean
/// the YouTube tab in Brave only: with a video open in Windows Media Player and Brave closed it failed with
/// "Brave's JARVIS extension isn't connected", and "play the video JARVIS say" opened jarvis-say.com.
/// </summary>
internal sealed partial class JarvisApp
{
    private void RegisterMediaTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("play_file",
            "Play a video or song that's on this PC (Desktop, Videos, Downloads, Music) in its own player, found by words from its name: " +
            "\"play the video JARVIS say\" opens JARVIS-say-my-name.mp4. Use this for any video or song he names that isn't on YouTube. Never a website.",
            [new ToolParam("name", "string", "Words from the file's name as he said them, e.g. \"JARVIS say\".")], Risk.Change,
            (a, _) => Task.FromResult(PlayFile(a.Text("name") ?? "")), QuickAction: true));
        _pc!.NoYouTube = PauseOrPlayAnywhereAsync;
        _pc.FileByName = spoken => !Path.IsPathRooted(spoken) && PlayFile(spoken) is { Ok: true } played ? played : null;
        _pc.PlayerWindow = () => PlayerWindow() is { } w ? $"{w.App}: {w.Title}" : null;
    }

    /// <summary>The folders a video he names is looked for in, in this order.</summary>
    private IEnumerable<string> MediaFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spoken in new[] { "desktop", "videos", "downloads", "music" })
            if (_pc!.Files.Folder(spoken) is { } f && Directory.Exists(f) && seen.Add(f)) yield return f;
        if (LastFolder is { } last && Directory.Exists(last) && seen.Add(last)) yield return last;
    }

    private (string Path, DateTime At)? _lastPlayed;

    private ToolResult PlayFile(string spoken)
    {
        var name = MediaFiles.CleanSpoken(spoken);
        if (name.Length < 2) return ToolResult.Fail("Which video? Say a word or two from its name.");
        var files = new List<string>();
        foreach (var folder in MediaFolders())
        {
            try
            {
                // The folder itself and one level down (a "Videos\Clips" folder), never the whole drive.
                files.AddRange(Directory.EnumerateFiles(folder).Where(MediaFiles.IsMedia));
                foreach (var sub in Directory.EnumerateDirectories(folder).Take(60))
                    try { files.AddRange(Directory.EnumerateFiles(sub).Where(MediaFiles.IsMedia).Take(200)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        var best = MediaFiles.Best(files, name);
        if (best is null)
        {
            var some = files.Take(5).Select(Path.GetFileName).ToList();
            return ToolResult.Fail($"I can't find a video or song called \"{name}\" on your Desktop, Videos, Downloads or Music." +
                                   (some.Count > 0 ? $" There's {string.Join(", ", some)}." : "") + " I didn't open anything on the web; say \"on YouTube\" if you meant YouTube.");
        }
        // The model sometimes asks twice in one go ("jarvis say my name", then "say my name"): one player window, not two.
        if (_lastPlayed is { } recent && string.Equals(recent.Path, best, StringComparison.OrdinalIgnoreCase) && DateTime.UtcNow - recent.At < TimeSpan.FromSeconds(15))
            return ToolResult.Done($"{Path.GetFileName(best)} is already playing (opened a moment ago).", $"Playing {Path.GetFileNameWithoutExtension(best)}.");
        var (ok, message) = _pc!.Files.Open(best);
        if (!ok) return ToolResult.Fail(message);
        _lastPlayed = (best, DateTime.UtcNow);
        _actions.Write("play_file", new JsonObject { ["name"] = name }, true, best);
        return ToolResult.Done($"Playing {Path.GetFileName(best)} (from {Path.GetDirectoryName(best)}).", $"Playing {Path.GetFileNameWithoutExtension(best)}.");
    }

    /// <summary>A video or music player window (Windows Media Player, Media Player, VLC, MPC, PotPlayer, mpv, Movies &amp; TV).</summary>
    private WindowInfo? PlayerWindow() => _pc!.Desktop.Windows().FirstOrDefault(w =>
        System.Text.RegularExpressions.Regex.IsMatch(w.Process, @"^(wmplayer|microsoft\.media\.player|vlc|mpc-hc(64)?|mpc-be(64)?|potplayer(mini)?(64)?|mpv|video\.ui|zune|foobar2000|aimp|musicbee|winamp)\.exe$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    private const int AppCommandPlayPause = 14, AppCommandPlay = 46, AppCommandPause = 47;

    /// <summary>
    /// "Pause" / "play" with no YouTube tab to do it in (Brave closed, or no YouTube open): a player window gets the
    /// command itself (play or pause, not a toggle); otherwise the media key goes to whatever Windows says is playing.
    /// A window message to the player, the same as its own Play/Pause button; no key is pressed.
    /// </summary>
    private Task<ToolResult?> PauseOrPlayAnywhereAsync(string action, CancellationToken ct)
    {
        if (action is not ("play" or "pause")) return Task.FromResult<ToolResult?>(null);
        // Something Windows knows is playing (Spotify, the new Media Player): the media key reaches it.
        if (_media?.Current is { } now)
        {
            var (ok, _) = _pc!.Sound.Media("play_pause");
            var verb = action == "pause" ? "Paused" : "Playing";
            return Task.FromResult<ToolResult?>(ok ? ToolResult.Done($"{verb} {now.Title} ({now.App}) with the media key.", $"{verb}.") : null);
        }
        if (PlayerWindow() is { } player)
        {
            var command = action == "pause" ? AppCommandPause : AppCommandPlay;
            PostMessageW((IntPtr)player.Handle, WM_APPCOMMAND, (IntPtr)player.Handle, (IntPtr)(command << 16));
            _pc!.NoteApp(player.App);
            return Task.FromResult<ToolResult?>(ToolResult.Done($"Sent {action} to {player.App} ({player.Title}).", action == "pause" ? "Paused." : "Playing."));
        }
        var (sent, _) = _pc!.Sound.Media("play_pause");
        return Task.FromResult<ToolResult?>(sent ? ToolResult.Done("Nothing I can see is playing; pressed the media play/pause key for whatever is.", action == "pause" ? "Paused." : "Playing.") : null);
    }
}
