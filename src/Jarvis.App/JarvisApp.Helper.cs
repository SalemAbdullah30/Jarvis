using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.App.Speech;
using Jarvis.App.Tools;
using Jarvis.Core.Chat;
using Jarvis.Core.Gaming;
using Jarvis.Core.Hud;
using Jarvis.Core.Input;
using Jarvis.Core.Modes;
using Jarvis.Core.Speech;
using Jarvis.Core.Screen;
using Jarvis.Core.Tools;
using Microsoft.Win32;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// The daily-helper upgrades: follow-ups on lists, answer modes (detailed / quiet / mute, quiet in
/// calls), several commands in one sentence, long-term memory, PC info, game routines, the voice
/// check and "your voice only".
/// </summary>
internal sealed partial class JarvisApp
{
    private enum ListenSource { Key, Wake, Conversation }

    private static readonly UIntPtr CaptureTimer = 5;
    private readonly ResultMemory _results = new();
    private ReplyModes _modes = new();

    /// <summary>His character for the lines said without the model (see Personality).</summary>
    private readonly Personality _personality = new();

    /// <summary>A line with character, or the plain one while gaming, muted or in a call.</summary>
    private string Say(Moment moment, string plain = "")
    {
        _personality.Level = _mode == PerformanceMode.Gaming || _modes.Muted || _modes.EffectivelyQuiet ? 0 : _modes.Sass;
        return _personality.Line(moment, DateTime.Now, plain);
    }
    private LongTermMemory? _memory;
    private SpeakerCheck? _speaker;
    private ListenSource _nextSource = ListenSource.Key;
    private ListenSource _turnSource = ListenSource.Key;
    private volatile string? _stepLine;
    private volatile bool _wakeChecking;
    private TaskCompletionSource<byte[]>? _capture;
    private TaskCompletionSource<double?>? _wakeTest;
    private string? _gameRoutineFor;
    private int? _volumeBeforeGame;
    private readonly List<string> _closedForGame = [];

    private string ModesFile => Path.Combine(_paths.Data, "modes.json");
    private readonly Queue<string[]> _recentTools = new();

    /// <summary>Tools used in the last two turns, so "minimize it" keeps the tool it needs.</summary>
    private IEnumerable<string> RecentTools()
    {
        lock (_recentTools) return _recentTools.SelectMany(t => t).Distinct().ToList();
    }

    /// <summary>When the last thing done was a small-bubble command (moved, placed, sized, found): short follow-ups mean him for a while.</summary>
    private DateTime _islandAt = DateTime.MinValue;

    /// <summary>An island command was the last thing done, within three minutes.</summary>
    private bool IslandContext => DateTime.UtcNow - _islandAt < TimeSpan.FromMinutes(3);

    /// <summary>A request he only said he'd do ("I'll move to the right top, sir."): "then do it" means this.</summary>
    private (string Text, DateTime At)? _promise;

    private void NoteTools(IEnumerable<string> tools)
    {
        var list = tools.Distinct().ToArray();
        if (list.Length == 0) return;
        _islandAt = list.All(t => t.StartsWith("island_", StringComparison.Ordinal)) ? DateTime.UtcNow : DateTime.MinValue;
        lock (_recentTools)
        {
            _recentTools.Enqueue(list);
            while (_recentTools.Count > 2) _recentTools.Dequeue();
        }
    }

    private void InitHelper()
    {
        _modes = ReplyModes.Load(ModesFile);
        _memory = new LongTermMemory(Path.Combine(_paths.Data, "memory.json"));
        InitRecall();
        _speaker = new SpeakerCheck(_config.VoiceOnly, _paths, _paths.Resolve(_config.Voice.NativeFolder), _log.Write);
        InitAssistant();
        _log.Write($"Answers: {_modes.Summary()}. Memory: {_memory.All().Count} fact(s). " +
            (_speaker.Print.Ready ? "Your voice only: on." : "Your voice only: not set up yet (HUD > Settings > Voice check)."));
    }

    // ------------------------------------------------------------ tools

    private void RegisterHelperTools(ToolRegistry r)
    {
        RegisterAssistantTools(r);
        RegisterRecallTools(r);
        r.Add(new ToolSpec("remember", "Remember a fact Salem tells you to remember (a preference, where something is, a name). Kept on this PC.",
            [new ToolParam("fact", "string", "The fact in his words, e.g. \"my Steam games are on the D drive\".")], Risk.Change,
            (a, _) =>
            {
                var (ok, message) = _memory!.Add(a.Text("fact")!, DateTime.Now);
                if (ok) EmbedFactsLater();
                return Task.FromResult(ok ? ToolResult.Done(message, message.StartsWith("Updated", StringComparison.Ordinal) ? "Updated." : "I'll remember that.") : ToolResult.Fail(message));
            }, QuickAction: true));
        r.Add(new ToolSpec("recall", "What Salem has asked you to remember, all of it or about a topic.",
            [new ToolParam("topic", "string", "A topic, or \"everything\".", Required: false)], Risk.Read,
            (a, _) =>
            {
                var topic = a.Text("topic");
                var facts = topic is null or "everything" or "all" ? _memory!.All() : _memory!.Relevant(topic, 12, _turnVector);
                return Task.FromResult(ToolResult.Done(facts.Count == 0 ? "Nothing remembered about that." : string.Join("\n", facts.Select(f => "- " + f.Text))));
            }));
        r.Add(new ToolSpec("forget", "Forget remembered facts about something (or \"everything\").",
            [new ToolParam("what", "string", "Words from the fact.")], Risk.Change,
            (a, _) =>
            {
                var gone = _memory!.Forget(a.Text("what")!);
                return Task.FromResult(gone.Count == 0 ? ToolResult.Fail($"I don't have anything remembered about \"{a.Text("what")}\".")
                    : ToolResult.Done($"Forgot: {string.Join("; ", gone.Select(f => f.Text))}", gone.Count == 1 ? "Forgotten." : $"Forgot {gone.Count} things."));
            }, QuickAction: true));

        r.Add(new ToolSpec("disk_space", "Free and used space on each drive.", [], Risk.Read,
            (_, _) => Task.FromResult(ToolResult.Done(PcInfo.DiskSpace()))));
        r.Add(new ToolSpec("biggest_folders", "Which folders take the most space (inside a folder; default his user folder). Use with disk_space for \"what's eating my disk space\".",
            [new ToolParam("folder", "string", "A folder path or name like \"Downloads\"; empty for his user folder.", Required: false)], Risk.Read,
            async (a, ct) => ToolResult.Done(await Task.Run(() => PcInfo.BiggestFolders(FolderPath(a.Text("folder"))), ct))));
        r.Add(new ToolSpec("biggest_files", "The biggest files on the PC or in one folder (Everything).",
            [new ToolParam("folder", "string", "A folder path or name; empty for the whole PC.", Required: false),
             new ToolParam("count", "number", "How many (default 10).", Required: false)], Risk.Read,
            async (a, ct) =>
            {
                var (ok, message) = await Task.Run(() => PcInfo.BiggestFiles(FolderPath(a.Text("folder")), (int)(a.Number("count") ?? 10)), ct);
                if (ok) _results.RememberFromTool("search_files", [], message, DateTime.UtcNow);
                return ok ? ToolResult.Done(message) : ToolResult.Fail(message);
            }));
        r.Add(new ToolSpec("folder_size", "How big one folder is.",
            [new ToolParam("folder", "string", "A folder path or name like \"Downloads\".")], Risk.Read,
            async (a, ct) => ToolResult.Done(await Task.Run(() => PcInfo.FolderSize(FolderPath(a.Text("folder")) ?? ""), ct))));
        r.Add(new ToolSpec("installed_apps", "Installed programs: search by name, or the biggest ones.",
            [new ToolParam("filter", "string", "Words from the name; empty for the biggest.", Required: false)], Risk.Read,
            (a, _) => Task.FromResult(ToolResult.Done(PcInfo.InstalledApps(a.Text("filter"))))));
        r.Add(new ToolSpec("network_status", "Internet and Wi-Fi: connected or not, network name, signal, speed of the link, how fast the router and internet answer.", [], Risk.Read,
            async (_, ct) => ToolResult.Done(await PcInfo.NetworkAsync(ct))));
        r.Add(new ToolSpec("answer_mode", "Change how JARVIS answers: detailed or brief answers, quiet (chimes for done actions), mute (no voice), or talk (voice back on).",
            [new ToolParam("mode", "string", "Which.", Choices: ["detailed", "brief", "quiet", "mute", "talk"])], Risk.Change,
            (a, _) =>
            {
                var say = ApplyMode(a.Text("mode")!);
                return Task.FromResult(ToolResult.Done(say, say));
            }, QuickAction: true));
    }

    private string ApplyMode(string mode)
    {
        var say = _modes.Apply(mode);
        _modes.Save(ModesFile);
        _log.Write($"Answers: {_modes.Summary()}.");
        return say;
    }

    /// <summary>"Downloads" → the real Downloads path; a path stays a path; empty stays empty.</summary>
    private string? FolderPath(string? spoken)
    {
        if (string.IsNullOrWhiteSpace(spoken)) return null;
        if (Directory.Exists(spoken)) return spoken;
        return KnownFolderPath(spoken) ?? spoken;
    }

    private static string? KnownFolderPath(string spoken)
    {
        var s = spoken.Trim().ToLowerInvariant().Replace("my ", "").Replace(" folder", "");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return s switch
        {
            "downloads" => Path.Combine(profile, "Downloads"),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "appdata" or "app data" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "c drive" or "c" or "c:" => @"C:\",
            "d drive" or "d" or "d:" => @"D:\",
            _ => null,
        };
    }

    // ------------------------------------------------------------ quick paths before the model

    /// <summary>
    /// "Stop", "stand by", answer modes, follow-ups on the last list, and plain commands (one or several)
    /// are done here without the model. Returns null when the model should handle the request.
    /// </summary>
    private async Task<TurnOutcome?> TryQuickAsync(string text, DateTime now, DateTime started, CancellationToken ct)
    {
        if (await DictateAsync(text, now, ct).ConfigureAwait(false) is { } typed) return typed; // dictating: his words are the text
        // Right after a small-bubble command, short follow-ups are about him: "still covering", "further", "move all the
        // way to the right side", "stay there", "go back", "put it back" (9 Dec: "Still covering." got "I'll move when
        // you're ready, sir." and the next one resized a window called "island").
        var islandStep = !IslandContext ? null
            : QuickCommands.IsUndo(text) ? new QuickCommand("island_place", new JsonObject { ["spot"] = IslandPlace.Arg(PlaceSpot.Back) })
            : QuickCommands.IslandFollowUp(text, afterSize: _lastCommand is [{ Tool: "island_size" }]);
        if (islandStep is null && QuickCommands.IsUndo(text) && _pc!.Registry.Get("undo") is not null)
        {
            var undone = await _pc.Registry.InvokeAsync("undo", [], ct).ConfigureAwait(false);
            var undoSaid = undone.Ok ? (undone.Say is null or "Put back." ? Say(Moment.Undo) : undone.Say) : undone.Message;
            _conversation.Record(text, undoSaid, now);
            _log.Write($"JARVIS: \"{undoSaid}\" (undo, no model needed)");
            return new TurnOutcome(text, undoSaid, null, Quick: true, Failed: !undone.Ok);
        }
        if (QuickCommands.IsStop(text))
        {
            _ = OnUi(() => { _voice.Stop(); EndGuide(); return true; });
            _log.Write("Stopped on request (nothing else done).");
            return new TurnOutcome(text, "", null);
        }
        if (BoxReply(text) is { } boxed)
        {
            // the code box asked a question ("fix them myself, or send them to Claude or Codex?") and this is the answer
            var boxResult = await _pc!.Registry.InvokeAsync(boxed.Tool, boxed.Args, ct).ConfigureAwait(false);
            var boxSaid = boxResult.Ok ? boxResult.Say ?? boxResult.Message : boxResult.Message;
            _conversation.Record(text, boxSaid, now);
            _log.Write($"Tool {boxed.Tool} {JsonText.Compact(boxed.Args)} → {(boxResult.Ok ? "OK" : "FAILED")}: {boxResult.Message}");
            _log.Write($"JARVIS: \"{boxSaid}\" (code box, no model needed)");
            return new TurnOutcome(text, boxSaid, null, Quick: true, Failed: !boxResult.Ok);
        }
        if (QuickCommands.IsHold(text))
        {
            // "Show me the, wait, just wait": he's still deciding. Nothing done; he keeps listening.
            _log.Write($"\"{text}\": he's holding on, so nothing was done.");
            return new TurnOutcome(text, "", null);
        }
        if (QuickCommands.IsThanks(text) && EchoThanks(text))
        {
            _log.Write($"Ignored \"{text}\": heard while I was talking (speech-to-text echo).");
            return new TurnOutcome(text, "", null);
        }
        if (QuickCommands.IsThanks(text))
        {
            // "Thank you" means "that's it": close whatever he was shown and send the island home. No model needed.
            var showing = GuideActive;
            var done = QuickCommands.IsThanksAndDone(text); // "thank you, that's it": the conversation is over too
            // In a game, "thank you" is mostly for his team: nothing said unless he was being shown something.
            var welcome = _mode == PerformanceMode.Gaming && !showing ? "" : Say(Moment.Thanks);
            _ = OnUi(() =>
            {
                if (showing) FinishGuide();
                _islandList = null;
                _islandCard = null;
                if (done) EndTalkMode("Salem said thank you, that's it");
                return true;
            });
            _conversation.Record(text, welcome, now);
            _log.Write($"JARVIS: \"{welcome}\"{(showing ? " (guide closed)" : "")}");
            return new TurnOutcome(text, welcome, null);
        }
        if (islandStep is null && QuickCommands.IsNo(text))
        {
            // "No." right after he was shown or given something: it was wrong. Close what's up and ask; never a new
            // request (9 Dec: the model turned "No." into a guide to "it is not" and showed "Create new project", twice).
            var shown = GuideActive || _pointedAt is not null;
            var sorry = shown ? "My mistake. What should I show you?"
                : _mode == PerformanceMode.Gaming ? "" // in a game, a "no" is for his team
                : _lastReply?.TrimEnd().EndsWith('?') == true ? "Alright, I'll leave it." : "Alright.";
            _pointedAt = null;
            _ = OnUi(() => { if (GuideActive) EndGuide(); _islandList = null; return true; });
            _conversation.Record(text, sorry, now);
            _log.Write($"JARVIS: \"{sorry}\" (a plain no: nothing new done)");
            return new TurnOutcome(text, sorry, null);
        }
        if (QuickCommands.IsShowAgain(text) && _lastShown is { } lastShown && DateTime.UtcNow - lastShown.At < TimeSpan.FromMinutes(3))
        {
            // "I didn't see", "show me again": what he was just shown, again (9 Dec: "Sorry, I didn't catch that").
            var reshown = await _pc!.Registry.InvokeAsync("point_at", (JsonObject)lastShown.Args.DeepClone(), ct).ConfigureAwait(false);
            var reshownSaid = reshown.Ok ? "Here it is again." : reshown.Spoken;
            _conversation.Record(text, reshownSaid, now);
            _log.Write($"Tool point_at {JsonText.Compact(lastShown.Args)} → {(reshown.Ok ? "OK" : "FAILED")}: {reshown.Message}");
            _log.Write($"JARVIS: \"{reshownSaid}\" (shown again, no model needed)");
            return new TurnOutcome(text, reshownSaid, null, Failed: !reshown.Ok);
        }
        if (QuickCommands.AsksTime(text) || QuickCommands.AsksDate(text))
        {
            // Read from the clock, never guessed (9 Dec: "What term is it?" got the time and a line about a ghost).
            var clock = QuickCommands.AsksTime(text) ? Jarvis.Core.Chat.ClockWords.Time(DateTime.Now) : Jarvis.Core.Chat.ClockWords.Date(DateTime.Now);
            _conversation.Record(text, clock, now);
            _log.Write($"JARVIS: \"{clock}\" (from the clock, no model needed)");
            return new TurnOutcome(text, clock, null); // words, not a chime: in quiet mode he still says the time
        }
        if (islandStep is null && QuickCommands.IsRemark(text))
        {
            // "Close, not bad." is Salem judging the last result, not a window command.
            var glad = _mode == PerformanceMode.Gaming ? "" : "Glad to hear it, sir."; // in a game it's for his team
            _conversation.Record(text, glad, now);
            _log.Write($"JARVIS: \"{glad}\"");
            return new TurnOutcome(text, glad, null);
        }
        if (GuideActive && QuickCommands.IsGuideExit(text))
        {
            // "Go back", "stop showing me", "thank you" while a guide is up: close it and say so, no model needed.
            const string closed = "Guide closed.";
            _ = OnUi(() => { EndGuide(); return true; });
            _conversation.Record(text, closed, now);
            _log.Write($"JARVIS: \"{closed}\"");
            return new TurnOutcome(text, closed, null);
        }
        if (_guideTarget is not null && QuickCommands.IsGuideDoIt(text))
        {
            _ = OnUi(() => { OnGuideDoIt(); return true; });
            return new TurnOutcome(text, "", null);
        }
        if (_guideTarget is not null && QuickCommands.IsGuideOpen(text))
        {
            _ = OnUi(() => { OnGuideDoIt(open: true); return true; });
            return new TurnOutcome(text, "", null);
        }
        if (_guideGoal is not null && QuickCommands.IsGuideNext(text))
        {
            _ = OnUi(() => { GuideNext("Next step."); return true; });
            return new TurnOutcome(text, "", null);
        }

        if (QuickCommands.IsStandBy(text))
        {
            var standing = Say(Moment.StandBy);
            _ = OnUi(() => { EndGuide(); EndTalkMode("Salem said stand by"); return true; });
            _conversation.Record(text, standing, now);
            _log.Write($"JARVIS: \"{standing}\"");
            return new TurnOutcome(text, standing, null);
        }

        var explorer = _pc!.ForegroundApp() is "File Explorer" or "Explorer";
        // A phrase the owner taught JARVIS ("learn them") runs its tool straight away.
        var learnedCall = _learned?.Shortcut(text);
        // "Again", "again, again", "one more time": the last plain command once more (or as many times as he said it).
        // "Paste it" / "put it in the box" right after he was told the answer on screen: that answer, typed into the box.
        var fillTold = ScreenFill.FollowUp(text) && _lastScreenAnswer is { } told && DateTime.UtcNow - told.At < TimeSpan.FromMinutes(3)
                       && _pc.Registry.Get("fill_answers_on_screen") is not null; // before any other reading of "paste it"
        // "You did not press anything, press it", "try again": the last plain command once more (9 Dec replay: it became
        // a click on a button called "anything press it").
        var again = (QuickCommands.AgainCount(text) ?? (QuickCommands.IsRetry(text) ? 1 : null)) is { } times && _lastCommand is { Count: > 0 } last && last.All(Repeatable)
            ? Enumerable.Repeat(last, times).SelectMany(s => s).ToList() : null;
        if (islandStep is not null) again = null;
        // "Smaller." / "even bigger" right after a size change (or any bubble command): the bubble's size, that way (9 Dec:
        // "Smaller." was read aloud as a tool call written out by the model).
        var comparative = again is null && islandStep is null && QuickCommands.Comparative(text) is { } way && (_lastCommand is [{ Tool: "island_size" }] || IslandContext)
            ? new List<QuickCommand> { new("island_size", new JsonObject { ["step"] = way }) } : null;
        again ??= comparative;
        var filling = fillTold && _lastScreenAnswer is { } answerToFill
            ? new List<QuickCommand> { new("fill_answers_on_screen", new JsonObject { ["answers"] = answerToFill.Answer }) } : null;
        var steps = (islandStep is not null ? new List<QuickCommand> { islandStep } : null) ?? filling ?? again ?? MacroSteps(text, explorer)
            ?? (learnedCall is { } lc && _pc.Registry.Get(lc.Tool) is not null ? [new QuickCommand(lc.Tool, lc.Args)]
            : QuickCommands.Steps(text, explorer) is { } several ? several
            : QuickCommands.Match(text, explorer) is { } one ? [one] : null);
        if (steps is null) return null;
        steps = steps.Select(PreferInstalledApp).ToList();
        if (again is null || comparative is not null) _lastCommand = [.. steps];
        _understood = Jarvis.Core.Hud.IslandWords.Steps(steps);
        _lane = "instant"; // a plain command: the island's edge turns green
        _ = OnUi(() => { RefreshCompanion(); return true; });

        var says = new List<string>();
        var trace = new List<ChatMessage>();
        var failed = false;
        _stepLine = steps.Count > 1 ? $"0 of {steps.Count} done" : null;
        for (var i = 0; i < steps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[i];
            if (step.Tool == QuickCommand.Mode)
            {
                says.Add(ApplyMode(step.Args["mode"]!.GetValue<string>()));
                continue;
            }
            if (step.Tool == QuickCommand.FollowUp && step.Args["it"]?.GetValue<bool>() == true && step.Args["action"]?.GetValue<string>() == "open"
                && _pointedAt is { } pointed && DateTime.UtcNow - pointed.At < TimeSpan.FromSeconds(90))
            {
                // "Show me the first profile", then "click it": the thing he was just shown.
                var target = new JsonObject { ["control"] = pointed.Args["thing"]?.DeepClone() };
                if (pointed.Args["app"] is { } pointedApp) target["app"] = pointedApp.DeepClone();
                if (pointed.Args["position"] is { } pointedPosition) target["position"] = pointedPosition.DeepClone();
                step = new QuickCommand("click_control", target);
            }
            if (step.Tool == "window_action" && step.Args["action"]?.GetValue<string>() == "close" && step.Args["app"]?.GetValue<string>() is "this" or "it" or "that"
                && _pc.ForegroundApp() == "Brave" && _pc.Browser is { Connected: true } && _pc.Registry.Get("brave_close_tab") is not null)
            {
                // "Close this" in Brave is the page he's looking at, not the whole browser (9 Dec: it tried to close Brave).
                step = new QuickCommand("brave_close_tab", new JsonObject { ["tab"] = "current" });
            }
            if (step.Tool == QuickCommand.FollowUp && step.Args["it"]?.GetValue<bool>() == true && step.Args["action"]?.GetValue<string>() == "close"
                && _results.Current(DateTime.UtcNow) is null && _justOpened is { } opened && DateTime.UtcNow - opened.At < TimeSpan.FromMinutes(10))
            {
                // "Open Logitech Hub", then "close it": the app he just opened (9 Dec: it went to the model and took 10 s).
                step = new QuickCommand("window_action", new JsonObject { ["app"] = opened.App, ["action"] = "close" });
            }
            else if (step.Tool == QuickCommand.FollowUp && step.Args["it"]?.GetValue<bool>() == true && step.Args["action"]?.GetValue<string>() == "close"
                     && _results.Current(DateTime.UtcNow) is null && _windowToolAt is { } handled && DateTime.UtcNow - handled.At < TimeSpan.FromMinutes(10))
            {
                // "Minimize it", then "close it": the window he's been moving about (9 Dec test: it went to the model).
                step = new QuickCommand("window_action", new JsonObject { ["app"] = handled.App, ["action"] = "close" });
            }
            if (step.Tool == QuickCommand.FollowUp)
            {
                var list = _results.Current(DateTime.UtcNow);
                if (list is null || step.Args["it"]?.GetValue<bool>() == true && list.Value.Count != 1)
                {
                    if (steps.Count == 1) return null; // "open it" with no clear list: let the model work out what "it" is
                    says.Add("I wasn't sure which one you meant.");
                    break;
                }
                var (resolved, problem) = _results.Resolve(step.Args["action"]!.GetValue<string>(), step.Args["position"]!.GetValue<int>(), DateTime.UtcNow);
                if (resolved is null) { says.Add(problem!); break; }
                step = resolved;
            }
            if (_pc.Registry.Get(step.Tool) is null) return null;
            if (i > 0) await Task.Delay(450, ct).ConfigureAwait(false); // let the page or window settle between steps
            var result = await _pc.Registry.InvokeAsync(step.Tool, step.Args, ct).ConfigureAwait(false);
            if (!result.Ok && step.Tool == "open_app" && step.Args["name"]?.GetValue<string>() is { } openName
                && _pc.ForegroundApp() is { } frontApp && frontApp != "Brave" && _pc.Registry.Get("click_control") is not null)
            {
                // "Open Library" with Steam in front: not an app, but a tab in the app he's using. Press it.
                var inApp = new QuickCommand("click_control", new JsonObject { ["control"] = openName });
                var clicked = await _pc.Registry.InvokeAsync(inApp.Tool, inApp.Args, ct).ConfigureAwait(false);
                if (clicked.Ok) (step, result) = (inApp, clicked);
            }
            if (!result.Ok && step.ModelIfFails && i == 0)
            {
                // "Open My Shop" wasn't an app after all: let the model look at it instead of failing.
                _log.Write($"Quick try {step.Tool} {JsonText.Compact(step.Args)} didn't work ({Short(result.Message)}); asking the model.");
                _stepLine = null;
                return null;
            }
            if (step.Tool == "youtube" && !result.Ok && result.Message.Contains("no YouTube tab", StringComparison.OrdinalIgnoreCase)
                && _pc.Registry.Get("media") is not null)
            {
                // "Pause" with no YouTube open: pause whatever else is playing (Spotify and the like).
                step = new QuickCommand("media", new JsonObject { ["action"] = "play_pause" });
                result = await _pc.Registry.InvokeAsync("media", step.Args, ct).ConfigureAwait(false);
            }
            RecordStep(step.Tool, step.Args, result, i + 1, steps.Count);
            NoteTools([step.Tool]);
            trace.Add(new ChatMessage("assistant", "", [new ToolCall(step.Tool, step.Args)]));
            trace.Add(new ChatMessage("tool", (result.Ok ? "" : "FAILED: ") + result.Message, ToolName: step.Tool));
            // A failed "bring it up" that a later step recovers from ("focus File Explorer", then open it) isn't worth saying.
            if (result.Ok || step.Tool != "focus_window" || i == steps.Count - 1)
                says.Add(result.Ok ? result.Say ?? Short(result.Message) : result.Spoken);
            // A failed part doesn't cancel the others: he asked for all of them, so each one is tried and reported.
            if (!result.Ok) failed = true;
        }
        var said = string.Join(" ", says);
        if (steps.Count == 1)
        {
            _personality.Level = _mode == PerformanceMode.Gaming || _modes.Muted || _modes.EffectivelyQuiet ? 0 : _modes.Sass;
            said = _personality.Decorate(said, failed, DateTime.Now);
        }
        _conversation.Record(text, said, now, trace);
        _log.Write($"JARVIS: \"{said}\" ({(DateTime.UtcNow - started).TotalMilliseconds:0} ms, {steps.Count} step(s), no model needed)");
        return new TurnOutcome(text, said, null, Quick: trace.Count > 0, Failed: failed);
    }

    /// <summary>After every tool call: remember numbered lists for follow-ups, and show progress in the island.</summary>
    private List<QuickCommand>? _lastCommand; // the last plain command, for "again"

    /// <summary>What "again" may repeat: moving through things (scrolling, the next tab, volume, skipping), never closing, deleting or sending.</summary>
    private static bool Repeatable(QuickCommand step) =>
        step.Tool is "screenshot" || step.Tool is "paste_screenshot" && step.Args["send"]?.GetValue<bool>() != true // another screenshot into ChatGPT, not sent
        || step.Tool is not (QuickCommand.Mode or QuickCommand.FollowUp)
        && !System.Text.RegularExpressions.Regex.IsMatch(step.Tool, "close|delete|remove|send|kill|shutdown|restart|empty|type|paste|uninstall|update|launch|open|play_file")
        && !(step.Tool == "window_action" && step.Args["action"]?.GetValue<string>() is "close");

    private (string Answer, DateTime At)? _lastScreenAnswer; // the answer he was just told, which "paste it" right after means
    private (JsonObject Args, DateTime At)? _pointedAt; // what he was just shown, which "click it" right after means
    private (JsonObject Args, DateTime At)? _lastShown; // the last thing pointed at, for "I didn't see" (kept after "thank you")
    private (string App, DateTime At)? _justOpened; // the app he just opened, which "the first profile" right after means
    private (string App, DateTime At)? _windowToolAt; // the window he last minimized, moved or resized: "close it" right after means it
    private DateTime _braveTabAt = DateTime.MinValue;  // when JARVIS last opened or switched a Brave tab: "this tab" right after is that one

    private void RecordStep(string tool, JsonObject args, ToolResult result, int number, int total)
    {
        if (result.Ok && tool is "open_app" && args["name"]?.GetValue<string>() is { Length: > 0 } openedName) _justOpened = (openedName, DateTime.UtcNow);
        if (result.Ok && tool is "point_at" && args["thing"] is not null) _pointedAt = _lastShown = ((JsonObject)args.DeepClone(), DateTime.UtcNow);
        else if (tool is "click_control") _pointedAt = null; // used up
        else if (result.Ok && tool is "focus_window" or "click_control" or "point_at" or "window_action") _justOpened = null; // he's moved on
        if (result.Ok && tool is "focus_window" && Jarvis.Core.Desktop.WindowResult.App(result.Message) is { Length: > 0 } focusedApp)
            _scrollTarget = (focusedApp, DateTime.UtcNow, true);
        else if (result.Ok && tool is "open_app" or "brave_new_tab" or "brave_switch_tab" or "focus_monitor" or "window_action") _scrollTarget = null;
        if (result.Ok && tool is "window_action" or "move_window" or "resize_window" or "focus_window" && Jarvis.Core.Desktop.WindowResult.App(result.Message) is { } windowApp)
            _windowToolAt = windowApp == "" ? null : (windowApp, DateTime.UtcNow);
        else if (result.Ok && tool is "open_app" or "launch_game" or "brave_new_tab" or "brave_switch_tab") _windowToolAt = null;
        if (result.Ok && tool is "brave_new_tab" or "brave_switch_tab" or "brave_go" or "open_website") _braveTabAt = DateTime.UtcNow;
        else if (result.Ok && tool is "open_app" or "focus_window" or "focus_monitor") _braveTabAt = DateTime.MinValue;
        _results.RememberFromTool(tool, args, result.Message, DateTime.UtcNow);
        if (_results.Latest is { } latest && DateTime.UtcNow - latest.At < TimeSpan.FromSeconds(2) && latest.Labels.Count > 1)
            ShowList(ListTitle(latest.Kind), latest.Labels); // a numbered list: show it in the island for picking
        if (total > 1 || number > 1)
        {
            var mark = result.Ok ? "✓" : "✗";
            var what = result.Ok ? result.Say ?? Short(result.Message) : Short(result.Message);
            _stepLine = $"{mark} {number}{(total > 1 ? $"/{total}" : "")} {what}";
            _ = OnUi(() => { RefreshCompanion(); return true; });
        }
    }

    /// <summary>Extra lines for the model: answer style, remembered facts, the last list.</summary>
    private string HelperSituation(string request)
    {
        var lines = new List<string>();
        if (_modes.Detailed || ReplyModes.WantsDetail(request))
            lines.Add("Salem wants a detailed answer: up to eight clear spoken sentences, no lists or markdown.");
        else if (!IsQuestion(request))
            lines.Add("This is an order, not a question: after the tool runs, reply with two to five words, like \"Yes, sir.\" or \"Done, sir.\"");
        var sass = _mode == PerformanceMode.Gaming || _personality.Serious(DateTime.Now) ? 0 : _modes.Sass;
        lines.Add(sass switch
        {
            0 => _personality.Serious(DateTime.Now)
                ? "Salem sounds frustrated right now: no jokes at all. Be brief, plain and useful."
                : "Personality: strictly business today. No jokes.",
            1 => "Personality: a little dry wit is welcome, at most once in a while.",
            _ => "Personality: sassy. A dry, cheeky remark of four words at most is welcome when it fits, after the answer.",
        });
        if (_memory?.Note(request, _turnVector) is { } note) lines.Add(note);
        if (ShelfSituation() is { } shelf) lines.Add(shelf);
        if (_results.Describe(DateTime.UtcNow) is { } last) lines.Add(last);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// What he says out loud. An order gets its first sentence, at most eight words, even when the model rambles
    /// (the island still shows the whole reply). Questions, detailed answers and undecided requests are spoken whole.
    /// </summary>
    private string SpokenReply(string reply, string? request)
    {
        if (request is null || _modes.Detailed || ReplyModes.WantsDetail(request) || IsQuestion(request)) return reply;
        var first = System.Text.RegularExpressions.Regex.Match(reply.Trim(), @"^.*?[.!?](?=\s|$)");
        var sentence = first.Success ? first.Value : reply.Trim();
        var words = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length <= 8 ? sentence : string.Join(' ', words.Take(8));
    }

    /// <summary>"What is…", "how do I…", "tell me…", or anything ending in a question mark. Other requests are orders.</summary>
    private static bool IsQuestion(string request) =>
        request.TrimEnd().EndsWith('?')
        || System.Text.RegularExpressions.Regex.IsMatch(request,
            @"^\s*(?:jarvis[,\s]+)?(?:what|who|when|where|why|how|is|are|was|do|does|did|can you tell|could you tell|tell me|explain|summari[sz]e|read me|read it to me)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private int ReplyTokens(string request) =>
        _modes.Detailed || ReplyModes.WantsDetail(request) ? _config.Model.MaxReplyTokens * 3 : _config.Model.MaxReplyTokens;

    // ------------------------------------------------------------ calls: quiet and no wake word

    private const string MicConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    private void CheckCalls()
    {
        if (!_config.Calls.AutoQuiet && !_config.Calls.PauseWakeWord) return;
        string? app;
        try
        {
            app = CallDetector.InCall(MicUsers(), _config.Calls.Apps);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return;
        }
        if (app == _modes.CallApp) return;
        _modes.CallApp = app;
        _log.Write(app is null ? "Call or recording over: normal answers again." : $"{app} is using the mic (a call or recording): JARVIS goes quiet and stops listening for \"Jarvis\".");
        if (app is not null) EndTalkMode($"{app} is using the mic");
        MaintainWakeWord();
        RefreshTray();
    }

    private static IEnumerable<(string Key, long Start, long Stop)> MicUsers()
    {
        using var root = Registry.CurrentUser.OpenSubKey(MicConsentKey);
        if (root is null) yield break;
        foreach (var (parent, name) in root.GetSubKeyNames().Where(n => n != "NonPackaged").Select(n => (root, n))
                     .Concat((root.OpenSubKey("NonPackaged")?.GetSubKeyNames() ?? []).Select(n => (root.OpenSubKey("NonPackaged")!, n))))
        {
            using var key = parent.OpenSubKey(name);
            if (key is null) continue;
            var start = key.GetValue("LastUsedTimeStart") is long s ? s : 0;
            var stop = key.GetValue("LastUsedTimeStop") is long e ? e : 0;
            yield return (name, start, stop);
        }
    }

    // ------------------------------------------------------------ game routine

    private void StartGameRoutine(string gamePath)
    {
        var routine = _config.Gaming.Routine;
        if (!routine.Enabled || _pc is null || _gameRoutineFor is not null) return;
        var plan = GameRoutinePlan.For(routine, gamePath);
        if (!plan.DoesAnything) return;
        _gameRoutineFor = gamePath;
        var ramBefore = SystemTools.Memory().UsedGb;
        var pc = _pc;
        _ = Task.Run(async () =>
        {
            var done = new List<string>();
            if (plan.PauseMedia && pc.Registry.Get("youtube") is { } youtube && _browser is { Connected: true })
            {
                var r = await youtube.Handler(new ToolArgs(new JsonObject { ["action"] = "pause" }), CancellationToken.None).ConfigureAwait(false);
                if (r.Ok) done.Add("paused YouTube");
            }
            if (plan.VolumePercent is { } volume)
            {
                var (ok, now) = pc.Sound.Volume("get", null);
                if (ok && Regex.Match(now, @"(\d+)%") is { Success: true } m) _volumeBeforeGame = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (pc.Sound.Volume("set", volume).Ok) done.Add($"volume {volume}%");
            }
            foreach (var app in plan.CloseApps)
            {
                var window = pc.Desktop.Windows().FirstOrDefault(w => w.App.Contains(app, StringComparison.OrdinalIgnoreCase));
                if (window is null || pc.Registry.Get("window_action") is not { } close) continue;
                var r = await close.Handler(new ToolArgs(new JsonObject { ["action"] = "close", ["app"] = window.App }), CancellationToken.None).ConfigureAwait(false);
                if (!r.Ok) continue;
                lock (_closedForGame) _closedForGame.Add(window.App);
                done.Add($"closed {window.App}");
            }
            await Task.Delay(3000).ConfigureAwait(false);
            var freed = ramBefore - SystemTools.Memory().UsedGb;
            _log.Write($"Game routine for {Path.GetFileNameWithoutExtension(gamePath)}: {(done.Count == 0 ? "nothing needed" : string.Join(", ", done))}" +
                (freed > 0.1 ? $"; {freed:0.0} GB of RAM freed." : "."));
        });
    }

    private void EndGameRoutine()
    {
        if (_gameRoutineFor is null || _pc is null) return;
        _gameRoutineFor = null;
        var pc = _pc;
        var volume = _volumeBeforeGame;
        _volumeBeforeGame = null;
        List<string> reopen;
        lock (_closedForGame) { reopen = _config.Gaming.Routine.ReopenApps ? _closedForGame.ToList() : []; _closedForGame.Clear(); }
        _ = Task.Run(() =>
        {
            var done = new List<string>();
            if (volume is { } v && pc.Sound.Volume("set", v).Ok) done.Add($"volume back to {v}%");
            foreach (var app in reopen)
            {
                var (ok, _, _) = pc.OpenAppOrGame(app);
                if (ok) done.Add($"reopened {app}");
            }
            if (done.Count > 0) _log.Write($"Game over: {string.Join(", ", done)}.");
        });
    }

    // ------------------------------------------------------------ your voice only

    /// <summary>"Jarvis" heard: with a voiceprint, check it's the owner's voice first (the last 1.6 s include the word).</summary>
    private void WakeWithVoiceCheck(Action proceed)
    {
        if (_speaker is not { Active: true } || _mic is null)
        {
            proceed();
            return;
        }
        if (_wakeChecking) return;
        _wakeChecking = true;
        var audio = _mic.RecentAudio(1.6);
        var rate = _config.Audio.SampleRate;
        _ = Task.Run(async () =>
        {
            var (salem, score) = await _speaker.CheckAsync(audio, rate).ConfigureAwait(false);
            await OnUi(() =>
            {
                _wakeChecking = false;
                if (salem) proceed();
                else _log.Write($"Heard \"Jarvis\" in another voice (match {score:0.00}); ignored.");
                return true;
            }).ConfigureAwait(false);
        });
    }

    /// <summary>A conversation turn (no key pressed): only the owner's voice counts.</summary>
    private void StartTurnIfSalem(byte[] pcm, Task<string?>? live = null)
    {
        var wav = Jarvis.Core.Audio.WavFile.Build(pcm, _config.Audio.SampleRate);
        if (_turnSource != ListenSource.Conversation || _speaker is not { Active: true })
        {
            StartTurn(wav, null, live: live);
            return;
        }
        var rate = _config.Audio.SampleRate;
        _ = Task.Run(async () =>
        {
            var (salem, score) = await _speaker.CheckAsync(pcm, rate).ConfigureAwait(false);
            await OnUi(() =>
            {
                if (salem) StartTurn(wav, null, live: live);
                else _log.Write($"Someone else spoke (voice match {score:0.00}); ignored.");
                return true;
            }).ConfigureAwait(false);
        });
    }

    // ------------------------------------------------------------ voice check (HUD)

    /// <summary>Records a few seconds straight from the mic, outside any turn.</summary>
    private async Task<byte[]?> CaptureAsync(double seconds)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = await OnUi(() =>
        {
            if (_capture is not null || _ptt.State != PttState.Idle || _busy || _mic is null) return false;
            _voice.Stop();
            if (_mic.Start(_window) is not null) return false;
            _capture = tcs;
            SetTimer(_window, CaptureTimer, (uint)(seconds * 1000), IntPtr.Zero);
            return true;
        }).ConfigureAwait(false);
        return started ? await tcs.Task.ConfigureAwait(false) : null;
    }

    private void FinishCapture()
    {
        KillTimer(_window, CaptureTimer);
        var tcs = _capture;
        _capture = null;
        tcs?.TrySetResult(_mic!.Stop());
    }

    private static double Level(byte[] pcm) => pcm.Length < 2 ? 0 : Jarvis.Core.Audio.AudioLevel.Rms(pcm);

    private async Task<(int, JsonNode)?> HelperHudAsync(string method, string path, JsonObject body, CancellationToken ct)
    {
        (int, JsonNode) Fail(string message) => (400, new JsonObject { ["ok"] = false, ["message"] = message });
        switch (method, path)
        {
            case ("GET", "/api/helper"):
                return (200, new JsonObject
                {
                    ["modes"] = new JsonObject { ["detailed"] = _modes.Detailed, ["quiet"] = _modes.Quiet, ["muted"] = _modes.Muted, ["call"] = _modes.CallApp },
                    ["memory"] = new JsonArray(_memory!.All().Select(f => (JsonNode)new JsonObject { ["id"] = f.Id, ["text"] = f.Text }).ToArray()),
                    ["voiceprint"] = _speaker!.Print.Samples,
                    ["voice_only_ready"] = _speaker.MissingFiles() is null,
                    ["talk_mode"] = _talkMode,
                });
            case ("POST", "/api/answer-mode"):
                var mode = body["mode"]?.GetValue<string>();
                if (mode is not ("detailed" or "brief" or "quiet" or "mute" or "talk")) return Fail("Unknown mode.");
                return (200, new JsonObject { ["ok"] = true, ["message"] = await OnUi(() => ApplyMode(mode)) });
            case ("POST", "/api/memory/forget"):
                var id = body["id"]?.GetValue<string>() ?? "";
                return _memory!.Forget(id).Count > 0 ? (200, new JsonObject { ["ok"] = true }) : Fail("Not found.");
            case ("POST", "/api/memory/add"):
                var (added, said) = _memory!.Add(body["text"]?.GetValue<string>() ?? "", DateTime.Now);
                return added ? (200, new JsonObject { ["ok"] = true, ["message"] = said }) : Fail(said);

            case ("POST", "/api/update/check"):
            {
                var status = await CheckForUpdateAsync(ct).ConfigureAwait(false);
                return (200, new JsonObject { ["ok"] = true, ["state"] = status.State.ToString(), ["behind"] = status.Behind, ["message"] = status.Say });
            }
            case ("POST", "/api/update/apply"):
            {
                var result = await ApplyUpdateAsync(ct).ConfigureAwait(false);
                return result.Ok ? (200, new JsonObject { ["ok"] = true, ["message"] = result.Message }) : Fail(result.Message);
            }
            case ("POST", "/api/voice-check/noise"):
            {
                var pcm = await CaptureAsync(2.5).ConfigureAwait(false);
                return pcm is null ? Fail("Busy right now; try again in a moment.") : (200, new JsonObject { ["ok"] = true, ["noise"] = Math.Round(Level(pcm), 4) });
            }
            case ("POST", "/api/voice-check/speech"):
            {
                var noise = body["noise"] is JsonValue nv && nv.TryGetValue<double>(out var n) ? n : 0.003;
                var pcm = await CaptureAsync(5).ConfigureAwait(false);
                if (pcm is null) return Fail("Busy right now; try again in a moment.");
                var speech = SpeechLevel(pcm);
                var (threshold, verdict) = ThresholdAdvice.Suggest(noise, speech);
                string? heard = null;
                if (await _whisper.EnsureReadyAsync(ct).ConfigureAwait(false) is null)
                {
                    var r = await _whisper.Client.TranscribeAsync(Jarvis.Core.Audio.WavFile.Build(pcm, _config.Audio.SampleRate), _config.Speech.Vocabulary, ct).ConfigureAwait(false);
                    heard = r.Ok ? r.Text : null;
                }
                var (samples, problem) = _config.VoiceOnly.Enabled ? await _speaker!.EnrollAsync(pcm, _config.Audio.SampleRate).ConfigureAwait(false) : (0, null);
                return (200, new JsonObject
                {
                    ["ok"] = true, ["device"] = _mic!.DeviceName, ["speech"] = Math.Round(speech, 4), ["threshold"] = threshold,
                    ["current_threshold"] = _config.Audio.SpeechThreshold, ["verdict"] = verdict, ["heard"] = heard,
                    ["voiceprint"] = samples, ["voiceprint_problem"] = problem,
                });
            }
            case ("POST", "/api/voice-check/voice"):
                await OnUi(() => { _voice.Speak("Good evening, Salem. If you can hear this clearly, my voice is working."); return true; }).ConfigureAwait(false);
                return (200, new JsonObject { ["ok"] = true });
            case ("POST", "/api/voice-check/wake"):
            {
                if (!_wake.Running) return Fail("The wake word is off (gaming, paused, in a call, or turned off in settings).");
                var tcs = _wakeTest = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var finished = await Task.WhenAny(tcs.Task, Task.Delay(10000, ct)).ConfigureAwait(false);
                _wakeTest = null;
                if (finished != tcs.Task) return (200, new JsonObject { ["ok"] = true, ["heard"] = false });
                return (200, new JsonObject { ["ok"] = true, ["heard"] = true, ["match"] = tcs.Task.Result is { } m ? Math.Round(m, 2) : null });
            }
            case ("POST", "/api/voice-check/reset-voiceprint"):
                _speaker!.Reset();
                return (200, new JsonObject { ["ok"] = true });
            default:
                return null;
        }
    }

    /// <summary>Level of the loud part (the top fifth of 100 ms blocks), so pauses don't drag it down.</summary>
    private double SpeechLevel(byte[] pcm)
    {
        var block = _config.Audio.SampleRate / 10 * 2;
        var levels = new List<double>();
        for (var at = 0; at + block <= pcm.Length; at += block) levels.Add(Jarvis.Core.Audio.AudioLevel.Rms(pcm.AsSpan(at, block)));
        if (levels.Count == 0) return 0;
        levels.Sort();
        return levels.Skip(levels.Count * 4 / 5).Average();
    }

    /// <summary>The voice check's "say Jarvis" step: report the voice match instead of starting a turn.</summary>
    private bool WakeTestCatches()
    {
        var test = _wakeTest;
        if (test is null) return false;
        if (_speaker is { Print.Ready: true } && _mic is not null)
        {
            var audio = _mic.RecentAudio(1.6);
            var rate = _config.Audio.SampleRate;
            _ = Task.Run(async () =>
            {
                var embedding = await _speaker.EmbedAsync(audio, rate).ConfigureAwait(false);
                test.TrySetResult(embedding is null ? null : _speaker.Print.Similarity(embedding));
            });
        }
        else
        {
            test.TrySetResult(null);
        }
        return true;
    }
}
