using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Config;
using Jarvis.Core.Files;
using Jarvis.Core.Tools;

namespace Jarvis.Core.Mcp;

/// <summary>
/// One MCP tool server the owner chose to plug in (config\mcp.json). JARVIS starts it hidden, lists its
/// tools and offers them to the model next to his own. Nothing is started that isn't in the file.
/// </summary>
public sealed class McpServerConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>The program: "npx", "uvx", "node", "docker" or a full path to an .exe.</summary>
    public string Command { get; set; } = "";
    public List<string> Args { get; set; } = [];
    /// <summary>Environment for the server only (tokens go here; the file is git-ignored and never logged).</summary>
    public Dictionary<string, string> Env { get; set; } = [];
    public string? Cwd { get; set; }
    /// <summary>Extra words that make its tools show up, as a regex ("issues?|pull requests?|repos?").</summary>
    public string? Words { get; set; }
    /// <summary>Tool names to leave out.</summary>
    public List<string> Block { get; set; } = [];
    /// <summary>Tool names let through even though their description mentions the mouse or keyboard (never click/type tools).</summary>
    public List<string> Allow { get; set; } = [];
    /// <summary>True: tools that change things run without asking first. False (default): JARVIS asks for a yes.</summary>
    public bool Trusted { get; set; }
}

public sealed class McpConfig
{
    public Dictionary<string, McpServerConfig> Servers { get; set; } = [];

    /// <summary>The file, or no servers plus a plain reason when it's broken. A missing file means none, no problem.</summary>
    public static McpConfig Load(string file, out string? problem)
    {
        problem = null;
        if (!File.Exists(file)) return new McpConfig();
        try
        {
            return Parse(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            problem = $"{Path.GetFileName(file)} couldn't be read: {ex.Message}";
            return new McpConfig();
        }
    }

    public static McpConfig Parse(string json) =>
        JsonSerializer.Deserialize<McpConfig>(json, JarvisConfig.JsonOptions) ?? new McpConfig();
}

/// <summary>ReadOnly: the server's own readOnlyHint (true/false), or null when it didn't say.</summary>
public sealed record McpTool(string Server, string Name, string Description, JsonObject InputSchema, bool? ReadOnly = null);

/// <summary>A message from a server, sorted by what it is.</summary>
public abstract record McpMessage
{
    public sealed record Response(long Id, JsonObject? Result, string? Error) : McpMessage;
    public sealed record Request(JsonNode Id, string Method) : McpMessage;
    public sealed record Notice(string Method) : McpMessage;
    public sealed record Junk(string Line) : McpMessage;
}

/// <summary>
/// The Model Context Protocol over stdio: JSON-RPC 2.0, one message per line. Only what a client
/// needs: the handshake, tools/list (with paging), tools/call, and polite answers to the server's own
/// requests (ping yes, everything else "not supported").
/// </summary>
public static partial class McpProtocol
{
    public const string Version = "2025-11-25";

    public static string Request(long id, string method, JsonObject? parameters = null)
    {
        var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null) o["params"] = parameters;
        return o.ToJsonString();
    }

    public static string Notification(string method) => new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method }.ToJsonString();

    public static string Reply(JsonNode id, JsonObject result) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString();

    public static string ReplyError(JsonNode id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();

    public static JsonObject Initialize(string version) => new()
    {
        ["protocolVersion"] = Version,
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = new JsonObject { ["name"] = "jarvis", ["title"] = "JARVIS", ["version"] = version },
    };

    public static JsonObject ListTools(string? cursor) => cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor };

    public static JsonObject CallTool(string name, JsonObject arguments) => new() { ["name"] = name, ["arguments"] = arguments.DeepClone() };

    public static McpMessage Parse(string line)
    {
        JsonObject? o;
        try
        {
            o = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return new McpMessage.Junk(line);
        }
        if (o is null) return new McpMessage.Junk(line);
        var method = o["method"] is JsonValue m && m.TryGetValue<string>(out var ms) ? ms : null;
        var id = o["id"];
        if (method is not null)
            return id is null ? new McpMessage.Notice(method) : new McpMessage.Request(id, method);
        if (id is JsonValue v && (v.TryGetValue<long>(out var n) || (v.TryGetValue<string>(out var s) && long.TryParse(s, out n))))
        {
            var error = o["error"] is JsonObject e ? (e["message"]?.ToString() ?? "error") + (e["code"] is { } c ? $" ({c})" : "") : null;
            return new McpMessage.Response(n, o["result"] as JsonObject, error);
        }
        return new McpMessage.Junk(line);
    }

    public static (List<McpTool> Tools, string? NextCursor) ParseTools(string server, JsonObject result)
    {
        var tools = new List<McpTool>();
        foreach (var node in result["tools"] as JsonArray ?? [])
        {
            if (node is not JsonObject t || t["name"]?.ToString() is not { Length: > 0 } name) continue;
            var description = t["description"]?.ToString() ?? t["title"]?.ToString() ?? "";
            var schema = t["inputSchema"] as JsonObject ?? new JsonObject { ["type"] = "object" };
            var notes = t["annotations"] as JsonObject;
            bool? readOnly = notes?["destructiveHint"] is JsonValue d && d.TryGetValue<bool>(out var destructive) && destructive ? false
                : notes?["readOnlyHint"] is JsonValue r && r.TryGetValue<bool>(out var ro) ? ro : null;
            tools.Add(new McpTool(server, name, description.Trim(), (JsonObject)schema.DeepClone(), readOnly));
        }
        var next = result["nextCursor"]?.ToString();
        return (tools, string.IsNullOrEmpty(next) ? null : next);
    }

    /// <summary>The text of a tools/call result (images and files named, not sent). Long results are cut.</summary>
    public static (bool IsError, string Text) ParseCallResult(JsonObject result, int max = 6000)
    {
        var parts = new List<string>();
        foreach (var node in result["content"] as JsonArray ?? [])
        {
            if (node is not JsonObject c) continue;
            switch (c["type"]?.ToString())
            {
                case "text": parts.Add(c["text"]?.ToString() ?? ""); break;
                case "image": parts.Add("[an image]"); break;
                case "audio": parts.Add("[audio]"); break;
                case "resource_link": parts.Add($"[link: {c["name"] ?? c["uri"]}]"); break;
                case "resource":
                    var r = c["resource"] as JsonObject;
                    parts.Add(r?["text"]?.ToString() ?? $"[file: {r?["uri"]}]");
                    break;
            }
        }
        if (parts.Count == 0 && result["structuredContent"] is { } structured) parts.Add(structured.ToJsonString());
        var text = string.Join("\n", parts.Where(p => p.Length > 0)).Trim();
        if (text.Length > max) text = text[..max] + $"\n… (cut; {text.Length - max} more characters)";
        return (result["isError"]?.GetValue<bool>() == true, text.Length == 0 ? "(no text)" : text);
    }

    /// <summary>"github" + "list_issues" → "mcp_github_list_issues" (letters, digits and _ only, at most 64).</summary>
    public static string ToolName(string server, string tool)
    {
        var name = "mcp_" + Slug(server) + "_" + Slug(tool);
        return name.Length <= 64 ? name : name[..64];
    }

    private static string Slug(string s) => NonWord().Replace(s.ToLowerInvariant(), "_").Trim('_');

    /// <summary>The top-level arguments, for the "needs: …" check. The full schema still goes to the model.</summary>
    public static IReadOnlyList<ToolParam> Params(JsonObject schema)
    {
        var required = (schema["required"] as JsonArray ?? []).Select(n => n?.ToString()).Where(n => n is not null).ToHashSet();
        var list = new List<ToolParam>();
        foreach (var (name, node) in schema["properties"] as JsonObject ?? [])
        {
            var p = node as JsonObject;
            var type = p?["type"] is JsonValue tv && tv.TryGetValue<string>(out var ts) ? ts : "string";
            list.Add(new ToolParam(name, type, p?["description"]?.ToString() ?? name, required.Contains(name)));
        }
        return list;
    }

    /// <summary>The schema the model gets: the server's own, made safe for a small model (no $schema, always an object).</summary>
    public static JsonObject ModelSchema(JsonObject schema)
    {
        var copy = (JsonObject)schema.DeepClone();
        copy.Remove("$schema");
        copy["type"] = "object";
        copy["properties"] ??= new JsonObject();
        return copy;
    }

    /// <summary>The words in a tool's name and its server's, for picking tools by what the owner says.</summary>
    public static IReadOnlyList<string> Words(McpTool tool) =>
        NonWord().Split(Camel().Replace(tool.Server + " " + tool.Name, "$1 $2").ToLowerInvariant())
            .Where(w => w.Length >= 3 && !Common.Contains(w)).Distinct().ToList();

    private static readonly HashSet<string> Common = ["get", "set", "list", "the", "tool", "for", "and", "new", "all", "mcp", "server", "with", "from", "info", "data"];

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex Camel();
}

/// <summary>
/// What JARVIS lets an MCP server do. the owner's rule holds for plugged-in tools too: nothing that moves
/// the mouse, presses keys or clicks. Tools that change things wait for his yes unless he marked the
/// server trusted, and no tool gets a path JARVIS itself wouldn't touch.
/// </summary>
public static partial class McpSafety
{
    /// <summary>Why a tool is left out, or null when it may be offered.</summary>
    public static string? Refusal(McpTool tool, McpServerConfig server)
    {
        if (server.Block.Contains(tool.Name, StringComparer.OrdinalIgnoreCase)) return "blocked in mcp.json";
        var words = NameWords(tool.Name);
        if (words.Any(InputWords.Contains)) return "it would use the mouse or keyboard";
        if (!server.Allow.Contains(tool.Name, StringComparer.OrdinalIgnoreCase) && InputDescription().IsMatch(tool.Description))
            return "its description says it uses the mouse or keyboard (add it to \"allow\" if that's wrong)";
        return null;
    }

    /// <summary>The server's own hint decides when it gave one; otherwise the words in the name ("create_issue" changes things).</summary>
    public static Risk RiskOf(McpTool tool) => tool.ReadOnly switch
    {
        true => Risk.Read,
        false => Risk.Change,
        null => NameWords(tool.Name).Any(ChangeWords.Contains) ? Risk.Change : Risk.Read,
    };

    /// <summary>A string argument that names a protected or secret path, as a reason; otherwise null.</summary>
    public static string? ArgumentProblem(JsonNode? args, string jarvisRoot, bool changes)
    {
        foreach (var s in Strings(args))
        {
            if (!LooksLikePath(s)) continue;
            if (ProtectedPaths.SecretReason(s) is { } secret) return $"{s}: {secret}";
            if (changes && ProtectedPaths.ChangeRefusal(s, jarvisRoot) is { } refusal) return $"{s}: {refusal}";
        }
        return null;
    }

    private static IEnumerable<string> Strings(JsonNode? node)
    {
        switch (node)
        {
            case JsonValue v when v.TryGetValue<string>(out var s):
                yield return s;
                break;
            case JsonObject o:
                foreach (var (_, child) in o) foreach (var s in Strings(child)) yield return s;
                break;
            case JsonArray a:
                foreach (var child in a) foreach (var s in Strings(child)) yield return s;
                break;
        }
    }

    private static bool LooksLikePath(string s) => s.Length is > 2 and < 400 && (DrivePath().IsMatch(s) || s.StartsWith(@"\\", StringComparison.Ordinal) || s.StartsWith("~", StringComparison.Ordinal) || s.Contains(".env", StringComparison.OrdinalIgnoreCase) || s.Contains(".ssh", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> NameWords(string name) =>
        Split().Split(SplitCamel().Replace(name, "$1 $2").ToLowerInvariant()).Where(w => w.Length > 0).ToList();

    private static readonly HashSet<string> InputWords =
        ["click", "doubleclick", "rightclick", "type", "typing", "keyboard", "key", "keys", "keypress", "hotkey", "shortcut", "mouse", "cursor", "drag", "scroll", "press", "tap", "swipe", "sendkeys"];

    private static readonly HashSet<string> ChangeWords =
        ["create", "write", "edit", "update", "delete", "remove", "move", "rename", "send", "post", "push", "merge", "commit", "set", "add", "run",
         "exec", "execute", "shell", "powershell", "cmd", "kill", "install", "uninstall", "close", "start", "stop", "upload", "publish", "comment",
         "reply", "approve", "fork", "archive", "insert", "drop", "put", "patch", "launch", "open", "save", "trash", "mark", "assign", "transfer", "pay"];

    [GeneratedRegex(@"\b(mouse|cursor|keyboard|keystrokes?|key ?press(es)?|hotkeys?|simulat\w* (user )?input|synthetic (input|clicks?))\b", RegexOptions.IgnoreCase)]
    private static partial Regex InputDescription();

    [GeneratedRegex(@"^[a-zA-Z]:[\\/]")]
    private static partial Regex DrivePath();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex Split();

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex SplitCamel();
}

/// <summary>How to start a server's command on Windows without a console window.</summary>
public static class McpLaunch
{
    /// <summary>
    /// The program and its command line. "npx" → npx.cmd on the PATH, run through cmd.exe (a .cmd
    /// can't be started directly); an .exe runs as it is. pathDirs: the PATH folders; exists:
    /// File.Exists (tests pass their own). Null when the command isn't found.
    /// </summary>
    public static (string Exe, string Arguments)? Resolve(string command, IReadOnlyList<string> args, IReadOnlyList<string> pathDirs, Func<string, bool> exists)
    {
        var cmd = command.Trim().Trim('"');
        if (cmd.Length == 0) return null;
        string? found = null;
        var ext = Path.GetExtension(cmd).ToLowerInvariant();
        var candidates = ext is ".exe" or ".cmd" or ".bat" ? [cmd] : new[] { cmd + ".exe", cmd + ".cmd", cmd + ".bat" };
        if (cmd.Contains('\\') || cmd.Contains('/'))
            found = candidates.FirstOrDefault(exists);
        else
            foreach (var dir in pathDirs.Where(d => d.Length > 0))
            {
                found = candidates.Select(c => dir.TrimEnd('\\') + "\\" + c).FirstOrDefault(exists);
                if (found is not null) break;
            }
        if (found is null) return null;
        if (Path.GetExtension(found).ToLowerInvariant() is ".cmd" or ".bat")
        {
            // cmd.exe /s /c "<whole line>": cmd drops the outer quotes and runs the rest as typed.
            var line = string.Join(" ", new[] { found }.Concat(args).Select(CmdQuote));
            return ("cmd.exe", "/d /s /c \"" + line + "\"");
        }
        return (found, string.Join(" ", args.Select(ArgvQuote)));
    }

    /// <summary>Quoting for a normal Windows program (the CommandLineToArgvW rules).</summary>
    public static string ArgvQuote(string s)
    {
        if (s.Length > 0 && !s.Any(c => c is ' ' or '\t' or '"')) return s;
        var sb = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var c in s)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
            else sb.Append('\\', slashes).Append(c);
            slashes = 0;
        }
        return sb.Append('\\', slashes * 2).Append('"').ToString();
    }

    /// <summary>Quoting inside a cmd.exe line: quotes around anything with spaces or cmd's special characters.</summary>
    public static string CmdQuote(string s) =>
        s.Length > 0 && !s.Any(c => c is ' ' or '\t' or '&' or '|' or '<' or '>' or '^' or '(' or ')' or '"' or '%' or '!') ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
}
