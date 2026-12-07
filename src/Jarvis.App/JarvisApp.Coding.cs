using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Chat;
using Jarvis.Core.Coding;
using Jarvis.Core.Infrastructure;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// JARVIS and code. "Fix yourself": he reads his own logs (and his health check), lists what went wrong in a box of
/// its own, and offers three ways to fix it: himself (his local model proposes the change, shown first, applied only
/// when Salem approves, then built and tested in Debug and undone if anything fails), Claude Code or Codex (their
/// command runs in the Jarvis folder, then he builds and tests their change). "Write me a script that …": his model
/// writes it into a file in the folder Salem names (or the project open in VS Code) and opens it in VS Code.
/// </summary>
internal sealed partial class JarvisApp
{
    /// <summary>What the code box shows. Kinds: issues, thinking, proposal, working, result.</summary>
    private sealed class CodeBox
    {
        public string Kind = "";
        public string Title = "";
        public string Text = "";
        public List<SelfIssue> Issues = [];
        public List<CodeEdit> Edits = [];
        public List<string> Lines = [];
        public string[] Actions = [];
        public bool Busy;
        public int Version;
    }

    private readonly Lock _boxLock = new();
    private CodeBox _box = new();
    private Hud.HudWindow? _boxWindow;
    private CancellationTokenSource? _boxWork;
    private List<SelfIssue> _fixIssues = []; // what "send them to Claude" sends: the issues last shown (or the ones ticked)

    private bool HasSource => File.Exists(Path.Combine(_paths.Root, "Jarvis.slnx"));

    private void RegisterCodingTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("check_myself",
            "Look through JARVIS's own logs (and his health check) for errors and failures, and show them in a box with the choices: " +
            "fix them himself, send them to Claude Code, or send them to Codex. Use for \"fix yourself\", \"check yourself for errors\", " +
            "\"what's wrong with you\", \"find your bugs\". Nothing is changed.",
            [], Risk.Read, async (_, ct) => await CheckMyselfAsync(ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("fix_myself",
            "Fix the problems JARVIS last found in himself (check_myself first): \"self\" (his own model proposes a change, shown before it's applied), " +
            "\"claude\" (Claude Code fixes them) or \"codex\" (Codex fixes them). Use when he says \"fix them yourself\", \"send them to Claude\", \"give it to Codex\".",
            [new ToolParam("how", "string", "Who fixes them.", Choices: ["self", "claude", "codex"])], Risk.Change,
            (a, _) => Task.FromResult(StartFix(a.Text("how") switch { "claude" => Fixer.Claude, "codex" => Fixer.Codex, _ => Fixer.Self })), QuickAction: true));

        r.Add(new ToolSpec("apply_fix",
            "Apply (or cancel) the fix JARVIS proposed to his own code and shown in the box, then build and test it (undone if anything fails). Only after Salem says apply it.",
            [new ToolParam("cancel", "boolean", "True to throw the proposal away instead.", Required: false)], Risk.Change,
            (a, _) => Task.FromResult(a.Text("cancel") is "true" or "True" ? CancelProposal() : ApplyProposal()), QuickAction: true));

        r.Add(new ToolSpec("open_in_vscode",
            "Open a folder (a project, a directory) in VS Code: \"open the Minecraft directory in VS Code\". Finds it by name on the Desktop, in Documents, " +
            "source\\repos, the home folder or AppData (\"Minecraft\" finds .minecraft), or takes a full path.",
            [new ToolParam("folder", "string", "The folder's name as he said it, or a full path.")], Risk.Change,
            (a, _) => Task.FromResult(OpenFolderInVsCode(a.Text("folder") ?? "")), QuickAction: true));

        r.Add(new ToolSpec("open_terminal",
            "Open a new PowerShell (or Windows Terminal, Command Prompt) window that starts in a folder: \"open the Jarvis directory in PowerShell\", " +
            "\"open a terminal in my Minecraft folder\". Finds the folder by name like open_in_vscode (\"Jarvis\" is his own folder), or takes a full path. " +
            "Use this, not focus_window, when no such window is open yet.",
            [
                new ToolParam("folder", "string", "The folder's name as he said it, or a full path."),
                new ToolParam("shell", "string", "Which one he named.", Required: false, Choices: ["powershell", "pwsh", "cmd", "terminal"]),
            ], Risk.Change,
            (a, _) => Task.FromResult(OpenTerminal(a.Text("folder") ?? "", a.Text("shell"))), QuickAction: true));

        r.Add(new ToolSpec("front_window", "Say which app and window are in front (focused) right now: \"what am I focused on\", \"what app am I using\".",
            [], Risk.Read, (_, _) =>
            {
                var front = _pc!.Desktop.Foreground();
                if (front is null || front.Title == "JARVIS") return Task.FromResult(ToolResult.Done("Nothing is in front: the desktop has the focus.", "Nothing. The desktop has the focus."));
                var title = front.Title.Length > 80 ? front.Title[..80] + "…" : front.Title;
                return Task.FromResult(ToolResult.Done($"{front.App} is in front: \"{title}\" on monitor {front.Monitor}.", $"You're in {front.App}: {title}."));
            }, QuickAction: true));

        r.Add(new ToolSpec("write_code",
            "Write code for Salem (a script, program, function, web page) with JARVIS's own model, save it as a new file and open it in VS Code. " +
            "In the folder he names, else the project open in VS Code, else Documents\\JARVIS Code. Never overwrites a file.",
            [
                new ToolParam("request", "string", "What to write, in his words (everything he said about it)."),
                new ToolParam("folder", "string", "A folder he named (\"desktop\", \"my homework folder\"), if any.", Required: false),
                new ToolParam("name", "string", "A file name he gave, if any.", Required: false),
                new ToolParam("language", "string", "The language he named, if any.", Required: false),
            ], Risk.Change, async (a, ct) => await WriteCodeAsync(a.Text("request") ?? "", a.Text("folder"), a.Text("name"), a.Text("language"), ct).ConfigureAwait(false),
            QuickAction: true));
    }

    // ------------------------------------------------------------ the box

    private DateTime _boxChangedAt = DateTime.MinValue;

    private void SetBox(Action<CodeBox> change)
    {
        lock (_boxLock)
        {
            change(_box);
            _box.Version++;
            _boxChangedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// An answer to the box's question, said out loud: "fix them yourself", "send them to Codex", "apply it", "no".
    /// Only while the box is asking (within ten minutes); otherwise these words mean what they usually do.
    /// </summary>
    private (string Tool, JsonObject Args)? BoxReply(string said)
    {
        string kind;
        lock (_boxLock) kind = DateTime.UtcNow - _boxChangedAt < TimeSpan.FromMinutes(10) ? _box.Kind : "";
        if (kind is not ("issues" or "proposal" or "result")) return null;
        var t = said.ToLowerInvariant().Trim().TrimEnd('.', '!', '?');
        if (t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 10) return null;
        var yes = System.Text.RegularExpressions.Regex.IsMatch(t, @"^(?:yes|yeah|yep|ok|okay|sure|go ahead|do it|please do|yes please|go for it)(?: please)?$");
        if (kind == "proposal")
        {
            if (yes || System.Text.RegularExpressions.Regex.IsMatch(t, @"^(?:(?:yes|ok|okay)[, ]+)?(?:apply|approve|accept)(?: it| that| the (?:fix|change|changes))?(?: please)?$|^looks good$"))
                return ("apply_fix", []);
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^(?:no|nope|cancel|don'?t|throw it away|never ?mind|forget it)(?: it| that)?$"))
                return ("apply_fix", new JsonObject { ["cancel"] = "true" });
        }
        if (CodingPrompts.FixerIn(t) is { } who && (kind != "result" || who != Fixer.Self))
            return ("fix_myself", new JsonObject { ["how"] = who switch { Fixer.Claude => "claude", Fixer.Codex => "codex", _ => "self" } });
        if (kind == "issues" && yes) return ("fix_myself", new JsonObject { ["how"] = "self" });
        return null;
    }

    private void BoxLine(string line)
    {
        lock (_boxLock)
        {
            _box.Lines.Add(line.Length > 400 ? line[..400] + "…" : line);
            if (_box.Lines.Count > 400) _box.Lines.RemoveRange(0, _box.Lines.Count - 400);
            _box.Version++;
        }
    }

    private JsonObject BoxState()
    {
        lock (_boxLock)
            return new JsonObject
            {
                ["version"] = _box.Version,
                ["kind"] = _box.Kind,
                ["title"] = _box.Title,
                ["text"] = _box.Text,
                ["busy"] = _box.Busy,
                ["actions"] = new JsonArray(_box.Actions.Select(x => (JsonNode)x).ToArray()),
                ["lines"] = new JsonArray(_box.Lines.Select(x => (JsonNode)x).ToArray()),
                ["issues"] = new JsonArray(_box.Issues.Select(i => (JsonNode)new JsonObject
                {
                    ["kind"] = i.Kind, ["summary"] = i.Summary, ["seen"] = i.Seen, ["heard"] = i.Heard, ["evidence"] = i.Evidence,
                }).ToArray()),
                ["claude"] = FindAgent(Fixer.Claude) is not null,
                ["codex"] = FindAgent(Fixer.Codex) is not null,
            };
    }

    /// <summary>The box opens in its own small window (not the mini HUD, not the full HUD).</summary>
    private void OpenBox() => _ = OnUi(() =>
    {
        if (_hudServer is null) return false;
        _boxWindow ??= new Hud.HudWindow(Path.Combine(_paths.Data, "box-profile"), _log.Write);
        var problem = _boxWindow.Open(_hudServer.Address.Replace("/?k=", "/box.html?k=", StringComparison.Ordinal), 1000, 780);
        if (problem is not null) _log.Write($"Code box: {problem}");
        return problem is null;
    });

    /// <summary>The box's buttons: the same as saying it.</summary>
    private async Task<(int, JsonNode)> BoxActionAsync(JsonObject body)
    {
        var action = body["action"]?.GetValue<string>() ?? "";
        if (body["picked"] is JsonArray picked && action is "self" or "claude" or "codex")
        {
            List<SelfIssue> chosen;
            lock (_boxLock)
                chosen = picked.Select(n => n?.GetValue<int>() ?? -1).Where(i => i >= 0 && i < _box.Issues.Count).Select(i => _box.Issues[i]).Where(i => i.Kind != "setup").ToList();
            if (chosen.Count == 0) return (400, new JsonObject { ["ok"] = false, ["message"] = "Tick at least one problem first." });
            _fixIssues = chosen;
        }
        var result = action switch
        {
            "self" => StartFix(Fixer.Self),
            "claude" => StartFix(Fixer.Claude),
            "codex" => StartFix(Fixer.Codex),
            "apply" => ApplyProposal(),
            "cancel" => CancelProposal(),
            "stop" => StopBoxWork(),
            "restart" => await _pc!.Registry.InvokeAsync("update_jarvis", [], CancellationToken.None).ConfigureAwait(false),
            "close" => CloseBox(),
            _ => ToolResult.Fail("Unknown action."),
        };
        _log.Write($"Code box: {action} → {(result.Ok ? "OK" : "FAILED")}: {result.Message}");
        return (result.Ok ? 200 : 400, new JsonObject { ["ok"] = result.Ok, ["message"] = result.Say ?? result.Message });
    }

    private ToolResult CloseBox()
    {
        _boxWork?.Cancel();
        SetBox(b => { b.Kind = ""; b.Busy = false; b.Actions = []; });
        _ = OnUi(() => { _boxWindow?.Close("closed"); return true; });
        return ToolResult.Done("Closed the box.", "Closed.");
    }

    private ToolResult StopBoxWork()
    {
        if (_boxWork is null) return ToolResult.Done("Nothing was running.", "Nothing was running.");
        _boxWork.Cancel();
        return ToolResult.Done("Stopped.", "Stopped.");
    }

    // ------------------------------------------------------------ fix yourself

    private async Task<ToolResult> CheckMyselfAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        foreach (var day in new[] { DateTime.Today.AddDays(-1), DateTime.Today })
        {
            var file = _log.FileFor(day);
            if (!File.Exists(file)) continue;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line) lines.Add(line.Replace("\0", ""));
            }
            catch (IOException)
            {
            }
        }
        var issues = SelfCheck.Find(lines).Where(i => i.Summary.Length > 0 && i.Kind != "setup").ToList();
        // the health check's own findings (setup: the mic, Ollama, the extension), each with its fix
        foreach (var check in (await RunHealthChecksAsync(ct).ConfigureAwait(false)).Where(c => c.Status != CheckStatus.Ok))
            issues.Add(new SelfIssue("setup", $"{check.Name}: {check.Detail}{(check.Fix is { Length: > 0 } fix ? $" (fix: {fix})" : "")}", 1, DateTime.Now.ToString("HH:mm:ss"), null, null, "health check"));
        _log.Write($"Self check: {issues.Count} problem(s): {string.Join(" | ", issues.Select(i => i.Summary))}");
        if (issues.Count == 0)
            return ToolResult.Done("I went through today's and yesterday's logs and my health check: nothing is broken.", "I checked my logs and my health. Nothing's broken.");

        _fixIssues = issues.Where(i => i.Kind != "setup").ToList();
        var canFix = HasSource && _fixIssues.Count > 0;
        SetBox(b =>
        {
            b.Kind = "issues";
            b.Title = issues.Count == 1 ? "I found 1 problem in myself" : $"I found {issues.Count} problems in myself";
            b.Text = !HasSource ? "This copy has no source code (it's the portable one), so I can only show them."
                : _fixIssues.Count == 0 ? "These are about the PC's setup, not my code: each has its fix next to it."
                : "Do you want me to fix these myself (you see the change first), or send them to Claude or Codex?";
            b.Issues = issues;
            b.Edits = [];
            b.Lines = [];
            b.Busy = false;
            b.Actions = canFix ? ["self", "claude", "codex", "close"] : ["close"];
        });
        OpenBox();
        var say = canFix
            ? $"I found {issues.Count} {(issues.Count == 1 ? "problem" : "problems")} in my logs. They're in the box. Should I fix them myself, or send them to Claude or Codex?"
            : $"I found {issues.Count} {(issues.Count == 1 ? "problem" : "problems")}. They're in the box.";
        return ToolResult.Done($"{say} {string.Join(" | ", issues.Select(i => i.Summary))}", say);
    }

    private ToolResult StartFix(Fixer fixer)
    {
        if (!HasSource) return ToolResult.Fail("This copy has no source code (it's the portable one), so there's nothing for me to fix here.");
        var issues = _fixIssues;
        if (issues.Count == 0) return ToolResult.Fail("I haven't found anything to fix yet. Say \"fix yourself\" and I'll look through my logs first.");
        lock (_boxLock)
            if (_box.Busy) return ToolResult.Fail("I'm still working on the last one. Say stop, or wait for it.");
        _boxWork?.Cancel();
        var work = _boxWork = new CancellationTokenSource();
        if (fixer == Fixer.Self)
        {
            SetBox(b => { b.Kind = "thinking"; b.Title = "Working out a fix"; b.Text = "My own model is reading the code around these problems."; b.Lines = []; b.Busy = true; b.Actions = ["stop"]; });
            OpenBox();
            _ = Task.Run(() => ProposeFixAsync(issues, work.Token));
            return ToolResult.Done("Working out a fix myself; it shows in the box before anything changes.", "On it. I'll show you the change before I touch anything.");
        }
        if (FindAgent(fixer) is not { } exe)
        {
            var name = AgentCli.Display(fixer);
            return ToolResult.Fail($"{name} isn't installed on this PC: I couldn't find the {(fixer == Fixer.Claude ? "claude" : "codex")} command. " +
                                   $"Install it, sign in once in a terminal, then ask again.");
        }
        SetBox(b => { b.Kind = "working"; b.Title = $"{AgentCli.Display(fixer)} is fixing {issues.Count} {(issues.Count == 1 ? "problem" : "problems")}"; b.Text = "Its output shows here as it works."; b.Lines = []; b.Busy = true; b.Actions = ["stop"]; });
        OpenBox();
        _ = Task.Run(() => RunAgentAsync(fixer, exe, issues, work.Token));
        return ToolResult.Done($"Sent {issues.Count} problem(s) to {AgentCli.Display(fixer)}.", $"Sending them to {AgentCli.Display(fixer)}. You can watch in the box.");
    }

    /// <summary>The claude or codex command: on PATH, or where its installer puts it.</summary>
    private static string? FindAgent(Fixer fixer)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat([
                Path.Combine(home, ".local", "bin"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
                Path.Combine(home, ".bun", "bin"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", fixer == Fixer.Claude ? "claude" : "codex"),
            ]);
        foreach (var folder in folders)
            foreach (var name in AgentCli.Names(fixer))
            {
                try
                {
                    var path = Path.Combine(folder.Trim('"'), name);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException)
                {
                }
            }
        return null;
    }

    private async Task RunAgentAsync(Fixer fixer, string exe, IReadOnlyList<SelfIssue> issues, CancellationToken ct)
    {
        var name = AgentCli.Display(fixer);
        var args = AgentCli.Arguments(fixer);
        var info = new ProcessStartInfo
        {
            WorkingDirectory = _paths.Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            info.Arguments = AgentCli.CmdLine(exe, args);
        }
        else
        {
            info.FileName = exe;
            foreach (var a in args) info.ArgumentList.Add(a);
        }
        _log.Write($"Self fix: {name} started on {issues.Count} problem(s) ({exe}).");
        var output = new List<string>();
        int exit;
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("it didn't start");
            await process.StandardInput.WriteAsync(CodingPrompts.AgentTask(issues, DateTime.Today)).ConfigureAwait(false);
            process.StandardInput.Close();
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                {
                    lock (output) output.Add(line);
                    BoxLine(line);
                }
            }
            var pumps = Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(30));
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                SetBox(b => { b.Kind = "result"; b.Title = ct.IsCancellationRequested ? $"Stopped {name}" : $"{name} took over half an hour, so I stopped it"; b.Busy = false; b.Actions = ["close"]; });
                _log.Write($"Self fix: {name} stopped ({(ct.IsCancellationRequested ? "asked" : "30 minutes")}).");
                return;
            }
            await pumps.ConfigureAwait(false);
            exit = process.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            SetBox(b => { b.Kind = "result"; b.Title = $"{name} didn't start"; b.Text = ex.Message; b.Busy = false; b.Actions = ["close"]; });
            _log.Write($"Self fix: {name} didn't start: {ex.Message}");
            return;
        }

        var changed = await ChangedFilesAsync(ct).ConfigureAwait(false);
        string[] tail;
        lock (output) tail = output.TakeLast(12).ToArray();
        if (exit != 0 && changed.Count == 0)
        {
            SetBox(b => { b.Kind = "result"; b.Title = $"{name} stopped with an error (exit {exit})"; b.Text = "Nothing was changed. If it asked you to sign in, run it once in a terminal first."; b.Busy = false; b.Actions = ["close"]; });
            await OnUi(() => { SpeakAside($"{name} stopped with an error and changed nothing. It's in the box.", chime: false); return true; }).ConfigureAwait(false);
            return;
        }
        BoxLine("");
        BoxLine($"— {name} finished. Checking its change myself: build and tests (Debug) —");
        var (ok, summary) = await VerifyAsync(ct).ConfigureAwait(false);
        var files = changed.Count == 0 ? "no files" : string.Join(", ", changed.Take(8)) + (changed.Count > 8 ? $" and {changed.Count - 8} more" : "");
        SetBox(b =>
        {
            b.Kind = "result";
            b.Title = ok ? $"{name} fixed it: build and tests pass" : $"{name} finished, but my check failed";
            b.Text = $"Changed: {files}. {summary}" + (ok ? " Restart me to use it (nothing is committed)." : " Its change is still there for you to look at (git diff).") +
                     (tail.Length > 0 ? "\n\n" + name + " said:\n" + string.Join("\n", tail) : "");
            b.Busy = false;
            b.Actions = ok ? ["restart", "close"] : ["close"];
        });
        _log.Write($"Self fix: {name} done (exit {exit}); changed {files}; {summary}");
        var line = ok ? $"{name} fixed it, and my build and tests pass. Say update yourself to restart with it." : $"{name} finished, but my build or tests failed. It's in the box.";
        await OnUi(() => { SpeakAside(line, chime: true); return true; }).ConfigureAwait(false);
    }

    /// <summary>The files changed in the Jarvis folder (git status), or none when it isn't a Git copy.</summary>
    private async Task<List<string>> ChangedFilesAsync(CancellationToken ct)
    {
        if (!IsGitCheckout) return [];
        var status = await GitAsync("status --porcelain", 20, ct).ConfigureAwait(false);
        return status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Length > 3 ? l[3..].Trim() : l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("logs/", StringComparison.Ordinal) && !l.StartsWith("data/", StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// Builds JARVIS in Debug (the running JARVIS.exe is the Release build, so it isn't locked) and runs the tests.
    /// The output goes into the box as it comes.
    /// </summary>
    private async Task<(bool Ok, string Summary)> VerifyAsync(CancellationToken ct)
    {
        var build = await RunDotnetAsync(["build", "Jarvis.slnx", "-c", "Debug", "-nologo"], TimeSpan.FromMinutes(8), ct).ConfigureAwait(false);
        if (build.Exit != 0)
        {
            var errors = build.Lines.Where(l => l.Contains("error ", StringComparison.Ordinal) || l.Contains("warning ", StringComparison.Ordinal)).Distinct().Take(6).ToList();
            return (false, "The build failed" + (errors.Count > 0 ? ": " + string.Join(" | ", errors) : "."));
        }
        var tests = await RunDotnetAsync(["run", "--project", "tests/Jarvis.Tests", "-c", "Debug", "--no-build"], TimeSpan.FromMinutes(8), ct).ConfigureAwait(false);
        var count = tests.Lines.LastOrDefault(l => l.Contains(" passed,", StringComparison.Ordinal)) ?? "";
        var failed = tests.Lines.Where(l => l.StartsWith("FAIL", StringComparison.Ordinal)).Take(5).ToList();
        return tests.Exit == 0
            ? (true, $"Build ok. Tests: {(count.Length > 0 ? count.Trim() : "passed")}.")
            : (false, $"The tests failed{(count.Length > 0 ? $" ({count.Trim()})" : "")}{(failed.Count > 0 ? ": " + string.Join(" | ", failed) : ".")}");
    }

    private async Task<(int Exit, List<string> Lines)> RunDotnetAsync(IEnumerable<string> args, TimeSpan limit, CancellationToken ct)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = _paths.Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        var lines = new List<string>();
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("dotnet didn't start");
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                {
                    lock (lines) lines.Add(line);
                    BoxLine(line);
                }
            }
            var pumps = Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
            using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cap.CancelAfter(limit);
            try
            {
                await process.WaitForExitAsync(cap.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return (-1, lines);
            }
            await pumps.ConfigureAwait(false);
            return (process.ExitCode, lines);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            lines.Add($"dotnet: {ex.Message} (is the .NET 10 SDK installed?)");
            return (-1, lines);
        }
    }

    // ------------------------------------------------------------ fixing himself, with his own model

    private async Task ProposeFixAsync(IReadOnlyList<SelfIssue> issues, CancellationToken ct)
    {
        try
        {
            var snippets = SourceSnippets(issues);
            if (snippets.Count == 0)
            {
                SetBox(b => { b.Kind = "result"; b.Title = "I couldn't find the code behind these"; b.Text = "Claude or Codex can search the whole project for them."; b.Busy = false; b.Actions = ["claude", "codex", "close"]; });
                return;
            }
            BoxLine($"Reading {snippets.Count} piece(s) of code: {string.Join(", ", snippets.Select(s => s.File).Distinct())}");
            var ask = new List<ChatMessage> { new("system", CodingPrompts.FixSystem), new("user", CodingPrompts.LocalFix(issues, snippets)) };
            var answer = await _chat.AskAsync(ask, JsonValue.Create("10m")!, 6000, ct, tools: null, think: true).ConfigureAwait(false);
            var edits = answer.Ok ? CodeEdits.Parse(answer.Text) : [];
            if (edits.Count == 0 && answer.Ok && !answer.Text.Contains("WHY:", StringComparison.Ordinal))
            {
                answer = await _chat.AskAsync(ask, JsonValue.Create("10m")!, 3000, ct, tools: null, think: false).ConfigureAwait(false);
                edits = answer.Ok ? CodeEdits.Parse(answer.Text) : [];
            }
            var why = answer.Ok && System.Text.RegularExpressions.Regex.Match(answer.Text, @"(?m)^\s*WHY:\s*(.+)$") is { Success: true } w ? w.Groups[1].Value.Trim() : null;
            // Only changes inside JARVIS's source whose text really is in the file, exactly once.
            var good = new List<CodeEdit>();
            var problems = new List<string>();
            foreach (var edit in edits)
            {
                if (!CodeEdits.Allowed(edit.File)) { problems.Add($"{edit.File} isn't a file I may change"); continue; }
                var path = Path.Combine(_paths.Root, edit.File.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) { problems.Add($"{edit.File} doesn't exist"); continue; }
                var current = good.Where(g => g.File == edit.File).Aggregate(File.ReadAllText(path), (text, g) => CodeEdits.Apply(text, g).Result ?? text);
                var (_, problem) = CodeEdits.Apply(current, edit);
                if (problem is not null) problems.Add(problem);
                else good.Add(edit);
            }
            _log.Write($"Self fix (my model): {good.Count} usable change(s) of {edits.Count}{(problems.Count > 0 ? "; " + string.Join("; ", problems) : "")}.");
            if (good.Count == 0)
            {
                SetBox(b =>
                {
                    b.Kind = "result"; b.Title = "I couldn't work out a safe fix myself";
                    b.Text = (why ?? (answer.Ok ? "My model's answer had no change I could apply." : $"My model didn't answer ({answer.Error}).")) +
                             (problems.Count > 0 ? " (" + string.Join("; ", problems.Take(3)) + ")" : "") + " Claude or Codex can take it.";
                    b.Busy = false; b.Actions = ["claude", "codex", "close"];
                });
                await OnUi(() => { SpeakAside("I couldn't work out a safe fix myself. Want me to send it to Claude or Codex?", chime: false); return true; }).ConfigureAwait(false);
                return;
            }
            SetBox(b =>
            {
                b.Kind = "proposal";
                b.Title = good.Count == 1 ? "Here's the change I'd make" : $"Here are the {good.Count} changes I'd make";
                b.Text = (why ?? "") + " Nothing is changed until you apply it; then I build and test it, and undo it if anything fails.";
                b.Edits = good;
                b.Lines = good.SelectMany(e => CodeEdits.Preview(e).Append("")).ToList();
                b.Busy = false;
                b.Actions = ["apply", "cancel", "claude", "codex"];
            });
            await OnUi(() => { SpeakAside("I have a fix ready. It's in the box. Say apply it, or click Apply.", chime: true); return true; }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            SetBox(b => { b.Kind = "result"; b.Title = "Stopped"; b.Busy = false; b.Actions = ["close"]; });
        }
    }

    /// <summary>
    /// The code most likely behind each problem: where its tool is defined, and where its message is written. A few
    /// pieces of about 60 lines, so they fit the model.
    /// </summary>
    private List<(string File, string Code)> SourceSnippets(IReadOnlyList<SelfIssue> issues)
    {
        var files = Directory.EnumerateFiles(Path.Combine(_paths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path: f, Lines: File.ReadAllLines(f))).ToList();
        var result = new List<(string File, string Code)>();
        var seen = new HashSet<string>();
        var total = 0;
        void Take((string Path, string[] Lines) file, int at, int before, int after)
        {
            var start = Math.Max(0, at - before);
            var end = Math.Min(file.Lines.Length, at + after);
            var key = $"{file.Path}:{start / 40}";
            if (!seen.Add(key) || result.Count >= 5 || total > 16000) return;
            var code = string.Join("\n", file.Lines[start..end]);
            total += code.Length;
            result.Add((Path.GetRelativePath(_paths.Root, file.Path).Replace('\\', '/'), code));
        }
        foreach (var issue in issues.Take(4))
        {
            if (issue.Tool is { Length: > 0 } tool)
                foreach (var f in files)
                    for (var i = 0; i < f.Lines.Length; i++)
                        if (f.Lines[i].Contains($"ToolSpec(\"{tool}\"", StringComparison.Ordinal)) Take(f, i, 3, 45);
            // the failure message's own words, written in the code as a string
            var message = issue.Evidence.Contains("FAILED: ", StringComparison.Ordinal) ? issue.Evidence[(issue.Evidence.IndexOf("FAILED: ", StringComparison.Ordinal) + 8)..] : issue.Summary;
            foreach (var chunk in System.Text.RegularExpressions.Regex.Split(message, "\"[^\"]*\"|\\d+|[(){}]").Select(c => c.Trim(' ', '.', ',')).Where(c => c.Length >= 14).Take(2))
                foreach (var f in files)
                    for (var i = 0; i < f.Lines.Length; i++)
                        if (f.Lines[i].Contains(chunk, StringComparison.Ordinal)) { Take(f, i, 25, 25); break; }
        }
        return result;
    }

    private ToolResult ApplyProposal()
    {
        List<CodeEdit> edits;
        lock (_boxLock)
        {
            if (_box.Kind != "proposal" || _box.Edits.Count == 0) return ToolResult.Fail("There's no fix waiting to be applied. Say \"fix yourself\" first.");
            if (_box.Busy) return ToolResult.Fail("I'm already on it.");
            edits = [.. _box.Edits];
        }
        _boxWork?.Cancel();
        var work = _boxWork = new CancellationTokenSource();
        SetBox(b => { b.Kind = "working"; b.Title = "Applying the fix, then building and testing"; b.Text = "If anything fails, I put the code back."; b.Lines = []; b.Busy = true; b.Actions = []; });
        _ = Task.Run(async () =>
        {
            var originals = new Dictionary<string, string>();
            try
            {
                foreach (var edit in edits)
                {
                    var path = Path.Combine(_paths.Root, edit.File.Replace('/', Path.DirectorySeparatorChar));
                    var text = File.ReadAllText(path);
                    originals.TryAdd(path, text);
                    var (changed, problem) = CodeEdits.Apply(text, edit);
                    if (changed is null) throw new InvalidOperationException(problem);
                    File.WriteAllText(path, changed);
                    BoxLine($"Changed {edit.File}.");
                }
                var (ok, summary) = await VerifyAsync(work.Token).ConfigureAwait(false);
                if (!ok)
                {
                    foreach (var (path, text) in originals) File.WriteAllText(path, text);
                    SetBox(b => { b.Kind = "result"; b.Title = "My fix didn't pass, so I undid it"; b.Text = summary + " The code is back as it was. Claude or Codex can try."; b.Busy = false; b.Actions = ["claude", "codex", "close"]; });
                    _log.Write($"Self fix (my model): undone, {summary}");
                    await OnUi(() => { SpeakAside("My fix didn't pass the build and tests, so I put the code back. Want me to send it to Claude or Codex?", chime: false); return true; }).ConfigureAwait(false);
                    return;
                }
                SetBox(b => { b.Kind = "result"; b.Title = "Fixed: build and tests pass"; b.Text = summary + " Restart me to use it (nothing is committed)."; b.Busy = false; b.Actions = ["restart", "close"]; });
                _log.Write($"Self fix (my model): applied {edits.Count} change(s); {summary}");
                await OnUi(() => { SpeakAside("Fixed, and my build and tests pass. Say update yourself to restart with it.", chime: true); return true; }).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
            {
                foreach (var (path, text) in originals) { try { File.WriteAllText(path, text); } catch (IOException) { } }
                SetBox(b => { b.Kind = "result"; b.Title = "I couldn't apply it, so nothing changed"; b.Text = ex.Message; b.Busy = false; b.Actions = ["close"]; });
                _log.Write($"Self fix (my model): not applied: {ex.Message}");
            }
        });
        return ToolResult.Done("Applying the fix; I'll build and test it.", "Applying it now. I'll build and test it, and undo it if anything fails.");
    }

    private ToolResult CancelProposal()
    {
        lock (_boxLock)
            if (_box.Kind != "proposal") return ToolResult.Done("There was no fix waiting.", "There wasn't one waiting.");
        SetBox(b => { b.Kind = "result"; b.Title = "Thrown away: nothing changed"; b.Text = ""; b.Edits = []; b.Lines = []; b.Actions = ["claude", "codex", "close"]; });
        return ToolResult.Done("Threw the fix away; nothing changed.", "Okay, nothing changed.");
    }

    // ------------------------------------------------------------ writing code for Salem

    private async Task<ToolResult> WriteCodeAsync(string request, string? folder, string? name, string? language, CancellationToken ct)
    {
        if (request.Trim().Length < 6) return ToolResult.Fail("What should the code do?");
        language ??= CodeFiles.LanguageIn(request);
        var ask = new List<ChatMessage> { new("system", CodingPrompts.WriteSystem), new("user", CodingPrompts.WriteCode(request, language)) };
        var answer = await _chat.AskAsync(ask, JsonValue.Create("10m")!, 6000, ct, tools: null, think: true).ConfigureAwait(false);
        var code = answer.Ok ? CodeFiles.Extract(answer.Text, language) : null;
        if (code is null)
        {
            answer = await _chat.AskAsync(ask, JsonValue.Create("10m")!, 4000, ct, tools: null, think: false).ConfigureAwait(false);
            code = answer.Ok ? CodeFiles.Extract(answer.Text, language) : null;
        }
        if (code is null) return ToolResult.Fail(answer.Ok ? "My model didn't give me code I could save. Say it once more, a bit more exactly." : $"My model didn't answer ({answer.Error}).");

        var target = CodeFolder(folder ?? CodeFiles.FolderIn(request));
        Directory.CreateDirectory(target);
        var file = CodeFiles.Unique(CodeFiles.SafeName(name ?? code.FileName, code.Language), n => File.Exists(Path.Combine(target, n)));
        var path = Path.Combine(target, file);
        await File.WriteAllTextAsync(path, code.Code, ct).ConfigureAwait(false);
        var opened = OpenInEditor(path);
        _log.Write($"Wrote code: {path} ({code.Language}, {code.Code.Split('\n').Length} lines), opened in {opened}.");
        var where = Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar));
        var say = $"I wrote {file} in {where} and opened it in {opened}.{(code.Summary is { Length: > 0 } s ? " " + s : "")}";
        return ToolResult.Done($"{say} Path: {path}", say);
    }

    /// <summary>
    /// Where new code goes: the folder he named (Desktop, Documents, Downloads, or a folder by that name on the Desktop,
    /// in Documents or in source\repos), else the folder open in VS Code, else Documents\JARVIS Code.
    /// </summary>
    private string CodeFolder(string? named)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var fallback = Path.Combine(documents, "JARVIS Code");
        if (named is { Length: > 0 } n)
        {
            var key = n.Trim().ToLowerInvariant();
            if (key is "desktop") return desktop;
            if (key is "documents" or "my documents") return documents;
            if (key is "downloads") return Path.Combine(home, "Downloads");
            foreach (var root in new[] { desktop, documents, Path.Combine(home, "source", "repos"), home })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    var match = Directory.EnumerateDirectories(root).FirstOrDefault(d =>
                        string.Equals(Path.GetFileName(d), n.Trim(), StringComparison.OrdinalIgnoreCase)
                        || Jarvis.Core.Desktop.AppNames.Normalize(Path.GetFileName(d)) == Jarvis.Core.Desktop.AppNames.Normalize(n));
                    if (match is not null) return match;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            return Path.Combine(fallback, CodeFiles.SafeName(n, "text").Replace(".txt", "", StringComparison.Ordinal));
        }
        return VsCodeFolder() ?? fallback;
    }

    /// <summary>The folder open in VS Code right now (its last active window), when VS Code is running.</summary>
    private string? VsCodeFolder()
    {
        if (!_pc!.Desktop.Windows().Any(w => w.Title.EndsWith("Visual Studio Code", StringComparison.Ordinal))) return null;
        try
        {
            var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Code", "User", "globalStorage", "storage.json");
            if (!File.Exists(storage)) return null;
            var json = JsonNode.Parse(File.ReadAllText(storage));
            var uri = json?["windowsState"]?["lastActiveWindow"]?["folder"]?.GetValue<string>();
            if (uri is null || !Uri.TryCreate(uri, UriKind.Absolute, out var u) || !u.IsFile) return null;
            return Directory.Exists(u.LocalPath) ? u.LocalPath : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// "Open the Minecraft directory in VS Code": the folder, found by name, opened as VS Code's folder (not just a new
    /// empty window). With VS Code's command (bin\code.cmd) and -r it takes over a window that has no folder open yet.
    /// </summary>
    private ToolResult OpenFolderInVsCode(string spoken)
    {
        var name = spoken.Trim().Trim('"');
        if (name.Length == 0) return ToolResult.Fail("Which folder should I open in VS Code?");
        var folder = Directory.Exists(name) ? Path.GetFullPath(name) : FindProjectFolder(name);
        if (folder is null)
            return ToolResult.Fail($"I couldn't find a folder called \"{name}\" on your Desktop, in Documents, source\\repos, your home folder or AppData. Say its full path, or where it is.");
        var programs = new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
        var cli = programs.Select(p => Path.Combine(p, p.EndsWith("Local", StringComparison.OrdinalIgnoreCase) ? "Programs" : "", "Microsoft VS Code", "bin", "code.cmd")).FirstOrDefault(File.Exists);
        var exe = programs.Select(p => Path.Combine(p, p.EndsWith("Local", StringComparison.OrdinalIgnoreCase) ? "Programs" : "", "Microsoft VS Code", "Code.exe")).FirstOrDefault(File.Exists);
        // a VS Code window with nothing open ("Welcome") gets the folder; one with a project keeps it and a new window opens
        var empty = _pc!.Desktop.Windows().Any(w => w.Title.EndsWith("Visual Studio Code", StringComparison.Ordinal)
                                                  && (w.Title.StartsWith("Welcome", StringComparison.Ordinal) || w.Title == "Visual Studio Code"));
        try
        {
            ProcessStartInfo info;
            if (cli is not null)
            {
                info = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    Arguments = AgentCli.CmdLine(cli, empty ? ["-r", folder] : [folder]),
                };
            }
            else if (exe is not null)
            {
                info = new ProcessStartInfo(exe) { UseShellExecute = false };
                info.ArgumentList.Add(folder);
            }
            else return ToolResult.Fail("VS Code isn't installed where I can find it (Microsoft VS Code in your user or Program Files folder).");
            Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return ToolResult.Fail($"VS Code didn't start: {ex.Message}");
        }
        _pc.NoteApp("Visual Studio Code");
        _log.Write($"Opened {folder} in VS Code ({(cli is not null ? "code.cmd" + (empty ? " -r" : "") : "Code.exe")}).");
        var shown = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        return ToolResult.Done($"Opened {folder} in VS Code.", $"Opened the {shown} folder in VS Code.");
    }

    /// <summary>"Open the Jarvis directory in PowerShell": a new PowerShell (or Terminal, Command Prompt) window in that folder.</summary>
    private ToolResult OpenTerminal(string spoken, string? shell)
    {
        var name = spoken.Trim().Trim('"');
        var kind = Terminals.Kind(shell);
        if (name.Length == 0) return ToolResult.Fail($"Which folder should I open {Terminals.Name(kind)} in?");
        var folder = Directory.Exists(name) ? Path.GetFullPath(name) : FindProjectFolder(name);
        if (folder is null)
            return ToolResult.Fail($"I couldn't find a folder called \"{name}\" on your Desktop, in Documents, source\\repos, your home folder or AppData. Say its full path, or where it is.");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var hasWt = File.Exists(Path.Combine(local, "Microsoft", "WindowsApps", "wt.exe"));
        var hasPwsh = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"));
        var (file, arguments, used) = Terminals.Launch(kind, folder, hasWt, hasPwsh);
        try
        {
            // shell-execute: wt.exe is an app alias, and a console program gets a window of its own
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, WorkingDirectory = folder });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return ToolResult.Fail($"{Terminals.Name(used)} didn't start: {ex.Message}");
        }
        _log.Write($"Opened {Terminals.Name(used)} in {folder} ({file} {arguments}).");
        var shown = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        var note = used != kind ? $" ({Terminals.Name(kind)} isn't installed)" : "";
        return ToolResult.Done($"Opened {Terminals.Name(used)} in {folder}{note}.", $"Opened {Terminals.Name(used)} in the {shown} folder{note}.");
    }

    /// <summary>A folder by its spoken name: the Jarvis folder, or one on the Desktop, in Documents, source\repos, home, or AppData (one level down too).</summary>
    private string? FindProjectFolder(string name)
    {
        if (CodeFolders.Key(name) == "jarvis") return _paths.Root;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(home, "source", "repos"),
            home,
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        IEnumerable<string> Children(string root)
        {
            try { return Directory.Exists(root) ? Directory.EnumerateDirectories(root).ToList() : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }
        var top = roots.SelectMany(Children).ToList();
        return CodeFolders.Best(top, name)
               ?? CodeFolders.Best(roots.Take(3).SelectMany(Children).SelectMany(Children), name); // Desktop\School\Minecraft
    }

    /// <summary>Opens a file in VS Code, else Notepad. Never "runs" it: a .bat or .py opened the normal way would run.</summary>
    private static string OpenInEditor(string path)
    {
        var code = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
        }.FirstOrDefault(File.Exists);
        try
        {
            var info = new ProcessStartInfo(code ?? "notepad.exe") { UseShellExecute = false };
            info.ArgumentList.Add(path);
            Process.Start(info);
            return code is null ? "Notepad" : "VS Code";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "nothing (open it yourself)";
        }
    }
}
