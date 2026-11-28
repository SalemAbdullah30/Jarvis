using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Screen;

/// <summary>
/// Tabs in any app, not just Brave: VS Code, Windows Terminal, File Explorer, Notepad. Picks the tab the owner means
/// from what Windows accessibility reports (the tabs, which one is selected, and the close buttons), so JARVIS
/// can switch or close it through the app's own buttons: no keys, no mouse.
/// </summary>
public static partial class AppTabs
{
    /// <summary>The tab he means: "current"/"this" (the selected one), "next", "previous", "last", a position, or a name.</summary>
    public static int? Pick(IReadOnlyList<(UiElement Tab, bool Selected)> tabs, string which, string? spokenName = null)
    {
        if (tabs.Count == 0) return null;
        var selected = Index(tabs, t => t.Selected);
        var w = (which ?? "").Trim().ToLowerInvariant();
        // A name he said ("close the Welcome tab") wins over "current", when it matches a tab.
        if (spokenName is { Length: > 1 } && ByName(tabs, spokenName) is { } named) return named;
        switch (w)
        {
            case "" or "current" or "this" or "this one" or "it" or "active":
                return selected ?? (tabs.Count == 1 ? 0 : null);
            case "next":
                return selected is { } s ? (s + 1) % tabs.Count : 0;
            case "previous" or "prev" or "back":
                return selected is { } p ? (p - 1 + tabs.Count) % tabs.Count : 0;
            case "last":
                return tabs.Count - 1;
            case "first":
                return 0;
        }
        if (int.TryParse(w, out var n)) return n >= 1 && n <= tabs.Count ? n - 1 : null;
        return ByName(tabs, w);
    }

    /// <summary>The close button that belongs to a tab: a button named like "Close" inside (or touching) the tab.</summary>
    public static UiElement? CloseButton(UiElement tab, IEnumerable<UiElement> elements) =>
        elements.Where(e => e.Kind == "button" && CloseName().IsMatch(e.Name))
            .Where(e => Inside(e.Rect, tab.Rect))
            .OrderBy(e => (long)e.Rect.Width * e.Rect.Height)
            .FirstOrDefault();

    /// <summary>The tab name in what he said: "close the welcome tab" → "welcome"; "close this tab" → null.</summary>
    public static string? SpokenName(string request)
    {
        var m = TabName().Match(request.ToLowerInvariant());
        if (!m.Success) return null;
        var name = m.Groups["name"].Value.Trim();
        return name is "this" or "that" or "the" or "current" or "next" or "previous" or "last" or "first" or "" ? null : name;
    }

    private static int? ByName(IReadOnlyList<(UiElement Tab, bool Selected)> tabs, string name)
    {
        var key = UiElements.NameKey(Regex.Replace(name, @"\b(the|this|tab)\b", ""));
        if (key.Length == 0) return null;
        var best = tabs.Select((t, i) => (i, Score: UiElements.NameScore(key, t.Tab.Name))).Where(x => x.Score >= 70)
            .OrderByDescending(x => x.Score).FirstOrDefault();
        if (best.Score > 0) return best.i;
        // A misheard name ("wellcoming" for "Welcome"): the tab whose name starts the same way, if only one does.
        var start = key.Length >= 4 ? key[..4] : key;
        var starts = tabs.Select((t, i) => (i, Key: UiElements.NameKey(t.Tab.Name))).Where(x => x.Key.StartsWith(start, StringComparison.Ordinal)).ToList();
        return starts.Count == 1 ? starts[0].i : null;
    }

    private static int? Index(IReadOnlyList<(UiElement Tab, bool Selected)> tabs, Func<(UiElement Tab, bool Selected), bool> test)
    {
        for (var i = 0; i < tabs.Count; i++) if (test(tabs[i])) return i;
        return null;
    }

    private static bool Inside(ScreenRect inner, ScreenRect outer)
    {
        var cx = (inner.Left + inner.Right) / 2;
        var cy = (inner.Top + inner.Bottom) / 2;
        return cx >= outer.Left - 2 && cx <= outer.Right + 2 && cy >= outer.Top - 2 && cy <= outer.Bottom + 2;
    }

    [GeneratedRegex(@"^close(?:\s+tab|\s*\(.*\))?$|^close tab\b|^close editor\b", RegexOptions.IgnoreCase)]
    private static partial Regex CloseName();

    [GeneratedRegex(@"\b(?:close|switch to|go to|open)\s+(?:the\s+|this\s+|that\s+)?(?<name>[\w' .-]+?)\s+tab\b")]
    private static partial Regex TabName();
}
