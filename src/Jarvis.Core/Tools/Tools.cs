using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Chat;

namespace Jarvis.Core.Tools;

public enum Risk { Read, Change, Admin }

/// <summary>
/// What a tool really did. <see cref="Message"/> goes to the model; <see cref="Say"/> is a short
/// spoken confirmation used directly for quick actions, so they don't wait for a second model call.
/// </summary>
public sealed record ToolResult(bool Ok, string Message, string? Say = null)
{
    public static ToolResult Done(string message, string? say = null) => new(true, Config.Owner.Fill(message), say is null ? null : Config.Owner.Fill(say));
    public static ToolResult Fail(string message) => new(false, Config.Owner.Fill(message));

    /// <summary>A failure with its own words for Salem, when the message carries notes meant for the model.</summary>
    public static ToolResult Fail(string message, string say) => new(false, Config.Owner.Fill(message), Config.Owner.Fill(say));

    /// <summary>
    /// What Salem hears when it failed: its own line, or the message without the notes written for the model
    /// ("Don't open a website…", "If it isn't open, use open_app."). 6 Dec: those notes were read out to him.
    /// </summary>
    public string Spoken => Ok ? Say ?? Message : Say ?? SpokenFailure.ForOwner(Message);
}

public static partial class SpokenFailure
{
    public static string ForOwner(string message)
    {
        var sentences = Sentence().Split(message.Trim()).Where(x => x.Trim().Length > 0).ToList();
        var kept = sentences.Where(x => !ForModel().IsMatch(x.Trim())).ToList();
        if (kept.Count == 0) return sentences.FirstOrDefault()?.Trim() ?? message;
        var text = string.Join(" ", kept.Select(x => x.Trim()));
        // "Sir didn't ask for the web… a site he named": said to him, it's "you".
        var names = string.Join("|", new[] { Config.Owner.Name, "Sir", "Salem" }.Where(n => n.Length > 0).Distinct().Select(System.Text.RegularExpressions.Regex.Escape));
        text = System.Text.RegularExpressions.Regex.Replace(text, $@"\b(?:{names})\b(?=\s+(?:didn't|did not|asked|said|named|wants|has)\b)", "you");
        return HeNamed().Replace(text, "you");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z""])")]
    private static partial System.Text.RegularExpressions.Regex Sentence();

    // Notes to the model: orders ("Don't…", "Tell him…", "Call…"), and anything naming a tool (open_app).
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:don't|do not|never|tell (?:him|salem|sir)|ask (?:him|salem|sir)|say |call |use |try |instead|reply|answer|if (?:it|that|he)\b[^.]*\buse\b)|\b[a-z]+_[a-z_]+\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ForModel();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bhe\b(?=\s+(?:named|asked for|said|wanted|didn't)\b)")]
    private static partial System.Text.RegularExpressions.Regex HeNamed();
}

public sealed record ToolParam(string Name, string Type, string Description, bool Required = true, IReadOnlyList<string>? Choices = null);

public sealed record ToolSpec(
    string Name,
    string Description,
    IReadOnlyList<ToolParam> Params,
    Risk Risk,
    Func<ToolArgs, CancellationToken, Task<ToolResult>> Handler,
    bool QuickAction = false,
    JsonObject? Schema = null)
{
    public JsonObject ToOllama()
    {
        if (Schema is not null)
            return new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = Name, ["description"] = Jarvis.Core.Config.Owner.Fill(Description), ["parameters"] = Schema.DeepClone() },
            };
        var properties = new JsonObject();
        foreach (var p in Params)
        {
            var prop = new JsonObject { ["type"] = p.Type, ["description"] = Jarvis.Core.Config.Owner.Fill(p.Description) };
            if (p.Choices is { Count: > 0 }) prop["enum"] = new JsonArray(p.Choices.Select(c => (JsonNode)c).ToArray());
            properties[p.Name] = prop;
        }
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Name,
                ["description"] = Jarvis.Core.Config.Owner.Fill(Description),
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = new JsonArray(Params.Where(p => p.Required).Select(p => (JsonNode)p.Name).ToArray()),
                },
            },
        };
    }
}

/// <summary>Arguments from the model, read leniently (numbers may arrive as text and the other way round).</summary>
public sealed class ToolArgs(JsonObject values)
{
    public JsonObject Values => values;

    public string? Text(string name)
    {
        var node = values[name];
        if (node is null) return null;
        var text = node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString().Trim('"');
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    public double? Number(string name)
    {
        var node = values[name];
        if (node is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return l;
        }
        var text = Text(name);
        return double.TryParse(text?.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }
}

public sealed class ToolRegistry
{
    // Concurrent: plugged-in (MCP) tools are added and removed from a background thread while turns read the list.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ToolSpec> _tools = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ToolSpec> All => _tools.Values.ToList();

    public ToolRegistry Add(ToolSpec spec)
    {
        _tools[spec.Name] = spec;
        return this;
    }

    public ToolSpec? Get(string name) => _tools.GetValueOrDefault(name);

    public bool Remove(string name) => _tools.TryRemove(name, out _);

    public JsonArray ToOllama(IReadOnlySet<string>? only = null) =>
        new(_tools.Values.Where(t => only is null || only.Contains(t.Name)).Select(t => (JsonNode)t.ToOllama()).ToArray());

    /// <summary>Runs a tool. Unknown tools, missing arguments and exceptions become plain failures.</summary>
    /// <summary>
    /// Runs before every tool (from the quick path and the model alike) and returns a snapshot, or null.
    /// After() gets it back with the result. Used for "undo": what the windows and tabs looked like before.
    /// </summary>
    public Func<string, JsonObject, CancellationToken, Task<object?>>? Before { get; set; }

    public Action<string, JsonObject, ToolResult, object?>? After { get; set; }
    /// <summary>Called when a tool throws, with the exception (for the log).</summary>
    public Action<string, Exception>? OnFailure { get; set; }

    public async Task<ToolResult> InvokeAsync(string name, JsonObject? arguments, CancellationToken ct)
    {
        if (!_tools.TryGetValue(name, out var spec)) return ToolResult.Fail($"There is no tool called {name}.");
        var args = new ToolArgs(arguments ?? []);
        var missing = spec.Params.Where(p => p.Required && args.Text(p.Name) is null).Select(p => p.Name).ToList();
        if (missing.Count > 0) return ToolResult.Fail($"{name} needs: {string.Join(", ", missing)}.");
        try
        {
            object? snapshot = null;
            if (Before is not null)
            {
                try
                {
                    snapshot = await Before(name, args.Values, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    snapshot = null; // no undo for this one, but the command itself still runs
                }
            }
            var result = await spec.Handler(args, ct).ConfigureAwait(false);
            After?.Invoke(name, args.Values, result, snapshot);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            OnFailure?.Invoke(name, ex); // the log keeps the stack trace; Salem only hears the short message
            return ToolResult.Fail($"{name} failed: {ex.Message}");
        }
    }
}

public sealed record AgentStep(string Tool, JsonObject Arguments, ToolResult Result);

public sealed record AgentReply(bool Ok, string Text, IReadOnlyList<AgentStep> Steps, string? Error = null)
{
    /// <summary>The tool calls and results of this turn, for the conversation history.</summary>
    public IReadOnlyList<ChatMessage> Trace { get; init; } = [];
}

/// <summary>
/// The model leads: it picks tools, JARVIS runs them and hands back the real results, and the model
/// answers from those results. A quick action that succeeded is confirmed in its own words at once.
/// </summary>
public sealed class Agent(IChatModel model, ToolRegistry tools, int maxRounds = 4, Action<AgentStep>? onStep = null)
{
    public const string NotDone = "Sorry, I didn't actually do that. I couldn't work out which tool to use; please say it again.";

    public const string Nudge =
        "CHECK: you replied without calling any tool, so nothing happened on the PC and you have no real data. " +
        "If Salem asked for an action or for information about the PC, call the right tool now. " +
        "If no tool fits, say plainly that you can't do it. Do not claim anything you didn't get from a tool.";

    /// <summary>Sent back when a multi-part request isn't finished: says what's done, so the model runs the rest.</summary>
    private static string NotFinished(string request, int parts, List<AgentStep> steps) =>
        $"Not finished: Salem asked for {parts} things in one sentence: \"{request}\". " +
        $"So far {steps.Count} tool call(s) ran: {string.Join("; ", steps.Select(s => s.Tool))}. " +
        "Call the tool for each remaining part now, one at a time, then stop. Don't repeat the ones already done.";

    public async Task<AgentReply> RunAsync(List<ChatMessage> messages, JsonNode keepAlive, int maxTokens, CancellationToken ct,
        IReadOnlySet<string>? only = null, bool? think = null)
    {
        var steps = new List<AgentStep>();
        var seen = new HashSet<string>();
        var toolList = tools.ToOllama(only);
        var start = messages.Count;
        var nudged = false;
        // One sentence can ask for several things ("open X, then close Y, plus Z"). Each one must be attempted,
        // not just the first the model picks: the loop only ends once every part has had a tool call.
        var request = messages.LastOrDefault(m => m.Role == "user")?.Content ?? "";
        var parts = QuickCommands.PartCount(request);
        var partNudges = 0;
        var quickSays = new List<string>();

        for (var round = 0; round < maxRounds; round++)
        {
            var answer = await model.AskAsync(messages, keepAlive, maxTokens, ct, toolList, think).ConfigureAwait(false);
            // qwen3 sometimes returns nothing at all (often right after it loaded): one more try before giving up.
            if (!answer.Ok && answer.Error?.Contains("empty reply", StringComparison.OrdinalIgnoreCase) == true)
                answer = await model.AskAsync(messages, keepAlive, maxTokens, ct, toolList, think).ConfigureAwait(false);
            if (!answer.Ok)
            {
                // It went quiet after a tool worked ("What the screen shows: Nucleosome", then nothing at all):
                // say what the tool found rather than failing the whole turn.
                if (steps.Count > 0 && steps[^1].Result.Ok && answer.Error?.Contains("empty reply", StringComparison.OrdinalIgnoreCase) == true)
                    return Reply(true, Found(steps[^1].Result), steps, messages, start);
                return Reply(false, "", steps, messages, start, answer.Error);
            }
            if (answer.Calls.Count == 0)
            {
                // It stopped early: some of the things he asked for haven't been tried yet.
                if (parts > 1 && steps.Count < parts && partNudges < 2 && round + 1 < maxRounds)
                {
                    partNudges++;
                    messages.Add(new ChatMessage("assistant", answer.Text));
                    messages.Add(new ChatMessage("user", NotFinished(request, parts, steps)));
                    continue;
                }
                // No tool ran this turn, yet the reply says something was done or quotes PC data: don't believe it.
                // "Yes, sir." to "open the Jarvis directory in PowerShell" did nothing either (7 Dec): a bare yes to a request is a claim.
                if (steps.Count == 0 && (ClaimCheck.LooksLikeClaim(answer.Text) || ClaimCheck.BareYes(answer.Text) && Jarvis.Core.Chat.TalkKind.AsksToDo(request)))
                {
                    if (nudged) return Reply(true, NotDone, steps, messages, start);
                    nudged = true;
                    messages.Add(new ChatMessage("assistant", answer.Text));
                    messages.Add(new ChatMessage("user", Nudge));
                    continue;
                }
                // "No other actions needed, sir." after a tool worked says nothing: say what was done instead.
                if (steps.Count > 0 && ClaimCheck.SaysNothing(answer.Text) && steps.Where(st => st.Result.Ok).Select(st => st.Result.Say ?? st.Result.Message).ToList() is { Count: > 0 } done)
                    return Reply(true, string.Join(" ", done), steps, messages, start);
                return Reply(true, answer.Text, steps, messages, start);
            }

            messages.Add(new ChatMessage("assistant", answer.Text, answer.Calls));
            var says = new List<string>();
            var allQuick = true;
            foreach (var call in answer.Calls)
            {
                // The same call with its arguments in another order is still the same call ("typed it" twice).
                var key = call.Name + string.Join("&", call.Arguments.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => kv.Key + "=" + (kv.Value?.ToJsonString() ?? "null")));
                var repeat = !seen.Add(key);
                var result = !repeat
                    ? await tools.InvokeAsync(call.Name, call.Arguments, ct).ConfigureAwait(false)
                    : ToolResult.Fail("Already done in this request; don't repeat it.");
                var step = new AgentStep(call.Name, call.Arguments, result);
                steps.Add(step);
                onStep?.Invoke(step);
                messages.Add(new ChatMessage("tool", (result.Ok ? "" : "FAILED: ") + result.Message, ToolName: call.Name));
                // Quick actions answer with the tool's own words: its Say when done, its reason when it failed.
                var quick = tools.Get(call.Name)?.QuickAction == true && (!result.Ok || result.Say is not null);
                // a repeated call isn't run, and isn't said either ("Already done…" is for the model, not for Salem)
                if (quick && !repeat && !says.Contains(result.Spoken)) says.Add(result.Spoken); // the same line twice is said once
                allQuick &= quick;
            }
            quickSays.AddRange(says.Where(x => !quickSays.Contains(x))); // a failure met again next round is said once (7 Dec)
            var unfinished = parts > 1 && steps.Count < parts;
            if (allQuick && quickSays.Count > 0 && !unfinished) return Reply(true, string.Join(" ", quickSays), steps, messages, start);
            if (unfinished && round + 1 < maxRounds)
            {
                messages.Add(new ChatMessage("user", NotFinished(request, parts, steps)));
                continue;
            }
        }

        // Out of rounds: one last answer from what was found, without more tools.
        var final = await model.AskAsync(messages, keepAlive, maxTokens, ct, think: think).ConfigureAwait(false);
        return final.Ok
            ? Reply(true, final.Text, steps, messages, start)
            : Reply(false, "", steps, messages, start, final.Error);
    }

    // The trace keeps only real tool calls and their results (not the nudge or a rejected claim).
    /// <summary>A tool's result as something to say: its own short line, or its message without the bookkeeping, kept short.</summary>
    public static string Found(ToolResult result)
    {
        if (result.Say is { Length: > 0 } say) return say;
        var text = System.Text.RegularExpressions.Regex.Replace(result.Message, @"^(?:What the screen shows|Text on [^:]+|Summary of ""[^""]*"")\s*:\s*", "");
        text = text.Split('\n')[0].Trim();
        return text.Length > 280 ? text[..280].TrimEnd() + "…" : text;
    }

    private static AgentReply Reply(bool ok, string text, List<AgentStep> steps, List<ChatMessage> messages, int start, string? error = null) =>
        new(ok, text, steps, error)
        {
            Trace = messages.Skip(start).Where(m => m.Role == "tool" || m.ToolCalls is { Count: > 0 }).ToList(),
        };
}

/// <summary>Spots replies that claim an action or quote PC facts, which must come from a tool.</summary>
public static partial class ClaimCheck
{
    /// <summary>
    /// True when a reply says (or promises) it did something on the PC. Read sentence by sentence: an offer asked as a
    /// question ("Would you like me to open it?") isn't a claim, and neither is "without opening it".
    /// </summary>
    public static bool LooksLikeClaim(string reply)
    {
        foreach (System.Text.RegularExpressions.Match m in Sentence().Matches(reply))
        {
            var sentence = m.Value.Trim();
            if (sentence.Length == 0 || Offer().IsMatch(sentence)) continue;
            if (Claim().IsMatch(Without().Replace(sentence, " "))) return true;
        }
        return false;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[^.!?]+[.!?]*")]
    private static partial System.Text.RegularExpressions.Regex Sentence();

    // A question that asks or offers ("Would you like me to explain what it does?", "Shall I open it?", "Is Brave open?").
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:(?:sir|yes|no|okay|ok|well|so)[,\s]+)*(?:would|should|shall|do|does|did|can|could|want|is|are|was|were|how|what|which|where|when|who|why|any)\b[^?]*\?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Offer();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:without|before|instead of|rather than)\s+\w+ing\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Without();

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\b(arrang(ing|ed)|eras(ing|ed)|cleared|typed|pressed|sent|pasted|delet(ing|ed)|remov(ing|ed)|resiz(ing|ed)|" +
        @"open(ing|ed)|clos(ing|ed)|mov(ing|ed)|cent(er|re)(ing|ed)|snapp(ing|ed)|click(ing|ed)|undid|undone|back to tab \d|minimi[sz](ing|ed)|maximi[sz](ing|ed)|restor(ing|ed)|focus(ing|ed)|" +
        @"launch(ing|ed)|start(ing|ed)|kill(ing|ed)|play(ing|ed)|now playing|mut(ing|ed)|unmut(ing|ed)|paus(ing|ed)|resum(ing|ed)|skipp(ing|ed)|" +
        @"cancel+(ing|ed)|search(ing|ed)|found|turn(ing|ed) (it )?(up|down)|done|is now|now (open|in front|on)|" +
        @"in front|in focus|pasted|typed|sent|saved|copied|clicked|pressed|scrolled|wrote|took a screenshot|taken|resized|accepted|reviewed|learned|learnt|added|removed|connected|scheduled|checked|remembered|noted|got it noted|i'll remember|i will remember|already (open|closed|running|on)|timer (is )?set|set (a|the|your) \w+ timer|" +
        @"volume (is|at|to|set)|\d+(\.\d+)? ?(gb|mb|gigs?|%|percent)|is (open|running|closed)|" +
        // describing a page, file or window it never read: "I see a script file", "the page shows a login screen"
        @"i (can )?see (a|an|the|some|that|your)\b|(this|the|that|your) (file|page|code|script|window|screen|document|tab) (is|has|shows|contains|looks|appears|seems)|it (shows|contains) (a|an|the|some)\b|" +
        // promises are claims too: "I'll minimize it for you" with no tool call means nothing happened
        @"(i'll|i will|i'm going to|let me|i can do that|sure,? i'll)\s+(now\s+)?(\w+\s+)?(open|close|move|minimi[sz]e|maximi[sz]e|restore|focus|bring|launch|start|pause|play|resume|mute|unmute|skip|switch|scroll|click|set|turn|search|find|remember|put|show|look|check|take|paste|type|send|save|click|press|scroll|write|copy|share|post|resize|delete|clear|erase|remove|rename|create|add|install|download|update|empty))(?!\w)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Claim();

    /// <summary>A reply after the tools that tells him nothing ("No other actions needed, sir.", "Nothing else to do.").</summary>
    /// <summary>A reply that only says yes ("Yes, sir.", "Right away.", "On it, sir."): fine for a chat, empty for a request.</summary>
    public static bool BareYes(string? reply) =>
        System.Text.RegularExpressions.Regex.IsMatch((reply ?? "").Trim(),
            @"^(?:(?:yes|yeah|yep|sure|of course|certainly|right away|on it|will do|got it|understood|absolutely|very well|okay|ok|alright|all right|as you wish|at once|consider it done)(?:[,\s]+sir)?[.!,\s]*)+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static bool SaysNothing(string? reply) =>
        System.Text.RegularExpressions.Regex.IsMatch((reply ?? "").Trim(),
            @"^(?:(?:sir|okay|ok|alright|all right)[,.!\s]+)*(?:no (?:other|further|more|additional) (?:actions?|steps?|tools?|changes?)(?: (?:are|is))? (?:needed|required|necessary)|nothing (?:else|more|further) (?:to do|needed|required)|(?:that's|that is) all(?: (?:that's|that is) needed)?|no action (?:needed|required))(?:[,\s]+sir)?[.!]*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}

/// <summary>Durations spoken the way people say them.</summary>
public static class Durations
{
    public static string Speak(TimeSpan span)
    {
        var total = (int)Math.Round(span.TotalSeconds);
        if (total < 60) return Plural(Math.Max(total, 0), "second");
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var seconds = total % 60;
        var parts = new List<string>();
        if (hours > 0) parts.Add(Plural(hours, "hour"));
        if (minutes > 0) parts.Add(Plural(minutes, "minute"));
        if (seconds > 0 && hours == 0 && minutes < 10) parts.Add(Plural(seconds, "second"));
        return string.Join(" ", parts);
    }

    private static string Plural(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}

public static class JsonText
{
    public static string Compact(JsonObject args) => args.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
}
