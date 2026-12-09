using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>
/// qwen sometimes writes a tool call out as text instead of making it (9 Dec: "Smaller." was answered, out loud,
/// with {"name": "island_size", "arguments": {"step":-1}} &lt;/tool_call&gt;). This finds such calls, with or without
/// the &lt;tool_call&gt; tags, so they can be made for real, and leaves only the words around them.
/// </summary>
public static partial class ToolCallText
{
    /// <summary>The calls written in the text, and the text without them (and without stray tool-call tags).</summary>
    public static (IReadOnlyList<ToolCall> Calls, string Words) Extract(string text)
    {
        var calls = new List<ToolCall>();
        if (string.IsNullOrEmpty(text) || !text.Contains("\"name\"", StringComparison.Ordinal))
            return (calls, Tags().Replace(text ?? "", " ").Trim());
        var rest = new System.Text.StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('{', i);
            if (open < 0) { rest.Append(text, i, text.Length - i); break; }
            var close = Balanced(text, open);
            if (close < 0) { rest.Append(text, i, text.Length - i); break; }
            var candidate = text[open..(close + 1)];
            if (Call(candidate) is { } call)
            {
                rest.Append(text, i, open - i);
                calls.Add(call);
            }
            else rest.Append(text, i, close + 1 - i);
            i = close + 1;
        }
        var words = Tags().Replace(rest.ToString(), " ");
        return (calls, Regex.Replace(words, @"\s+", " ").Trim());
    }

    /// <summary>True when the text holds a tool call or tool-call tags: never something to read aloud.</summary>
    public static bool Looks(string text) =>
        !string.IsNullOrEmpty(text) && (Tags().IsMatch(text) || Extract(text).Calls.Count > 0);

    private static ToolCall? Call(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            var fn = o["function"] as JsonObject ?? o;
            if (fn["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name) || !ToolName().IsMatch(name)) return null;
            var args = fn["arguments"] ?? fn["parameters"];
            var parsed = args switch
            {
                JsonObject a => (JsonObject)a.DeepClone(),
                JsonValue v when v.TryGetValue<string>(out var s) => JsonNode.Parse(s) as JsonObject ?? [],
                null => [],
                _ => null,
            };
            return parsed is null ? null : new ToolCall(name, parsed);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The index of the brace that closes the one at <paramref name="open"/>, skipping strings; -1 if none.</summary>
    private static int Balanced(string text, int open)
    {
        var depth = 0;
        var inString = false;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return -1;
    }

    [GeneratedRegex(@"</?tool_call>|</?function_call>", RegexOptions.IgnoreCase)]
    private static partial Regex Tags();

    [GeneratedRegex(@"^[a-z][a-z0-9_.\-]{1,63}$", RegexOptions.IgnoreCase)]
    private static partial Regex ToolName();
}
