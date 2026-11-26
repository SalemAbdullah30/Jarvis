using System.Diagnostics;
using System.Text.Json.Nodes;
using Jarvis.Core.Desktop;
using Jarvis.Core.Files;
using Jarvis.Core.Gaming;
using Jarvis.Core.Tools;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// Into each app through its own front door, never keys or mouse: VS Code's command line (open a file, a new
/// file, a project), Steam's steam:// links (a game's library page, downloads, friends, the store), and Windows
/// Settings' ms-settings: pages. The app comes forward because Salem asked for something in it.
/// </summary>
internal sealed partial class JarvisApp
{
    private void RegisterAppTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("vscode",
            "Work in VS Code: open a file from the open folder by name, start a new file (VS Code creates it when Salem saves), or open a project folder. " +
            "Use this, not typing, for \"make a new file called main.py in VS Code\" or \"open QuickCommands.cs\".",
            [
                new ToolParam("action", "string", "What to do.", Choices: ["new_file", "open", "open_project"]),
                new ToolParam("name", "string", "The file name (\"main.py\") or project name (\"Jarvis\").", Required: false),
                new ToolParam("line", "number", "Go to this line after opening.", Required: false),
            ], Risk.Change,
            async (a, ct) => await VsCodeAsync(a.Text("action") ?? "open", a.Text("name"), (int?)a.Number("line"), ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("steam",
            "Open a place in Steam: the library, downloads, friends, the store or Steam's settings, or one installed game's library page or store page.",
            [
                new ToolParam("place", "string", "Where.", Choices: ["library", "downloads", "friends", "store", "settings", "game", "store_page"]),
                new ToolParam("game", "string", "For game or store_page: the game's name.", Required: false),
            ], Risk.Change,
            (a, _) => Task.FromResult(OpenSteam(a.Text("place") ?? "library", a.Text("game"))), QuickAction: true));

        r.Add(new ToolSpec("windows_settings",
            "Open a Windows Settings page: sound, bluetooth, display, wifi, network, apps, default apps, startup apps, notifications, power, storage, " +
            "mouse, keyboard, windows update, microphone, camera, privacy, background, colors (dark mode), taskbar, date and time, about, gaming. " +
            "Not JARVIS's own settings (that's open_hud).",
            [new ToolParam("page", "string", "The page, in his words (\"sound\", \"dark mode\").")], Risk.Change,
            (a, _) => Task.FromResult(OpenSettingsPage(a.Text("page") ?? ""))));
    }

    // ------------------------------------------------------------ VS Code

    private async Task<ToolResult> VsCodeAsync(string action, string? name, int? line, CancellationToken ct)
    {
        var exe = VsCodeExe();
        if (exe is null) return ToolResult.Fail("I can't find VS Code's program on this PC.");
        var window = PickWindow("VS Code");

        if (action == "open_project")
        {
            var project = name is null ? null : FindProject(name);
            if (project is null) return ToolResult.Fail(name is null ? "Which project?" : $"I can't find a project called {name}.");
            if (!RunVsCode(exe, ["-n", project])) return ToolResult.Fail("VS Code didn't start.");
            _pc!.NoteApp("VS Code");
            return ToolResult.Done($"Opened {project} in VS Code.", $"{Path.GetFileName(project)} is open in VS Code.");
        }

        var folder = VsCodeFolder(window);
        if (action == "new_file")
        {
            var fileName = name is null ? null : AppIntegrations.SpokenFileName(name);
            if (fileName is null) return ToolResult.Fail("What should I call the new file?");
            if (folder is null) return ToolResult.Fail("I can't tell which folder VS Code has open. Open a folder in VS Code first, sir.");
            var path = Path.Combine(folder, fileName);
            if (ProtectedPaths.SecretReason(path) is { } secret) return ToolResult.Fail($"I'd rather not: {secret}");
            var existed = File.Exists(path);
            // VS Code opens an editor for a file that doesn't exist yet and creates it when Salem saves.
            // JARVIS itself writes nothing.
            if (!RunVsCode(exe, ["-r", path])) return ToolResult.Fail("VS Code didn't take the request.");
            _pc!.NoteApp("VS Code");
            _log.Write($"VS Code: {(existed ? "opened" : "new file")} {path}");
            return existed
                ? ToolResult.Done($"{fileName} already exists in {Path.GetFileName(folder)}; opened it.", $"{fileName} already exists, so I've opened it.")
                : ToolResult.Done($"Started {fileName} in {folder}. VS Code creates it when Salem saves.", $"{fileName} is ready in VS Code. It's created when you save.");
        }

        // open: a file in the open folder, else a project by that name
        if (string.IsNullOrWhiteSpace(name)) return ToolResult.Fail("Which file should I open?");
        var file = folder is null ? null : await Task.Run(() => FindInFolder(folder, name), ct).ConfigureAwait(false);
        if (file is not null)
        {
            if (ProtectedPaths.SecretReason(file) is { } secret) return ToolResult.Fail($"I'd rather not open that: {secret}");
            var args = line is > 0 ? new[] { "-r", "-g", $"{file}:{line}" } : ["-r", file];
            if (!RunVsCode(exe, args)) return ToolResult.Fail("VS Code didn't take the request.");
            _pc!.NoteApp("VS Code");
            return ToolResult.Done($"Opened {file} in VS Code{(line is > 0 ? $" at line {line}" : "")}.", $"{Path.GetFileName(file)} is open{(line is > 0 ? $", line {line}" : "")}.");
        }
        if (FindProject(name!) is { } proj && RunVsCode(exe, ["-n", proj]))
        {
            _pc!.NoteApp("VS Code");
            return ToolResult.Done($"Opened the project {proj} in VS Code.", $"{Path.GetFileName(proj)} is open in VS Code.");
        }
        return ToolResult.Fail(folder is null
            ? $"I can't find {name}, and I can't tell which folder VS Code has open."
            : $"I can't find a file called {name} in {Path.GetFileName(folder)}.");
    }

    private static string? VsCodeExe()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] candidates =
        [
            Path.Combine(local, "Programs", "Microsoft VS Code", "bin", "code.cmd"),
            Path.Combine(programs, "Microsoft VS Code", "bin", "code.cmd"),
            Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(programs, "Microsoft VS Code", "Code.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Runs VS Code's command line (hidden; it hands the request to the VS Code window that's open).</summary>
    private bool RunVsCode(string exe, IReadOnlyList<string> args)
    {
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var p = Process.Start(info);
            return p is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _log.Write($"VS Code didn't start: {ex.Message}");
            return false;
        }
    }

    /// <summary>The folder open in VS Code, from its own window records and the window's title.</summary>
    private static string? VsCodeFolder(WindowInfo? window)
    {
        var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Code", "User", "globalStorage", "storage.json");
        try
        {
            if (!File.Exists(storage)) return null;
            var folder = AppIntegrations.VsCodeFolder(File.ReadAllText(storage), window?.Title);
            return folder is not null && Directory.Exists(folder) ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A file by name in a folder (not in build output, dependencies or .git): exact name first, then the closest.</summary>
    private static string? FindInFolder(string folder, string spoken)
    {
        var wanted = AppIntegrations.SpokenFileName(spoken) ?? spoken.Trim();
        var key = Jarvis.Core.Screen.UiElements.NameKey(wanted);
        string? exact = null, close = null;
        var seen = 0;
        var deadline = DateTime.UtcNow.AddSeconds(2);
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0 && seen < 20000 && DateTime.UtcNow < deadline)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    seen++;
                    var n = Path.GetFileName(f);
                    if (n.Equals(wanted, StringComparison.OrdinalIgnoreCase)) { exact = f; break; }
                    if (close is null && key.Length >= 3 && Jarvis.Core.Screen.UiElements.NameKey(n).StartsWith(key, StringComparison.Ordinal)) close = f;
                }
                if (exact is not null) break;
                foreach (var d in Directory.EnumerateDirectories(dir))
                    if (!AppIntegrations.SkipFolder(Path.GetFileName(d).ToLowerInvariant())) stack.Push(d);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return exact ?? close;
    }

    // ------------------------------------------------------------ Steam

    private ToolResult OpenSteam(string place, string? gameName)
    {
        string? appId = null;
        InstalledGame? game = null;
        if (place is "game" or "store_page")
        {
            game = gameName is null ? null : GameLibrary.Find(_pc!.Games(), gameName, "Steam");
            appId = game is null ? null : AppIntegrations.SteamAppId(game);
            if (appId is null) return ToolResult.Fail(gameName is null ? "Which game?" : $"I can't find {gameName} among your installed Steam games.");
        }
        var uri = AppIntegrations.SteamUri(place, appId);
        if (uri is null) return ToolResult.Fail($"I don't know that part of Steam ({place}).");
        if ((long)ShellExecuteW(IntPtr.Zero, "open", uri, null, null, 1) <= 32) return ToolResult.Fail("Steam didn't open that. Is Steam installed?");
        _pc!.NoteApp("Steam");
        _actions.Write("steam", new JsonObject { ["place"] = place, ["game"] = game?.Name }, true, uri);
        return place switch
        {
            "game" => ToolResult.Done($"Opened {game!.Name} in the Steam library.", $"Here's {game.Name} in your library."),
            "store_page" => ToolResult.Done($"Opened {game!.Name}'s store page in Steam.", $"{game.Name}'s store page."),
            "friends" => ToolResult.Done("Opened Steam friends.", "Your friends list."),
            _ => ToolResult.Done($"Opened Steam's {place}.", $"Steam {place}."),
        };
    }

    /// <summary>"Show me Black Ops 2" with Steam in front (or named): open that game's library page, no searching or scrolling.</summary>
    private ToolResult? SteamGamePage(string thing, WindowInfo window)
    {
        if (window.App != "Steam") return null;
        var game = GameLibrary.Find(_pc!.Games(), thing, "Steam");
        if (game is null || AppIntegrations.SteamAppId(game) is null) return null;
        // Only a clear match: "Black Ops 2" must not open "Black Ops 6".
        var key = Jarvis.Core.Screen.UiElements.NameKey(thing);
        if (Jarvis.Core.Screen.UiElements.NameScore(key, game.Name) < 70) return null;
        var result = OpenSteam("game", game.Name);
        return result.Ok ? result : null;
    }

    // ------------------------------------------------------------ Windows Settings

    private ToolResult OpenSettingsPage(string spoken)
    {
        if (AppIntegrations.SettingsPage(spoken) is not { } page) return ToolResult.Fail($"I don't know a Settings page for \"{spoken}\".");
        if ((long)ShellExecuteW(IntPtr.Zero, "open", page.Uri, null, null, 1) <= 32) return ToolResult.Fail("Windows didn't open Settings.");
        _pc!.NoteApp("Settings");
        return ToolResult.Done($"Opened Settings: {page.Name}.", page.Uri == "ms-settings:" ? "Settings." : $"{page.Name} settings.");
    }
}
