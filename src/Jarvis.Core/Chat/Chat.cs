using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>One message. Assistant messages may carry tool calls; tool messages name their tool.</summary>
public sealed record ChatMessage(string Role, string Content, IReadOnlyList<ToolCall>? ToolCalls = null, string? ToolName = null,
    IReadOnlyList<string>? Images = null)
{
    public JsonObject ToJson()
    {
        var json = new JsonObject { ["role"] = Role, ["content"] = Content };
        if (Images is { Count: > 0 }) json["images"] = new JsonArray(Images.Select(i => (JsonNode)i).ToArray());
        if (ToolCalls is { Count: > 0 })
            json["tool_calls"] = new JsonArray(ToolCalls.Select(c => (JsonNode)new JsonObject
            {
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments.DeepClone() },
            }).ToArray());
        if (ToolName is not null) json["tool_name"] = ToolName;
        return json;
    }
}

public sealed record ToolCall(string Name, JsonObject Arguments);

public sealed record ChatResult(bool Ok, string Text, string? Error = null, IReadOnlyList<ToolCall>? ToolCalls = null)
{
    public IReadOnlyList<ToolCall> Calls => ToolCalls ?? [];
}

public interface IChatModel
{
    /// <param name="think">Let the model think before answering (slower, more careful). Null: the model's default.</param>
    Task<ChatResult> AskAsync(IReadOnlyList<ChatMessage> messages, JsonNode keepAlive, int maxTokens,
        CancellationToken ct = default, JsonArray? tools = null, bool? think = null, double? temperature = null);
}

/// <summary>Asks the local model through Ollama's /api/chat. Never calls anything off this PC.</summary>
public sealed partial class OllamaChat(HttpClient http, string model, bool? defaultThink = false, int contextTokens = 12288) : IChatModel
{
    /// <summary>How many tokens the last prompt used (Ollama's prompt_eval_count), to spot an over-full context.</summary>
    public int LastPromptTokens { get; private set; }
    public int ContextTokens => contextTokens;

    /// <summary>
    /// When the answer comes back empty but the model wrote its reasoning (some vision models think even when asked not
    /// to, and run out of room before answering), use the reasoning instead. Only for screen reading, where the answer
    /// lines are picked out of the text; never for anything spoken as is.
    /// </summary>
    public bool ReasoningWhenEmpty { get; init; }

    /// <summary>Why the last reply was empty, for the log: why Ollama stopped, how many tokens went in and came out.</summary>
    public string LastEmptyDetail { get; private set; } = "";

    public async Task<ChatResult> AskAsync(IReadOnlyList<ChatMessage> messages, JsonNode keepAlive, int maxTokens,
        CancellationToken ct = default, JsonArray? tools = null, bool? think = null, double? temperature = null)
    {
        var result = await AskOnceAsync(messages, keepAlive, maxTokens, ct, tools, think, temperature).ConfigureAwait(false);
        // An empty reply is often the model repeating itself at low temperature: one retry, a little warmer.
        if (!result.Ok && result.Error == EmptyReply && !ct.IsCancellationRequested)
            // Thinking can use up the whole reply budget and leave nothing to say, so the retry turns it off.
            result = await AskOnceAsync(messages, keepAlive, maxTokens, ct, tools, think: false, 0.7).ConfigureAwait(false);
        return result;
    }

    private const string EmptyReply = "the model gave an empty reply.";

    private async Task<ChatResult> AskOnceAsync(IReadOnlyList<ChatMessage> messages, JsonNode keepAlive, int maxTokens,
        CancellationToken ct, JsonArray? tools, bool? think, double? temperature)
    {
        var useThink = think ?? defaultThink;
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m.ToJson()).ToArray()),
            ["stream"] = false,
            ["keep_alive"] = keepAlive.DeepClone(),
            ["options"] = new JsonObject { ["num_predict"] = maxTokens, ["temperature"] = temperature ?? 0.2, ["num_ctx"] = contextTokens },
        };
        if (tools is { Count: > 0 }) payload["tools"] = tools.DeepClone();
        if (useThink is not null) payload["think"] = useThink.Value;
        try
        {
            using var response = await http.PostAsJsonAsync("api/chat", payload, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new ChatResult(false, "", $"{model} isn't installed in Ollama.");
            if (!response.IsSuccessStatusCode)
                return new ChatResult(false, "", $"Ollama answered {(int)response.StatusCode}: {Short(body)}");
            var root = JsonNode.Parse(body);
            if (root?["prompt_eval_count"] is JsonValue pc && pc.TryGetValue<int>(out var promptTokens)) LastPromptTokens = promptTokens;
            var message = root?["message"];
            var text = CleanReply(message?["content"]?.GetValue<string>() ?? "");
            var calls = ParseToolCalls(message?["tool_calls"] as JsonArray);
            if (calls.Count > 0) return new ChatResult(true, text, null, calls);
            if (tools is { Count: > 0 } && ToolCallText.Extract(text) is { Calls.Count: > 0 } written)
            {
                // A call written out as text (9 Dec: spoken aloud as JSON): made for real when it's one he was offered.
                var offered = tools.Select(t => t?["function"]?["name"]?.GetValue<string>()).Where(n => n is not null).ToHashSet(StringComparer.Ordinal);
                var real = written.Calls.Where(c => offered.Contains(c.Name)).ToList();
                if (real.Count > 0) return new ChatResult(true, written.Words, null, real);
                text = written.Words; // a tool he wasn't offered: the words only, never the JSON
            }
            if (text.Length == 0)
            {
                var thinking = message?["thinking"]?.GetValue<string>() ?? "";
                LastEmptyDetail = $"stopped: {root?["done_reason"]?.ToString() ?? "?"}, prompt {root?["prompt_eval_count"]?.ToString() ?? "?"} tokens of {contextTokens}, " +
                                  $"reply {root?["eval_count"]?.ToString() ?? "?"} tokens, reasoning {thinking.Length} characters";
                if (ReasoningWhenEmpty && thinking.Trim().Length > 0) return new ChatResult(true, thinking.Trim());
            }
            return text.Length == 0
                ? new ChatResult(false, "", EmptyReply)
                : new ChatResult(true, text);
        }
        catch (HttpRequestException)
        {
            return new ChatResult(false, "", "Ollama isn't running.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ChatResult(false, "", "the model took too long to answer.");
        }
        catch (JsonException)
        {
            return new ChatResult(false, "", "Ollama sent back something that isn't JSON.");
        }
    }

    /// <summary>
    /// Has Ollama load the model, and nothing else; a moment when it's loaded already. Ollama doesn't notice a cancelled request while it
    /// loads, and then answers it in full with the next one waiting (25 Dec: 20 seconds for "the capital of France").
    /// </summary>
    public async Task LoadAsync(JsonNode keepAlive, CancellationToken ct)
    {
        var payload = new JsonObject { ["model"] = model, ["stream"] = false, ["keep_alive"] = keepAlive.DeepClone(), ["options"] = new JsonObject { ["num_ctx"] = contextTokens } };
        try { using var _ = await http.PostAsJsonAsync("api/generate", payload, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested) { } // the question itself will say so
    }

    /// <summary>A short question whose answer must fit a JSON schema (Ollama keeps the model to it). Null when there's no answer.</summary>
    public async Task<string?> AskJsonAsync(string system, string user, JsonObject schema, JsonNode keepAlive, int maxTokens, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["model"] = model, ["stream"] = false, ["think"] = false, ["keep_alive"] = keepAlive.DeepClone(), ["format"] = schema.DeepClone(),
            ["messages"] = new JsonArray(new ChatMessage("system", system).ToJson(), new ChatMessage("user", user).ToJson()),
            ["options"] = new JsonObject { ["num_predict"] = maxTokens, ["temperature"] = 0, ["num_ctx"] = contextTokens },
        };
        try
        {
            using var response = await http.PostAsJsonAsync("api/chat", payload, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false))?["message"]?["content"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public static IReadOnlyList<ToolCall> ParseToolCalls(JsonArray? calls)
    {
        if (calls is null) return [];
        var result = new List<ToolCall>();
        foreach (var call in calls)
        {
            var function = call?["function"];
            var name = function?["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var args = function?["arguments"] switch
            {
                JsonObject o => (JsonObject)o.DeepClone(),
                JsonValue v when v.TryGetValue<string>(out var text) => TryParseObject(text),
                _ => new JsonObject(),
            };
            result.Add(new ToolCall(name, args));
        }
        return result;
    }

    private static JsonObject TryParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    /// <summary>Drops any thinking block and markdown symbols, since the reply will be read aloud.</summary>
    public static string CleanReply(string text)
    {
        text = Think().Replace(text, "");
        text = text.Replace("**", "").Replace("__", "").Replace("`", "");
        text = Bullets().Replace(text, "");
        return Spaces().Replace(text, " ").Trim();
    }

    private static string Short(string text) => text.Length > 200 ? text[..200] + "…" : text;

    [GeneratedRegex(@"<think>.*?(</think>|$)", RegexOptions.Singleline)]
    private static partial Regex Think();

    [GeneratedRegex(@"(?m)^\s*(#+|[-*•]|\d+\.)\s+")]
    private static partial Regex Bullets();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>
/// Short-term memory for follow-ups ("and the other one?"). Forgets after a few quiet minutes, so an
/// old topic never leaks into a new request. Every turn carries the real time read from the clock.
/// </summary>
public sealed partial class Conversation(string persona, int maxTurns, TimeSpan forgetAfter)
{
    private const int MaxToolTextInHistory = 400;
    private readonly List<List<ChatMessage>> _turns = [];
    private DateTime _lastTurn = DateTime.MinValue;
    private bool _lastWasChat;

    public int Turns => _turns.Count;

    /// <summary>Every finished turn (what the owner said, what JARVIS said, when): kept in the history he can ask about later.</summary>
    public event Action<string, string, DateTime>? Recorded;

    /// <param name="steady">Only the date is in the instructions; the time goes with a request that's about time. The instructions then stay word for word the same, so the
    /// model keeps them as read. (With every request, a small model drags the date into its answer.) On a processor without a graphics card, reading them again every new minute took 5 to 14 seconds.</param>
    public IReadOnlyList<ChatMessage> Build(string userText, DateTime nowLocal, string situation, bool steady = false)
    {
        // A command's context goes stale fast; a conversation is kept longer (three times as long), so
        // "and what about tomorrow?" after a pause still means something.
        if (nowLocal - _lastTurn > (_lastWasChat ? forgetAfter * 3 : forgetAfter)) _turns.Clear();
        var clock = nowLocal.ToString("dddd d MMMM yyyy, h:mm tt", CultureInfo.InvariantCulture);
        if (steady) return [new ChatMessage("system", Jarvis.Core.Config.Owner.Fill($"{persona.Trim()}\n\nToday is {nowLocal.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture)}.\n{situation}")), .. _turns.SelectMany(t => t),
            new ChatMessage("user", AboutTime().IsMatch(userText) ? $"(The clock says {nowLocal.ToString("h:mm tt", CultureInfo.InvariantCulture)}.)\n{userText}" : userText)];
        var system = $"{persona.Trim()}\n\nCurrent local time (read from the PC clock): {clock}.\n{situation}";
        return [new ChatMessage("system", Jarvis.Core.Config.Owner.Fill(system)), .. _turns.SelectMany(t => t), new ChatMessage("user", userText)];
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:time|clock|now|tonight|morning|afternoon|evening|late|early|midnight|noon|until|hours? (?:left|ago|from))\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex AboutTime();

    /// <summary>
    /// Keeps the whole turn, tool calls and their real results included. A small model copies what it
    /// sees: if history held only "Opening Brave." it would learn to claim actions without doing them.
    /// </summary>
    public void Record(string userText, string reply, DateTime nowLocal, IEnumerable<ChatMessage>? toolTrace = null, bool chat = false)
    {
        _lastWasChat = chat;
        var turn = new List<ChatMessage> { new("user", userText) };
        foreach (var m in toolTrace ?? [])
            turn.Add(m.Role == "tool" && m.Content.Length > MaxToolTextInHistory ? m with { Content = m.Content[..MaxToolTextInHistory] + "…" } : m);
        turn.Add(new ChatMessage("assistant", reply));
        _turns.Add(turn);
        while (_turns.Count > maxTurns) _turns.RemoveAt(0);
        _lastTurn = nowLocal;
        Recorded?.Invoke(userText, reply, nowLocal);
    }

    public void Forget() => _turns.Clear();
}
