using System.Diagnostics;
using System.Text.Json.Nodes;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Phrases the owner teaches ("when I say let's begin, open Brave and Claude"), and keeping the brain awake:
/// if Ollama isn't running when JARVIS needs to think, he starts it himself (the Ollama app already installed;
/// nothing is downloaded) and waits for it.
/// </summary>
internal sealed partial class JarvisApp
{
    private void RegisterTeachTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("teach_macro",
            "Remember a phrase that runs several commands: \"when I say let's begin, open Brave and Claude\". " +
            "Each command is a short plain command JARVIS understands on its own (\"open brave\", \"open claude\", \"focus steam\"). " +
            "If he says \"these\" or \"them\", use the apps from the conversation.",
            [
                new ToolParam("phrase", "string", "What he'll say (\"let's begin\")."),
                new ToolParam("commands", "array", "The commands, in order (\"open brave\", \"open claude\")."),
            ], Risk.Change,
            (a, _) =>
            {
                var phrase = a.Text("phrase")?.Trim().Trim('"', '\'', '.', ',') ?? "";
                var commands = (a.Values["commands"] as JsonArray ?? [])
                    .Select(c => c?.GetValue<string>()?.Trim() ?? "").Where(c => c.Length > 0).ToList();
                if (phrase.Length < 2 || commands.Count == 0) return Task.FromResult(ToolResult.Fail("Tell me the phrase and what it should do."));
                var runnable = commands.Where(c => QuickCommands.Match(c) is not null || QuickCommands.Steps(c) is not null).ToList();
                var unknown = commands.Except(runnable).ToList();
                if (runnable.Count == 0) return Task.FromResult(ToolResult.Fail($"I can't run those as quick commands ({string.Join(", ", unknown)}). Say them like \"open Brave\"."));
                _learned?.TeachMacro(phrase, runnable);
                _log.Write($"Taught: \"{phrase}\" → {string.Join("; ", runnable)}");
                var list = runnable.Count == 1 ? runnable[0] : string.Join(", ", runnable.Take(runnable.Count - 1)) + " and " + runnable[^1];
                return Task.FromResult(ToolResult.Done(
                    $"Remembered: when Salem says \"{phrase}\", run {string.Join("; ", runnable)}.{(unknown.Count > 0 ? $" Couldn't use: {string.Join(", ", unknown)}." : "")}",
                    $"Got it. When you say \"{phrase}\", I'll {list.ToLowerInvariant()}."));
            }, QuickAction: true));
    }

    /// <summary>The steps of a phrase the owner taught, ready to run on the quick path; null when the phrase isn't one.</summary>
    private List<QuickCommand>? MacroSteps(string text, bool explorer)
    {
        if (_learned?.Macro(text) is not { Count: > 0 } commands) return null;
        var steps = new List<QuickCommand>();
        foreach (var command in commands)
        {
            if (QuickCommands.Steps(command, explorer) is { } several) steps.AddRange(several);
            else if (QuickCommands.Match(command, explorer) is { } one) steps.Add(one);
            else _log.Write($"Taught phrase \"{text}\": couldn't run \"{command}\".");
        }
        _log.Write($"Taught phrase \"{text}\": {string.Join("; ", commands)}.");
        return steps.Count > 0 ? steps : null;
    }

    /// <summary>"Open Claude" when the Claude app is installed: the app, not claude.ai in Brave.</summary>
    private QuickCommand PreferInstalledApp(QuickCommand step)
    {
        if (step.Tool != "brave_new_tab" || step.Args["search"] is not null || step.Args["site"]?.GetValue<string>() is not { } site) return step;
        if (site.Contains('.', StringComparison.Ordinal)) return step; // an address he said: the website
        return _pc?.InstalledApp(site) is { } app ? new QuickCommand("open_app", new JsonObject { ["name"] = app }) : step;
    }

    // ------------------------------------------------------------ Ollama

    private int _ollamaStarting;

    /// <summary>Whether Ollama answers (a quick local check).</summary>
    private async Task<bool> OllamaUpAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(800);
            using var response = await _http.GetAsync("api/version", timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Makes sure the brain is running before JARVIS thinks: if Ollama isn't answering, starts the installed
    /// Ollama app (or "ollama serve") and waits up to 25 seconds for it. True when it's up.
    /// </summary>
    private async Task<bool> EnsureOllamaAsync(CancellationToken ct)
    {
        if (!_config.Model.StartOllama || await OllamaUpAsync(ct).ConfigureAwait(false)) return true;
        if (Interlocked.Exchange(ref _ollamaStarting, 1) == 0)
        {
            try
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var app = Path.Combine(local, "Programs", "Ollama", "ollama app.exe");
                var cli = Path.Combine(local, "Programs", "Ollama", "ollama.exe");
                if (File.Exists(app)) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true })?.Dispose();
                else if (File.Exists(cli)) Process.Start(new ProcessStartInfo(cli, "serve") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
                else
                {
                    _log.Write("Ollama isn't running, and I can't find it in its usual folder to start it.");
                    return false;
                }
                _log.Write("Ollama wasn't running: starting it.");
                ShowCard(new Jarvis.Core.Hud.IslandCard("Waking up my brain", "Ollama wasn't running, so I've started it. One moment.", []), 10);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _log.Write($"Couldn't start Ollama: {ex.Message}");
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref _ollamaStarting, 0);
            }
        }
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (await OllamaUpAsync(ct).ConfigureAwait(false))
            {
                _log.Write("Ollama is up.");
                return true;
            }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        return false;
    }
}
