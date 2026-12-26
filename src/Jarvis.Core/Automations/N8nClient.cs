using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Automations;

public enum RunOutcome
{
    /// <summary>The workflow ran and answered (with what's in Body).</summary>
    Answered,
    /// <summary>n8n took the request but answers before the workflow is done: whether it worked isn't known.</summary>
    Started,
    /// <summary>The workflow ran and stopped with an error.</summary>
    Failed,
    /// <summary>n8n doesn't accept JARVIS's key.</summary>
    Refused,
    /// <summary>n8n runs, but there's no published workflow at that path.</summary>
    NotPublished,
    /// <summary>Nothing answers, or n8n is still starting. The workflow didn't run.</summary>
    Unavailable,
    /// <summary>No answer in time, or the connection broke off: it may have run.</summary>
    TimedOut,
    BrokeOff,
    /// <summary>An answer that isn't what a workflow gives.</summary>
    Unreadable,
    /// <summary>JARVIS has no key of his own here yet, so nothing was sent.</summary>
    NoKey,
}

/// <param name="RequestId">Sent along, so a run in n8n can be matched to a line in JARVIS's log.</param>
public sealed record RunResult(RunOutcome Outcome, JsonNode? Body, int Status, TimeSpan Took, string RequestId);

/// <summary>
/// Runs an approved workflow in n8n on this machine through its webhook. One request, never repeated by itself (a workflow may have
/// done its work before the answer got lost), no proxy, no redirects, so the key can't end up elsewhere. The key is read for each
/// request and is in no result, message or exception that leaves here.
/// </summary>
public sealed class N8nClient(string url, Func<string?> key, HttpMessageHandler? handler = null) : IDisposable
{
    public const string KeyHeader = "X-Jarvis-Key";
    public const string RequestId = "request_id";
    private const int MaxAnswer = 64 * 1024;

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(3) })
    { BaseAddress = new Uri(url.TrimEnd('/') + "/"), Timeout = Timeout.InfiniteTimeSpan };

    public async Task<RunResult> RunAsync(Automation workflow, IReadOnlyDictionary<string, object?> parameters, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var id = Guid.NewGuid().ToString("N")[..12];
        RunResult Is(RunOutcome outcome, int status = 0, JsonNode? body = null) => new(outcome, body, status, clock.Elapsed, id);

        if (key() is not { Length: >= 32 } secret) return Is(RunOutcome.NoKey);
        var send = new JsonObject { [RequestId] = id };
        foreach (var (name, value) in parameters) send[name] = JsonSerializer.SerializeToNode(value);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(workflow.TimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "webhook/" + workflow.Path) { Content = new StringContent(send.ToJsonString(), Encoding.UTF8, "application/json") };
            request.Headers.ConnectionClose = true; // a kept connection that has gone stale would be retried behind our back
            if (!request.Headers.TryAddWithoutValidation(KeyHeader, secret)) return Is(RunOutcome.NoKey);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return Is(RunOutcome.Refused, status);
            if (response.StatusCode == HttpStatusCode.NotFound) return Is(RunOutcome.NotPublished, status);
            if (response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable) return Is(RunOutcome.Unavailable, status);
            if (status >= 500) return Is(RunOutcome.Failed, status);
            if (!response.IsSuccessStatusCode) return Is(RunOutcome.Unreadable, status);

            if (await ReadAsync(response, limit.Token).ConfigureAwait(false) is not { } text) return Is(RunOutcome.Unreadable, status);
            // A workflow that sends back what it was sent must not make the key something to say or to log.
            text = text.Replace(secret, "(hidden)", StringComparison.OrdinalIgnoreCase);
            JsonNode? body;
            try { body = JsonNode.Parse(text); }
            catch (JsonException) { return Is(RunOutcome.Unreadable, status); }
            if (body is JsonArray many) body = many.Count > 0 ? many[0] : null;
            if (body is not JsonObject answer) return Is(RunOutcome.Unreadable, status);
            // n8n's own words when a webhook answers "immediately".
            var early = answer.Count == 1 && answer["message"] is JsonValue m && m.TryGetValue<string>(out var words) && words == "Workflow was started";
            return Is(early ? RunOutcome.Started : RunOutcome.Answered, status, answer);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Is(RunOutcome.TimedOut); }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) { return Is(RunOutcome.Unavailable); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { return Is(RunOutcome.BrokeOff); }
    }

    private static async Task<string?> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[MaxAnswer + 1];
        var got = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return got > MaxAnswer ? null : Encoding.UTF8.GetString(buffer, 0, got);
    }

    public void Dispose() => _http.Dispose();
}
