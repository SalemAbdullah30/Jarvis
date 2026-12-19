using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Modes;

namespace Jarvis.Core.Model;

/// <summary>A result that says what really happened, never a guess.</summary>
public sealed record ModelResult(bool Ok, string Message);

public interface IModelServer
{
    /// <summary>true/false, or null when the server could not be reached.</summary>
    Task<bool?> IsLoadedAsync(string model, CancellationToken ct = default);
    Task<ModelResult> UnloadAsync(string model, CancellationToken ct = default);
    /// <summary>keepAlive: seconds (-1 = forever) or a duration such as "10m".</summary>
    Task<ModelResult> LoadAsync(string model, JsonNode keepAlive, CancellationToken ct = default);
}

/// <summary>Talks to the Ollama server already on the owner's PC. Never downloads a model.</summary>
/// <param name="contextTokens">The context size chat requests use. A load must ask for the same size: Ollama
/// reloads the whole model when a request's num_ctx differs from the loaded one (5-7 s each time).</param>
public sealed class OllamaServer(HttpClient http, int contextTokens = 0) : IModelServer
{
    public async Task<bool?> IsLoadedAsync(string model, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync("api/ps", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var wanted = WithTag(model);
            return body?["models"] is JsonArray models && models.Any(m =>
                string.Equals(WithTag(m?["name"]?.GetValue<string>()), wanted, StringComparison.OrdinalIgnoreCase)
                || string.Equals(WithTag(m?["model"]?.GetValue<string>()), wanted, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public Task<ModelResult> UnloadAsync(string model, CancellationToken ct = default) =>
        SendAsync(model, JsonValue.Create(0), $"Unloaded {model} from video memory.", ct);

    /// <summary>Models installed in Ollama (names only), or null if Ollama isn't reachable.</summary>
    public async Task<IReadOnlyList<string>?> InstalledAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync("api/tags", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            return (body?["models"] as JsonArray ?? []).Select(m => m?["name"]?.GetValue<string>()).OfType<string>().OrderBy(n => n).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public Task<ModelResult> LoadAsync(string model, JsonNode keepAlive, CancellationToken ct = default) =>
        SendAsync(model, keepAlive, $"Loaded {model} into video memory.", ct);

    private async Task<ModelResult> SendAsync(string model, JsonNode keepAlive, string success, CancellationToken ct)
    {
        var payload = new JsonObject { ["model"] = model, ["keep_alive"] = keepAlive.DeepClone() };
        if (contextTokens > 0) payload["options"] = new JsonObject { ["num_ctx"] = contextTokens };
        try
        {
            using var response = await http.PostAsJsonAsync("api/generate", payload, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return new ModelResult(true, success);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new ModelResult(false, $"Ollama answered {(int)response.StatusCode}: {Trim(text)}");
        }
        catch (HttpRequestException)
        {
            return new ModelResult(false, "Ollama isn't running, so there was nothing to load or unload.");
        }
        catch (TaskCanceledException)
        {
            return new ModelResult(false, "Ollama didn't answer in time.");
        }
    }

    public static string? WithTag(string? model) =>
        model is null ? null : model.Contains(':') ? model : model + ":latest";

    private static string Trim(string text) => text.Length > 200 ? text[..200] + "…" : text;
}

/// <summary>Applies a mode's model rule: unload for gaming/standby, keep warm for normal, preload for maximum AI.</summary>
public sealed class ModelCoordinator(IModelServer server, string model, int keepWarmMinutes)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Model => model;

    /// <summary>
    /// The model runs on the home server (brain), not on this PC: it takes nothing from a game, so gaming and standby
    /// don't unload it, and every request keeps it warm there.
    /// </summary>
    public bool OnServer { get; init; }

    /// <summary>The keep_alive value a request should carry in this mode (used once replies are wired in).</summary>
    public JsonNode KeepAliveFor(ModePolicy policy) => OnServer ? JsonValue.Create($"{keepWarmMinutes}m") : policy.Model switch
    {
        ModelResidency.OnDemand => JsonValue.Create(0),
        ModelResidency.KeepWarm => JsonValue.Create($"{keepWarmMinutes}m"),
        _ => JsonValue.Create(-1),
    };

    public async Task<ModelResult> ApplyAsync(ModePolicy policy, CancellationToken ct = default)
    {
        if (OnServer) return new ModelResult(true, $"{model} runs on the home server; nothing to load or unload on this PC.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            switch (policy.Model)
            {
                case ModelResidency.OnDemand:
                    var loaded = await server.IsLoadedAsync(model, ct).ConfigureAwait(false);
                    if (loaded is null) return new ModelResult(false, "Couldn't reach Ollama to check the model; nothing changed.");
                    if (loaded == false) return new ModelResult(true, $"{model} is not in video memory.");
                    return await server.UnloadAsync(model, ct).ConfigureAwait(false);
                case ModelResidency.KeepWarm:
                    return new ModelResult(true, $"{model} loads on first use and stays warm for {keepWarmMinutes} min.");
                default:
                    return await server.LoadAsync(model, JsonValue.Create(-1), ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private DateTime _warmedAt = DateTime.MinValue;

    /// <summary>
    /// Starts loading the model while the owner is still talking, so a cold model (unused for a while) is ready
    /// by the time his words are. Not while gaming: plain commands there never need the model.
    /// </summary>
    public void Warm(ModePolicy policy, DateTime now)
    {
        if (policy.Model == ModelResidency.OnDemand || now - _warmedAt < TimeSpan.FromSeconds(45)) return;
        _warmedAt = now;
        _ = server.LoadAsync(model, KeepAliveFor(policy));
    }
}
