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
    private (Automation Workflow, Dictionary<string, object?> Values, bool Arabic, DateTime At)? _about;
    private List<Item> _items = [];
    private sealed record Item(string Title, string Text, string Source, string Date, string Link);

    /// <summary>His own city, when he set one: used where a workflow asks for a city and he named none.</summary>
    public Func<string>? City { get; set; }
    /// <summary>The model, bound to a schema. It only picks from the approved list, and only when no phrase fits.</summary>
    public Func<string, string, JsonObject, CancellationToken, Task<string?>>? Ask { get; set; }

    /// <summary>Told of every run: which, whether it worked, what it said (empty when that's private), and how long it took.</summary>
    public Action<Automation, bool, string, TimeSpan>? Ran { get; set; }

    /// <summary>He has moved on to something else: "and tomorrow?" isn't about the weather any more.</summary>
    public void Elsewhere() => _about = null;

    private readonly List<(Automation Workflow, Regex Pattern)> _phrases = registry.Workflows.SelectMany(w => w.Phrases.Select(p => (w, Pattern(p, w.Parameters)))).ToList();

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
    /// <param name="arabic">He asked in Arabic: a workflow with a "language" parameter answers in it.</param>
    public async Task<AutomationReply?> HandleAsync(string request, string from, bool his, DateTime now, CancellationToken ct, bool arabic = false)
    {
        if (AsksForList(request)) return new(List());
        if (AsksForCheck(request))
            return registry.Find(AutomationRegistry.CheckId) is { } check ? await RunAsync(check, new(), ct).ConfigureAwait(false)
                : new("My automation system isn't set up: there's no connection check in my list of approved workflows.", "not set up");

        var t = Tidy(request);
        if (_about is { } last && now - last.At < TimeSpan.FromMinutes(5))
        {
            if (More().Match(t) is { Success: true } more && _items.Count > 0)
            {
                var n = Which(more.Groups["n"].Value);
                if (n < 0) n = _items.Count - 1;
                return n >= _items.Count ? new($"There were only {_items.Count}.") : new((_items[n].Text.Length > 0 ? $"{_items[n].Title}. {_items[n].Text}" : $"The headline is all I have: {_items[n].Title}.") + From(_items[n]));
            }
            if (AndNow().Match(t) is { Success: true } and && Instead(last.Workflow, last.Values, and.Groups["x"].Value.Trim()) is { } values)
                return await GoAsync(last.Workflow, values, from, his, now, last.Arabic, ct).ConfigureAwait(false);
        }
        return Match(t) is var (w, said, problem) && w is not null
            ? problem is not null ? new(problem, "parameter not accepted") : await GoAsync(w, said!, from, his, now, arabic, ct).ConfigureAwait(false) : null;
    }

    /// <summary>A phrase of a workflow that runs without asking first: something that may be scheduled or be a step of a routine.</summary>
    public bool Knows(string request) => AsksForCheck(request) || Match(Tidy(request)) is { Workflow: { } w, Problem: null } && w.Permission != Automation.Confirm;

    private (Automation? Workflow, Dictionary<string, object?>? Values, string? Problem) Match(string t)
    {
        (Automation?, Dictionary<string, object?>?, string?)? wrong = null;
        foreach (var (workflow, pattern) in _phrases)
        {
            if (!workflow.Enabled || pattern.Match(t) is not { Success: true } m) continue; // he can turn one off on his phone
            var values = new Dictionary<string, object?>();
            string? problem = null;
            foreach (var p in workflow.Parameters)
            {
                if (m.Groups[p.Name] is { Success: true } g && !p.Fits(g.Value)) { problem = ""; break; }
                if (m.Groups[p.Name] is not { Success: true } given)
                {
                    if (p.Required && p.Default is null) { problem = $"I need the {p.Spoken} for that."; break; }
                    continue;
                }
                var (value, bad) = p.Read(given.Value);
                if (bad is not null) { problem = $"I haven't run it: {bad}."; break; }
                values[p.Name] = value;
            }
            if (problem is null) return (workflow, values, null);
            // Another phrase may still fit; only when none does he hears what was wrong with the first.
            if (problem.Length > 0) wrong ??= (workflow, null, problem);
        }
        return wrong ?? (null, null, null);
    }

    /// <summary>"And tomorrow?", "what about Dubai?": the same again with one thing changed. Null when nothing in it takes that.</summary>
    private static Dictionary<string, object?>? Instead(Automation w, Dictionary<string, object?> before, string x)
    {
        var p = w.Parameters.FirstOrDefault(p => p.Type == "choice" && p.Read(x).Problem is null) ?? w.Parameters.FirstOrDefault(p => p.Type == "text" && p.Fits(x) && p.Read(x).Problem is null);
        return p is null || x.Split(' ').Length > 4 ? null : new(before) { [p.Name] = p.Read(x).Value };
    }

    private async Task<AutomationReply> GoAsync(Automation workflow, Dictionary<string, object?> values, string from, bool his, DateTime now, bool arabic, CancellationToken ct, bool guessed = false)
    {
        if (workflow.Permission != Automation.Anyone && !his)
            return new($"{Sentence(workflow.Name)} is only for the owner. Ask me from your phone, or record your voice with jarvis enroll.", "not allowed");
        Fill(workflow, values, arabic);
        if (workflow.Permission == Automation.Anyone || workflow.Permission == Automation.OwnerOnly && !guessed)
        {
            var reply = await RunAsync(workflow, values, ct).ConfigureAwait(false);
            _about = (workflow, values, arabic, now);
            return reply;
        }
        _waiting = new(workflow, values, from, now.AddSeconds(60));
        var with = string.Join(", ", values.Select(v => $"{v.Key.Replace('_', ' ')} {v.Value}"));
        return new($"Shall I run {workflow.Name}{(with.Length > 0 ? $" with {with}" : "")}?", Private: workflow.Private);
    }

    private void Fill(Automation workflow, Dictionary<string, object?> values, bool arabic)
    {
        foreach (var p in workflow.Parameters.Where(p => !values.ContainsKey(p.Name)))
            if ((p.Name == "city" && City?.Invoke() is { Length: > 0 } home ? home : p.Name == "language" && arabic && p.Options.Contains("ar") ? "ar" : p.Default) is { } standard) values[p.Name] = p.Read(standard).Value;
    }

    /// <summary>
    /// "Do I need an umbrella?": no phrase, but a word that hints at a workflow. The model says which of those is meant, or none. What it
    /// fills in only counts when he really said it, and anything that isn't just a report is asked about first.
    /// </summary>
    public async Task<AutomationReply?> InterpretAsync(string request, string from, bool his, DateTime now, CancellationToken ct, bool arabic = false)
    {
        var words = Regex.Matches(request.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value).ToHashSet();
        var hinted = registry.Workflows.Where(w => w.Enabled && w.Hints.Any(h => words.Contains(h.ToLowerInvariant()))).Take(6).ToList();
        if (hinted.Count == 0 || Ask is null || words.Count > 30) return null;
        var fields = new JsonObject { ["workflow"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. hinted.Select(w => (JsonNode)w.Id), "none"]) } };
        foreach (var p in hinted.SelectMany(w => w.Parameters).Where(p => p.Name != "language").DistinctBy(p => p.Name)) fields[p.Name] = new JsonObject { ["type"] = "string" };
        var schema = new JsonObject { ["type"] = "object", ["properties"] = fields, ["required"] = new JsonArray("workflow") };
        var list = string.Join("\n", hinted.Select(w => $"{w.Id}: {w.Description.TrimEnd('.')}.{(w.Parameters.Count > 0 ? $" Values: {string.Join(", ", w.Parameters.Where(p => p.Name != "language").Select(p => p.Options.Count > 0 ? $"{p.Name} ({string.Join("/", p.Options.Take(10))})" : p.Name))}." : "")}"));
        var answer = await Ask($"Choose which of these answers the request. If none clearly does, choose none. Copy values word for word from the request; leave out what isn't said.\n{list}", request, schema, ct).ConfigureAwait(false);
        JsonObject? chosen;
        try { chosen = answer is null ? null : JsonNode.Parse(answer) as JsonObject; }
        catch (JsonException) { return null; }
        if (hinted.Find(w => w.Id == chosen?["workflow"]?.ToString()) is not { } workflow) return null;
        var values = new Dictionary<string, object?>();
        foreach (var p in workflow.Parameters)
        {
            var said = chosen![p.Name]?.ToString().Trim() ?? "";
            if (said.Length > 0 && request.Contains(said, StringComparison.OrdinalIgnoreCase) && p.Fits(said) && p.Read(said) is { Problem: null } ok) values[p.Name] = ok.Value;
            else if (p.Required && p.Default is null) return null;
        }
        return await GoAsync(workflow, values, from, his, now, arabic, ct, guessed: true).ConfigureAwait(false);
    }

    /// <summary>For the briefings: one approved report by its id, or null when it didn't work. Never one that changes something.</summary>
    public async Task<(string Say, IReadOnlyList<string> Titles)?> FetchAsync(string id, Dictionary<string, object?> values, bool arabic, CancellationToken ct)
    {
        if (registry.Find(id) is not { Permission: Automation.Anyone } w) return null;
        Fill(w, values, arabic);
        var r = await FetchedAsync(w, values, ct).ConfigureAwait(false);
        if (r.Outcome != RunOutcome.Answered || Tell(w, r) is not { Problem: null } told) { Ran?.Invoke(w, false, Tell(w, r).Say, r.Took); log?.Invoke($"Automation {id} for a briefing: {r.Outcome}{(r.Status > 0 ? $" (HTTP {r.Status})" : "")}."); return null; }
        return (told.Say, Items(r.Body as JsonObject).Select(i => i.Title).ToList());
    }

    private static List<Item> Items(JsonObject? body) =>
        (body?["items"] as JsonArray ?? []).OfType<JsonObject>().Take(10).Select(i => new Item(S(i, "title"), S(i, "text"), S(i, "source"), S(i, "date"), S(i, "link"))).Where(i => i.Title.Length > 0).ToList();
    private static string S(JsonObject i, string name) => Clean(i[name]?.ToString() ?? "");
    /// <summary>Who wrote it and when, so he can judge it himself, and where to read it.</summary>
    private static string From(Item i) => i.Source.Length == 0 ? "" : $" ({i.Source}{(DateTimeOffset.TryParse(i.Date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? $", {d.LocalDateTime.ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture)}" : "")}){(i.Link.StartsWith("https://", StringComparison.Ordinal) ? $"\n\n{i.Link}" : "")}";

    /// <summary>One he started on the app's list, where what will run was shown to him.</summary>
    public Task<AutomationReply> RunForPhoneAsync(Automation w, Dictionary<string, object?> values, CancellationToken ct)
    {
        Fill(w, values, false);
        return RunAsync(w, values, ct);
    }

    /// <summary>The whole answer of an approved report, for what JARVIS makes something of himself (research). Null when it didn't work.</summary>
    /// <param name="quietly">For a screen that refreshes itself: not in his automation history.</param>
    public async Task<JsonObject?> BodyAsync(string id, Dictionary<string, object?> values, bool arabic, CancellationToken ct, bool quietly = false)
    {
        if (registry.Find(id) is not { Permission: Automation.Anyone } w || w.Parameters.Any(p => values.TryGetValue(p.Name, out var v) && v is string s && !p.Fits(s))) return null;
        Fill(w, values, arabic);
        var r = await FetchedAsync(w, values, ct).ConfigureAwait(false);
        var told = Tell(w, r);
        if (!quietly) Ran?.Invoke(w, r.Outcome == RunOutcome.Answered, told.Say, r.Took);
        log?.Invoke($"Automation {id}: {r.Outcome}{(r.Status > 0 ? $" (HTTP {r.Status})" : "")} in {r.Took.TotalSeconds:0.00} seconds.");
        return r.Outcome == RunOutcome.Answered ? r.Body as JsonObject : null;
    }

    private static int Which(string n) => n.ToLowerInvariant() switch { "last" => -1, "first" or "one" or "1" or "1st" => 0, "second" or "two" or "2" or "2nd" => 1, "third" or "three" or "3" or "3rd" => 2, "fourth" or "four" or "4" or "4th" => 3, "fifth" or "five" or "5" or "5th" => 4, _ => 0 };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonNode> _places = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A city found once is sent along the next time, so "and tomorrow?" is about the very same place and nobody has to look it up again.
    /// A report that says itself it met passing trouble ("retry") is asked for once more; anything that could change something never is.
    /// </summary>
    private async Task<RunResult> FetchedAsync(Automation w, Dictionary<string, object?> values, CancellationToken ct)
    {
        var city = values.GetValueOrDefault("city") is string c ? $"{c}|{values.GetValueOrDefault("language")}" : null;
        var send = city is not null && _places.TryGetValue(city, out var place) ? new(values) { ["place"] = place.DeepClone() } : values;
        var r = await run(w, send, ct).ConfigureAwait(false);
        if (w.Permission == Automation.Anyone && r.Outcome == RunOutcome.Answered && r.Body?["retry"]?.ToString() == "true")
        {
            log?.Invoke($"Automation {w.Id}: passing trouble in {r.Took.TotalSeconds:0.00} seconds, asking once more.");
            r = await run(w, send, ct).ConfigureAwait(false);
        }
        if (city is not null && r.Outcome == RunOutcome.Answered && r.Body?["place"] is JsonObject found) _places[city] = found.DeepClone();
        return r;
    }

    private async Task<AutomationReply> RunAsync(Automation w, Dictionary<string, object?> values, CancellationToken ct)
    {
        var r = await FetchedAsync(w, values, ct).ConfigureAwait(false);
        _items = Items(r.Body as JsonObject);
        log?.Invoke($"Automation {w.Id}: {r.Outcome}{(r.Status > 0 ? $" (HTTP {r.Status})" : "")} in {r.Took.TotalSeconds:0.00} seconds, request {r.RequestId}.");
        var told = Tell(w, r);
        Ran?.Invoke(w, r.Outcome == RunOutcome.Answered, told.Private ? "" : told.Say, r.Took);
        return told;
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
        if (words.Length > 900) words = words[..900].TrimEnd() + "…";
        return (words.Length == 0 || words[^1] is '.' or '!' or '?' or '؟' or '…' ? words : words + ".", bad);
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
        s = Regex.Replace(ListenGate.StripName(s).Replace('’', '\''), @"\s+", " ").Trim().TrimEnd('.', '!', '?');
        s = Polite().Replace(s, "").Trim();
        return Regex.Replace(Regex.Replace(s, @"^(what|how|when|who) is\b", "$1's", RegexOptions.IgnoreCase), @"^whats\b", "what's", RegexOptions.IgnoreCase);
    }

    /// <summary>A choice in a phrase only fits one of its options, so "the weather in {city} {day}" can't mistake the end of a city for a day.</summary>
    private static Regex Pattern(string phrase, IReadOnlyList<AutomationParameter> parameters)
    {
        string Value(string name) => parameters.FirstOrDefault(p => p.Name == name) is { Type: "choice", Options: var o } ? string.Join('|', o.OrderByDescending(x => x.Length).Select(Regex.Escape)) : ".+?";
        var parts = Regex.Split(Tidy(phrase), @"(\{[a-z0-9_]+\})").Select(p => p.StartsWith('{') ? $"(?<{p[1..^1]}>{Value(p[1..^1])})" : Regex.Escape(p));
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
    [GeneratedRegex(@"^(?:and|what about|how about|and what about)\s+(?:in|for|on|the)?\s*(?<x>.{2,40})$", RegexOptions.IgnoreCase)]
    private static partial Regex AndNow();
    [GeneratedRegex(@"^(?:tell me |read me )?(?:more|details)(?: (?:about|on))? (?:the )?(?:number )?(?<n>first|second|third|fourth|fifth|last|1st|2nd|3rd|4th|5th|one|two|three|four|five|[1-5])(?: (?:one|story|headline|news))?$", RegexOptions.IgnoreCase)]
    private static partial Regex More();
    [GeneratedRegex(@"^(?:no|nope|nah|no thanks|no thank you|don't|leave it|never ?mind|cancel)[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex No();
    [GeneratedRegex(@"^(?:error|errored|fail(?:ed|ure|ing)?|down|unhealthy|disconnected|not connected|offline|unavailable|broken|bad)$", RegexOptions.IgnoreCase)]
    private static partial Regex BadWord();
}
