using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

public sealed record ChatMessage(string Role, string Content);

public sealed record ChatResult(bool Ok, string Text, string? Error = null);

/// <summary>Asks the local model through Ollama's /api/chat. Never calls anything off this PC.</summary>
public sealed partial class OllamaChat(HttpClient http, string model)
{
    public async Task<ChatResult> AskAsync(IReadOnlyList<ChatMessage> messages, JsonNode keepAlive, int maxTokens,
        CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
            ["stream"] = false,
            ["think"] = false,
            ["keep_alive"] = keepAlive.DeepClone(),
            ["options"] = new JsonObject { ["num_predict"] = maxTokens, ["temperature"] = 0.6 },
        };
        try
        {
            using var response = await http.PostAsJsonAsync("api/chat", payload, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new ChatResult(false, "", $"{model} isn't installed in Ollama.");
            if (!response.IsSuccessStatusCode)
                return new ChatResult(false, "", $"Ollama answered {(int)response.StatusCode}: {Short(body)}");
            var text = JsonNode.Parse(body)?["message"]?["content"]?.GetValue<string>() ?? "";
            text = CleanReply(text);
            return text.Length == 0
                ? new ChatResult(false, "", "the model gave an empty reply.")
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
public sealed class Conversation(string persona, int maxTurns, TimeSpan forgetAfter)
{
    private readonly List<ChatMessage> _history = [];
    private DateTime _lastTurn = DateTime.MinValue;

    public int Turns => _history.Count / 2;

    public IReadOnlyList<ChatMessage> Build(string userText, DateTime nowLocal, string situation)
    {
        if (nowLocal - _lastTurn > forgetAfter) _history.Clear();
        var clock = nowLocal.ToString("dddd d MMMM yyyy, h:mm tt", CultureInfo.InvariantCulture);
        var system = $"{persona.Trim()}\n\nCurrent local time (read from the PC clock): {clock}.\n{situation}";
        return [new ChatMessage("system", system), .. _history, new ChatMessage("user", userText)];
    }

    public void Record(string userText, string reply, DateTime nowLocal)
    {
        _history.Add(new ChatMessage("user", userText));
        _history.Add(new ChatMessage("assistant", reply));
        while (_history.Count > maxTurns * 2) _history.RemoveRange(0, 2);
        _lastTurn = nowLocal;
    }

    public void Forget() => _history.Clear();
}
