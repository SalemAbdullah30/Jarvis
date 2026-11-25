using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jarvis.Core.Config;

namespace Jarvis.Core.Hud;

public sealed record HttpRequestHead(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers)
{
    public int ContentLength => int.TryParse(Headers.GetValueOrDefault("content-length"), out var n) ? n : 0;

    public static HttpRequestHead? Parse(string head)
    {
        var lines = head.Replace("\r\n", "\n").Split('\n');
        var first = lines[0].Split(' ');
        if (first.Length < 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;
        var target = first[1];
        var path = target.Split('?', 2)[0];
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (target.Contains('?'))
            foreach (var pair in target.Split('?', 2)[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                query[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
            }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return new HttpRequestHead(first[0].ToUpperInvariant(), Uri.UnescapeDataString(path), query, headers);
    }
}

/// <summary>
/// Rules for the HUD's local server. It listens on 127.0.0.1 only; every API call must carry the
/// session key JARVIS put in the HUD's address (a custom header, which other web pages can't send
/// without a CORS preflight that is never granted), and the Host must be 127.0.0.1 (no DNS rebinding).
/// </summary>
public static class HudSecurity
{
    public const string KeyHeader = "X-Jarvis-Key";

    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static string? Check(HttpRequestHead request, int port, string key)
    {
        var host = request.Headers.GetValueOrDefault("Host", "");
        if (host != $"127.0.0.1:{port}" && host != $"localhost:{port}") return "wrong host";
        if (!request.Path.StartsWith("/api/", StringComparison.Ordinal)) return null; // static files are not secret
        var given = request.Headers.GetValueOrDefault(KeyHeader, "");
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(key)) ? null : "missing or wrong key";
    }

    /// <summary>Only plain files directly in the HUD folder, nothing outside it.</summary>
    public static string? StaticFile(string hudFolder, string path)
    {
        var name = path == "/" ? "index.html" : path.TrimStart('/');
        if (name.Length == 0 || name.Contains("..") || name.Contains('/') || name.Contains('\\') || name.Contains(':')) return null;
        var file = Path.Combine(hudFolder, name);
        return File.Exists(file) ? file : null;
    }

    public static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream",
    };

    public static byte[] Response(int status, string contentType, byte[] body)
    {
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Error" };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n" +
                   "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n" +
                   "Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:\r\n" +
                   "Connection: close\r\n\r\n";
        return [.. Encoding.ASCII.GetBytes(head), .. body];
    }

    public static byte[] Json(int status, JsonNode body) =>
        Response(status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(body.ToJsonString()));
}

/// <summary>
/// Settings changed in the HUD go to config/user-settings.json, layered over config/jarvis.json, so
/// the commented jarvis.json is never rewritten. Delete user-settings.json to go back to it.
/// </summary>
public static class ConfigLayers
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static JarvisConfig Load(string mainFile, string overlayFile, out List<string> problems)
    {
        problems = [];
        JsonNode merged = new JsonObject();
        foreach (var (file, label) in new[] { (mainFile, "config/jarvis.json"), (overlayFile, "config/user-settings.json") })
        {
            if (!File.Exists(file))
            {
                if (label == "config/jarvis.json") problems.Add($"No config at {file}; using defaults.");
                continue;
            }
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file), documentOptions: Lenient);
                if (node is JsonObject obj) merged = Merge(merged, obj);
            }
            catch (JsonException ex)
            {
                problems.Add($"{label} could not be read (line {ex.LineNumber + 1}): {ex.Message}. It was skipped.");
            }
        }
        try
        {
            return merged.Deserialize<JarvisConfig>(JarvisConfig.JsonOptions) ?? new JarvisConfig();
        }
        catch (JsonException ex)
        {
            problems.Add($"Settings have a wrong value: {ex.Message}. Using defaults.");
            return new JarvisConfig();
        }
    }

    /// <summary>Objects merge key by key; anything else (values, lists) is replaced.</summary>
    public static JsonNode Merge(JsonNode baseNode, JsonNode overlay)
    {
        if (baseNode is not JsonObject b || overlay is not JsonObject o) return overlay.DeepClone();
        var result = (JsonObject)b.DeepClone();
        foreach (var (key, value) in o)
            result[key] = value is null ? null : result[key] is { } existing ? Merge(existing, value) : value.DeepClone();
        return result;
    }

    /// <summary>Saves HUD changes on top of what's already in user-settings.json.</summary>
    public static void SaveOverlay(string overlayFile, JsonObject changes)
    {
        JsonNode current = new JsonObject();
        if (File.Exists(overlayFile))
        {
            try
            {
                current = JsonNode.Parse(File.ReadAllText(overlayFile), documentOptions: Lenient) ?? new JsonObject();
            }
            catch (JsonException)
            {
                current = new JsonObject();
            }
        }
        var merged = Merge(current, changes);
        Directory.CreateDirectory(Path.GetDirectoryName(overlayFile)!);
        File.WriteAllText(overlayFile, merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Checks the changes as they would be after saving, before anything is written.</summary>
    public static IReadOnlyList<string> Preview(string mainFile, string overlayFile, JsonObject changes)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"jarvis-preview-{Guid.NewGuid():N}.json");
        try
        {
            if (File.Exists(overlayFile)) File.Copy(overlayFile, temp);
            SaveOverlay(temp, changes);
            var config = Load(mainFile, temp, out var problems);
            return [.. problems, .. config.Validate()];
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
