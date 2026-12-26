using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Chat;
using Jarvis.Core.Server;

namespace Jarvis.Core.Automations;

/// <param name="Problem">Why it didn't work, for the log. Null when it did.</param>
/// <param name="Private">The answer is for him only, not for the log.</param>
public sealed record AutomationReply(string Say, string? Problem = null, bool Private = false);

/// <summary>
/// "Check your automation system", and the approved workflows by their phrases. By rule, never by the model: what he's told is what n8n
/// answered to a request made now. A workflow that changes something is asked about first, and a yes is for that one, with those values, once.
/// </summary>
public sealed partial class AutomationDialog(AutomationRegistry registry, Func<Automation, IReadOnlyDictionary<string, object?>, CancellationToken, Task<RunResult>> run, Action<string>? log = null)
{
    private sealed record Waiting(Automation Workflow, Dictionary<string, object?> Values, string From, DateTime Until);
    private Waiting? _waiting;

    private readonly List<(Automation Workflow, Regex Pattern)> _phrases = registry.Workflows.Where(w => w.Enabled).SelectMany(w => w.Phrases.Select(p => (w, Pattern(p)))).ToList();

    /// <summary>His yes or no to "Shall I run …?". Null when nothing was asked, or this isn't an answer to it. Anything else he says ends the question.</summary>
    public async Task<AutomationReply?> AnswerAsync(string said, string from, bool his, DateTime now, CancellationToken ct)
    {
        if (_waiting is not { } asked) return null;
        _waiting = null;
        if (now >= asked.Until || from != asked.From || !his) return null;
        if (Offers.Accept("Shall I run it?", said) is not null) return await RunAsync(asked.Workflow, asked.Values, ct).ConfigureAwait(false);
        return No().IsMatch(said.Trim()) ? new("Very well, I won't run it.") : null;
    }

    /// <param name="his">Surely the owner: his phone, the server's command line, or his recorded voice.</param>
    public async Task<AutomationReply?> HandleAsync(string request, string from, bool his, DateTime now, CancellationToken ct)
    {
        if (AsksForList(request)) return new(List());
        if (AsksForCheck(request))
            return registry.Find(AutomationRegistry.CheckId) is { } check ? await RunAsync(check, new(), ct).ConfigureAwait(false)
                : new("My automation system isn't set up: there's no connection check in my list of approved workflows.", "not set up");

        var t = Tidy(request);
        foreach (var (workflow, pattern) in _phrases)
        {
            if (pattern.Match(t) is not { Success: true } m) continue;
            if (workflow.Permission != Automation.Anyone && !his)
                return new($"{Sentence(workflow.Name)} is only for the owner. Ask me from your phone, or record your voice with jarvis enroll.", "not allowed");
            var values = new Dictionary<string, object?>();
            foreach (var p in workflow.Parameters)
            {
                if ((m.Groups[p.Name] is { Success: true } g ? g.Value : p.Default) is not { } said)
                {
                    if (p.Required) return new($"I need the {p.Spoken} for that.", "parameter missing");
                    continue;
                }
                var (value, problem) = p.Read(said);
                if (problem is not null) return new($"I haven't run it: {problem}.", "parameter not accepted");
                values[p.Name] = value;
            }
            if (workflow.Permission != Automation.Confirm) return await RunAsync(workflow, values, ct).ConfigureAwait(false);
            _waiting = new(workflow, values, from, now.AddSeconds(60));
            var with = string.Join(", ", values.Select(v => $"{v.Key.Replace('_', ' ')} {v.Value}"));
            return new($"Shall I run {workflow.Name}{(with.Length > 0 ? $" with {with}" : "")}?", Private: workflow.Private);
        }
        return null;
    }

    private async Task<AutomationReply> RunAsync(Automation w, Dictionary<string, object?> values, CancellationToken ct)
    {
        var r = await run(w, values, ct).ConfigureAwait(false);
        log?.Invoke($"Automation {w.Id}: {r.Outcome}{(r.Status > 0 ? $" (HTTP {r.Status})" : "")} in {r.Took.TotalSeconds:0.00} seconds, request {r.RequestId}.");
        return Tell(w, r);
    }

    /// <summary>What came back, in words. Only an answer from the workflow itself counts as it having worked.</summary>
    public static AutomationReply Tell(Automation w, RunResult r)
    {
        var check = w.Id == AutomationRegistry.CheckId;
        var name = Sentence(w.Name);
        var maybe = w.Permission == Automation.Anyone ? "" : " It may have run, so I haven't tried again.";
        switch (r.Outcome)
        {
            case RunOutcome.Answered:
                var (says, bad) = Read(r.Body as JsonObject);
                if (bad) return new(says.Length > 0 ? $"{(check ? "I reached n8n, but its connection check reports a problem" : $"{name} ran, but reports a problem")}: {says}" : $"{name} ran, but reports a problem without saying which.", "workflow reports a problem", w.Private);
                if (check) return new($"My automation system is connected. n8n answered in {Took(r)}{(says.Length > 0 ? $": {says}" : ", but gave no details.")}", null, w.Private);
                return new(says.Length > 0 ? says : $"{name} is done.", null, w.Private);
            case RunOutcome.Started:
                return new($"n8n accepted it, but answers before the workflow is finished, so I can't tell whether {(check ? "the check" : w.Name)} worked.", "answered before it finished");
            case RunOutcome.Failed:
                return new($"n8n is running, but {w.Name} failed. The execution list in n8n says where.", "workflow failed");
            case RunOutcome.Refused:
                return new("n8n is running, but it refused my key, so nothing ran.", "key refused");
            case RunOutcome.NotPublished:
                return new($"n8n is running, but {w.Name} isn't published there.", "not published");
            case RunOutcome.Unavailable:
                return new(r.Status > 0 ? "n8n isn't ready yet. It may still be starting; try again in a minute." : "My automation system isn't available: n8n isn't answering on this server.", "n8n unavailable");
            case RunOutcome.TimedOut:
                return new($"n8n didn't answer within {w.TimeoutSeconds:0.#} seconds.{maybe}", "timed out");
            case RunOutcome.BrokeOff:
                return new($"The connection to n8n broke off before it answered.{maybe}", "connection lost");
            case RunOutcome.NoKey:
                return new("I have no key for n8n yet, so I didn't ask it anything.", "no key");
            default:
                return new("Something answered, but not the way my workflow should, so I can't say it worked.", "unexpected answer");
        }
    }

    /// <summary>The workflow's own message, or its plain values; and whether it says itself that something is wrong.</summary>
    private static (string Says, bool Bad) Read(JsonObject? body)
    {
        if (body is null) return ("", false);
        var plain = new List<(string Name, string Text)>();
        var bad = false;
        foreach (var (name, node) in body)
        {
            if (node is not JsonValue v) { bad |= name == "error" && node is not null; continue; }
            var kind = v.GetValueKind();
            var text = Clean(v.ToString());
            var n = name.ToLowerInvariant();
            if (n is "ok" or "success" or "connected" or "healthy") bad |= kind == JsonValueKind.False || text.Equals("false", StringComparison.OrdinalIgnoreCase);
            if (n is "status" or "state" or "result") bad |= BadWord().IsMatch(text);
            if (n is "error") bad |= kind != JsonValueKind.False && text.Length > 0;
            if (text.Length > 0 && !(kind == JsonValueKind.True && n is ("ok" or "success"))) plain.Add((n, text));
        }
        var words = plain.FirstOrDefault(p => p.Name == "error" && bad).Text ?? plain.FirstOrDefault(p => p.Name is "message" or "reply" or "text" or "summary").Text
            ?? string.Join(", ", plain.Where(p => p.Name is not (N8nClient.RequestId or "timestamp" or "time" or "at")).Take(5).Select(p => $"{p.Name.Replace('_', ' ')} {p.Text}"));
        if (words.Length > 300) words = words[..300].TrimEnd() + "…";
        return (words.Length == 0 || words[^1] is '.' or '!' or '?' or '…' ? words : words + ".", bad);
    }

    private static string Clean(string s) => Regex.Replace(s, @"[\p{C}\s]+", " ").Trim();
    private static string Took(RunResult r) => r.Took.TotalSeconds < 0.95 ? "under a second" : $"{r.Took.TotalSeconds:0} second{(r.Took.TotalSeconds < 1.5 ? "" : "s")}";
    private static string Sentence(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];

    private string List()
    {
        var on = registry.Workflows.Where(w => w.Enabled).ToList();
        return on.Count == 0 ? "I have no approved workflows yet."
            : $"I have {on.Count} approved workflow{(on.Count == 1 ? "" : "s")}: {string.Join("; ", on.Take(8).Select(w => $"{w.Name}, {w.Description.TrimEnd('.')}"))}{(on.Count > 8 ? $"; and {on.Count - 8} more" : "")}.";
    }

    /// <summary>"Check your automation system", "is your automation system connected?". Not about n8n by name: Server One has one too.</summary>
    public static bool AsksForCheck(string request)
    {
        var t = Regex.Replace(ListenGate.StripName(request).ToLowerInvariant().Replace('’', '\''), @"[^\w\s']", " ");
        return t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 14 && System_().IsMatch(t) && Checking().IsMatch(t) && !OtherThings().IsMatch(t) && MemoryOrders.Parse(request) is null;
    }

    private static bool AsksForList(string request) => Listing().IsMatch(Tidy(request));

    private static string Tidy(string s)
    {
        s = Regex.Replace(ListenGate.StripName(s), @"\s+", " ").Trim().TrimEnd('.', '!', '?');
        return Polite().Replace(s, "").Trim();
    }

    private static Regex Pattern(string phrase)
    {
        var parts = Regex.Split(Tidy(phrase), @"(\{[a-z0-9_]+\})").Select(p => p.StartsWith('{') ? $"(?<{p[1..^1]}>.+?)" : Regex.Escape(p));
        return new Regex($"^{string.Concat(parts)}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    [GeneratedRegex(@"\b(?:your|my|the|our)\s+(?:\w+\s+)?(?:automations?(?:\s+(?:systems?|server|service|platform|engine))?|workflow\s+(?:system|server|engine))\b")]
    private static partial Regex System_();
    [GeneratedRegex(@"\b(?:check|test|verify|ping|status|working|work|connected|connection|online|offline|up|down|running|reachable|available|health|healthy|alive|okay|ok|responding|answering|how's|how is|how are)\b")]
    private static partial Regex Checking();
    [GeneratedRegex(@"\b(?:pc|server (?:one|two|1|2)|create|make|build|write|add|set up|delete|remove|turn|start|restart|stop|install|update|logs?|open|close|remind|tell (?:him|her|them))\b")]
    private static partial Regex OtherThings();
    [GeneratedRegex(@"^(?:(?:what|which) (?:automations|(?:approved )?workflows) (?:do you have|can you run|are there|do you know|are approved)|(?:list|show me|tell me) (?:your|my|the) (?:automations|(?:approved )?workflows))$", RegexOptions.IgnoreCase)]
    private static partial Regex Listing();
    [GeneratedRegex(@"^(?:(?:please|can you|could you|would you|will you)\s+)+|\s+please$", RegexOptions.IgnoreCase)]
    private static partial Regex Polite();
    [GeneratedRegex(@"^(?:no|nope|nah|no thanks|no thank you|don't|leave it|never ?mind|cancel)[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex No();
    [GeneratedRegex(@"^(?:error|errored|fail(?:ed|ure|ing)?|down|unhealthy|disconnected|not connected|offline|unavailable|broken|bad)$", RegexOptions.IgnoreCase)]
    private static partial Regex BadWord();
}
