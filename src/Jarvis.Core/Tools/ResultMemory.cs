using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>What the last numbered list was about.</summary>
public enum ResultKind { Files, Tabs, Windows, Videos, Results, Links, Buttons, Projects }

/// <summary>
/// The last numbered list JARVIS gave (files found, Brave tabs, windows, videos on screen,
/// projects), so "open the second one", "the newest one", "close that one" work afterwards,
/// whatever kind of list it was. Lists go stale after 10 minutes.
/// </summary>
public sealed partial class ResultMemory
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private readonly object _lock = new();
    private (ResultKind Kind, IReadOnlyList<string> Labels, DateTime At)? _last;

    public void Remember(ResultKind kind, IReadOnlyList<string> labels, DateTime now)
    {
        if (labels.Count == 0) return;
        lock (_lock) _last = (kind, labels, now);
    }

    /// <summary>Reads a tool's numbered result ("1. …" lines) and remembers it, if the tool makes lists.</summary>
    public void RememberFromTool(string tool, JsonObject args, string message, DateTime now)
    {
        ResultKind? kind = tool switch
        {
            "search_files" => ResultKind.Files,
            "brave_tabs" => ResultKind.Tabs,
            "list_windows" => ResultKind.Windows,
            "list_projects" => ResultKind.Projects,
            "page_items" => args["kind"]?.GetValue<string>() switch
            {
                "videos" => ResultKind.Videos,
                "results" => ResultKind.Results,
                "buttons" => ResultKind.Buttons,
                _ => ResultKind.Links,
            },
            _ => null,
        };
        if (kind is null) return;
        if (kind == ResultKind.Tabs && message.IndexOf("Brave window 2", StringComparison.Ordinal) is var cut and > 0)
            message = message[..cut]; // positions are per window: keep the window in use
        var labels = NumberedLine().Matches(message).Select(m => m.Groups[2].Value.Trim()).ToList();
        Remember(kind.Value, labels, now);
    }

    /// <summary>The last list itself (for the island), however old.</summary>
    public (ResultKind Kind, IReadOnlyList<string> Labels, DateTime At)? Latest
    {
        get { lock (_lock) return _last; }
    }

    public (ResultKind Kind, int Count)? Current(DateTime now)
    {
        lock (_lock) return _last is { } l && now - l.At < Fresh ? (l.Kind, l.Labels.Count) : null;
    }

    /// <summary>One line for the model: what "the second one" would refer to right now.</summary>
    public string? Describe(DateTime now)
    {
        lock (_lock)
        {
            if (_last is not { } l || now - l.At >= Fresh) return null;
            return $"The last numbered list was {l.Labels.Count} {l.Kind.ToString().ToLowerInvariant()}; \"the second one\" means number 2 of that list.";
        }
    }

    /// <summary>
    /// Turns "open the second one" into the right tool call for the last list.
    /// position: 1-based, -1 = last. Returns null with a reason when there's no list or no such item.
    /// </summary>
    public (QuickCommand? Command, string? Problem) Resolve(string action, int position, DateTime now)
    {
        (ResultKind Kind, IReadOnlyList<string> Labels, DateTime At) last;
        lock (_lock)
        {
            if (_last is not { } l || now - l.At >= Fresh) return (null, "I haven't shown you a list lately. Ask me to find or list something first.");
            last = l;
        }
        var count = last.Labels.Count;
        var n = position < 0 ? count + position + 1 : position;
        if (n < 1 || n > count) return (null, $"The last list only had {count}.");
        var label = last.Labels[n - 1];
        var close = action == "close";
        QuickCommand? command = last.Kind switch
        {
            ResultKind.Files when !close => new("open_file", new JsonObject { ["path_or_number"] = n.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            ResultKind.Tabs => new(close ? "brave_close_tab" : "brave_switch_tab", new JsonObject { ["tab"] = TabPosition(label, n) }),
            ResultKind.Windows => new(close ? "window_action" : "focus_window",
                close ? new JsonObject { ["action"] = "close", ["app"] = WindowApp(label) } : new JsonObject { ["app"] = WindowApp(label) }),
            ResultKind.Videos or ResultKind.Results or ResultKind.Links or ResultKind.Buttons when !close =>
                new("page_click", new JsonObject { ["kind"] = last.Kind.ToString().ToLowerInvariant(), ["text"] = label }),
            ResultKind.Projects when !close => new("open_folder", new JsonObject { ["folder"] = InParentheses(label) }),
            _ => null,
        };
        return command is null ? (null, $"I can't {action} {last.Kind.ToString().ToLowerInvariant()} that way.") : (command, null);
    }

    private static string TabPosition(string label, int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"Jarvis (C:\Users\…\Jarvis)" → the path.</summary>
    private static string InParentheses(string label)
    {
        var open = label.LastIndexOf('(');
        return open >= 0 && label.EndsWith(')') ? label[(open + 1)..^1] : label;
    }

    /// <summary>"Brave: "Some title" (monitor 1)" → "Brave".</summary>
    private static string WindowApp(string label)
    {
        var colon = label.IndexOf(':');
        return colon > 0 ? label[..colon].Trim() : label;
    }

    [GeneratedRegex(@"^\s*(\d{1,2})\.\s+(.+)$", RegexOptions.Multiline)]
    private static partial Regex NumberedLine();
}
