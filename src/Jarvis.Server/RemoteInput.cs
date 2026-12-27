using System.Text.Json.Nodes;
using Jarvis.Core.Server;

namespace Jarvis.Server;

/// <summary>His finger on the picture of this screen, and the keyboard under it. Runs in the desktop helper, on his own Ubuntu only.</summary>
internal static class RemoteInput
{
    private static readonly HashSet<string> Named = ["enter", "escape", "tab", "backspace", "delete", "up", "down", "left", "right", "home", "end", "page up", "page down", "space", "f5", "f11"];

    public static async Task<JsonObject> DoAsync(JsonObject o, CancellationToken ct)
    {
        static JsonObject No(string why) => new() { ["ok"] = false, ["say"] = why };
        double? D(string name) => o[name] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;
        string S(string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        static int N(JsonNode? n, string k) => n?[k]?.GetValue<int>() ?? 0;
        JsonObject? go = null;
        switch (S("type"))
        {
            case "text":
                if (S("text") is not { Length: > 0 and <= 500 } text) return No("There's nothing to type.");
                go = new() { ["type"] = "text", ["text"] = text };
                break;
            case "keys":
                var parts = S("keys").ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length is 0 or > 4 || !parts.All(k => Named.Contains(k) || k is "ctrl" or "shift" or "alt" or "super" || k.Length == 1 && char.IsLetterOrDigit(k[0]))) return No("I don't know that key.");
                go = new() { ["type"] = "keys", ["keys"] = new JsonArray([.. DesktopSpeech.Keys(string.Join("+", parts)).Select(k => (JsonNode)k)]) };
                break;
            case "scroll":
                go = new() { ["type"] = "scroll", ["direction"] = S("direction") is "up" or "left" or "right" ? S("direction") : "down", ["steps"] = Math.Clamp((int)(D("steps") ?? 3), 1, 15) };
                break;
            case "move" or "click":
                // A place as a part of the whole picture, 0 to 1: the picture on the phone is smaller than the screen.
                if (D("x") is not (>= 0 and <= 1 and var x) || D("y") is not (>= 0 and <= 1 and var y)) return No("That's outside the screen.");
                var list = (await Desktop.StateAsync(ct))?["screen"]?["list"] as JsonArray;
                if (list is not { Count: > 0 }) return No(Desktop.NoExtension);
                // On the live picture of one screen, a place is a part of that screen, not of all of them together.
                if (D("screen") is { } only) list = new JsonArray([.. list.Where(s => only < 0 ? s?["primary"]?.GetValue<bool>() == true : N(s, "index") == (int)only).Select(s => s!.DeepClone())]);
                if (list.Count == 0) return No("There's no such screen.");
                var (left, top) = (list.Min(s => N(s, "x")), list.Min(s => N(s, "y")));
                var (right, bottom) = (list.Max(s => N(s, "x") + N(s, "width")), list.Max(s => N(s, "y") + N(s, "height")));
                go = new() { ["type"] = S("type"), ["x"] = left + (int)Math.Min(right - left - 1, x * (right - left)), ["y"] = top + (int)Math.Min(bottom - top - 1, y * (bottom - top)) };
                if (S("type") == "click") (go["button"], go["count"]) = (S("button") == "right" ? 3 : 1, S("button") == "double" ? 2 : 1);
                break;
            default: return No("I can't do that.");
        }
        return await UiReader.InputAsync(go, ct) ? new() { ["ok"] = true, ["say"] = "" } : No("The desktop didn't take that. Is there a window in front?");
    }
}

/// <summary>His own folders, to look through from the app. Nothing hidden (keys and settings live there), nothing outside his home, and no way out of it through a link.</summary>
internal static class HomeFolder
{
    public static async Task<JsonObject> LookAsync(string path, bool open, CancellationToken ct)
    {
        static JsonObject No(string why) => new() { ["ok"] = false, ["say"] = why };
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.StartsWith('.') || p.Contains('\0'))) return No("That folder isn't shown.");
        var at = home;
        foreach (var p in parts)
        {
            at = Path.Combine(at, p);
            if (new FileInfo(at).LinkTarget is not null) return No("That's a link to somewhere else, so it isn't opened from here.");
        }
        try
        {
            if (open)
            {
                if (!File.Exists(at) && !Directory.Exists(at)) return No("It's gone.");
                // A program would run, a document only opens.
                if (File.Exists(at) && ((File.GetUnixFileMode(at) & UnixFileMode.UserExecute) != 0 || Path.GetExtension(at).ToLowerInvariant() is ".desktop" or ".sh" or ".appimage" or ".run")) return No("That's a program. I only open documents, pictures and folders from here.");
                return await Launch.OpenAsync(at, ct) ? new() { ["ok"] = true, ["say"] = $"I asked Ubuntu to open {Path.GetFileName(at)}." } : No("It didn't open.");
            }
            var all = new DirectoryInfo(at).EnumerateFileSystemInfos().Where(f => !f.Name.StartsWith('.') && f.LinkTarget is null).OrderBy(f => f is FileInfo).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return new()
            {
                ["ok"] = true, ["say"] = "", ["path"] = string.Join('/', parts), ["more"] = Math.Max(0, all.Count - 500),
                ["items"] = new JsonArray([.. all.Take(500).Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["folder"] = f is DirectoryInfo, ["bytes"] = f is FileInfo x ? x.Length : null, ["changed"] = f.LastWriteTime.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) })]),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return No("That folder can't be read."); }
    }
}
