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
    public static ToolResult Done(string message, string? say = null) => new(true, message, say);
    public static ToolResult Fail(string message) => new(false, message);
}

public sealed record ToolParam(string Name, string Type, string Description, bool Required = true, IReadOnlyList<string>? Choices = null);

public sealed record ToolSpec(
    string Name,
    string Description,
    IReadOnlyList<ToolParam> Params,
    Risk Risk,
    Func<ToolArgs, CancellationToken, Task<ToolResult>> Handler,
    bool QuickAction = false)
{
    public JsonObject ToOllama()
    {
        var properties = new JsonObject();
        foreach (var p in Params)
        {
            var prop = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
            if (p.Choices is { Count: > 0 }) prop["enum"] = new JsonArray(p.Choices.Select(c => (JsonNode)c).ToArray());
            properties[p.Name] = prop;
        }
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Name,
                ["description"] = Description,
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
    private readonly Dictionary<string, ToolSpec> _tools = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ToolSpec> All => _tools.Values;

    public ToolRegistry Add(ToolSpec spec)
    {
        _tools[spec.Name] = spec;
        return this;
    }

    public ToolSpec? Get(string name) => _tools.GetValueOrDefault(name);

    public JsonArray ToOllama() => new(_tools.Values.Select(t => (JsonNode)t.ToOllama()).ToArray());

    /// <summary>Runs a tool. Unknown tools, missing arguments and exceptions become plain failures.</summary>
    public async Task<ToolResult> InvokeAsync(string name, JsonObject? arguments, CancellationToken ct)
    {
        if (!_tools.TryGetValue(name, out var spec)) return ToolResult.Fail($"There is no tool called {name}.");
        var args = new ToolArgs(arguments ?? []);
        var missing = spec.Params.Where(p => p.Required && args.Text(p.Name) is null).Select(p => p.Name).ToList();
        if (missing.Count > 0) return ToolResult.Fail($"{name} needs: {string.Join(", ", missing)}.");
        try
        {
            return await spec.Handler(args, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolResult.Fail($"{name} failed: {ex.Message}");
        }
    }
}

public sealed record AgentStep(string Tool, JsonObject Arguments, ToolResult Result);

public sealed record AgentReply(bool Ok, string Text, IReadOnlyList<AgentStep> Steps, string? Error = null);

/// <summary>
/// The model leads: it picks tools, JARVIS runs them and hands back the real results, and the model
/// answers from those results. A quick action that succeeded is confirmed in its own words at once.
/// </summary>
public sealed class Agent(IChatModel model, ToolRegistry tools, int maxRounds = 4, Action<AgentStep>? onStep = null)
{
    public async Task<AgentReply> RunAsync(List<ChatMessage> messages, JsonNode keepAlive, int maxTokens, CancellationToken ct)
    {
        var steps = new List<AgentStep>();
        var seen = new HashSet<string>();
        var toolList = tools.ToOllama();

        for (var round = 0; round < maxRounds; round++)
        {
            var answer = await model.AskAsync(messages, keepAlive, maxTokens, ct, toolList).ConfigureAwait(false);
            if (!answer.Ok) return new AgentReply(false, "", steps, answer.Error);
            if (answer.Calls.Count == 0) return new AgentReply(true, answer.Text, steps);

            messages.Add(new ChatMessage("assistant", answer.Text, answer.Calls));
            var says = new List<string>();
            var allQuick = true;
            foreach (var call in answer.Calls)
            {
                var key = call.Name + call.Arguments.ToJsonString();
                var result = seen.Add(key)
                    ? await tools.InvokeAsync(call.Name, call.Arguments, ct).ConfigureAwait(false)
                    : ToolResult.Fail("Already done in this request; don't repeat it.");
                var step = new AgentStep(call.Name, call.Arguments, result);
                steps.Add(step);
                onStep?.Invoke(step);
                messages.Add(new ChatMessage("tool", (result.Ok ? "" : "FAILED: ") + result.Message, ToolName: call.Name));
                var quick = tools.Get(call.Name)?.QuickAction == true && result.Ok && result.Say is not null;
                if (quick) says.Add(result.Say!);
                allQuick &= quick;
            }
            if (allQuick && says.Count > 0) return new AgentReply(true, string.Join(" ", says), steps);
        }

        // Out of rounds: one last answer from what was found, without more tools.
        var final = await model.AskAsync(messages, keepAlive, maxTokens, ct).ConfigureAwait(false);
        return final.Ok
            ? new AgentReply(true, final.Text, steps)
            : new AgentReply(false, "", steps, final.Error);
    }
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
