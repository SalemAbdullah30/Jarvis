using System.Globalization;
using System.Text.Json.Nodes;
using Jarvis.Core.Desktop;
using Jarvis.Core.Tools;

namespace Jarvis.Core.Hud;

/// <summary>What JARVIS understood, in a few plain words, shown in the island before (and while) he does it.</summary>
public static class IslandWords
{
    public static string Steps(IReadOnlyList<QuickCommand> steps) =>
        string.Join(", then ", steps.Select(s => Describe(s.Tool, s.Args)).Take(3)) + (steps.Count > 3 ? ", …" : "");

    public static string Describe(string tool, JsonObject args)
    {
        string? A(string key) => args[key] is JsonValue v ? v.ToString() : null;
        var app = Title(A("app") ?? A("name") ?? "");
        return tool switch
        {
            "open_app" => $"Open {app}",
            "focus_window" => $"Focus {app}",
            "window_action" => $"{Title(A("action") ?? "")} {app}".Trim(),
            "move_window" => $"Move {app} to monitor {A("monitor")}",
            "resize_window" => $"Resize {app}",
            "launch_game" => $"Play {Title(A("game") ?? "")}",
            "brave_new_tab" => A("search") is { } q ? $"Search {q}{(A("site") is { } s ? " on " + Title(s) : "")}" : A("site") is { } site ? $"Open {Title(site)}" : "New tab",
            "brave_switch_tab" => $"Tab {A("tab")}",
            "brave_close_tab" => A("tab") == "current" ? "Close this tab" : $"Close tab {A("tab")}",
            "explorer_switch_tab" => $"Explorer tab {A("tab")}",
            "explorer_close_tab" => "Close Explorer tab",
            "explorer_new_tab" => "New Explorer tab",
            "youtube" => A("action") == "pause" ? "Pause video" : "Play video",
            "media" => A("action") switch { "next" => "Next song", "previous" => "Previous song", _ => "Play or pause music" },
            "volume" => A("action") switch
            {
                "set" => $"Volume {A("percent")}%",
                "mute" => "Mute",
                "unmute" => "Unmute",
                "up" => "Volume up",
                _ => "Volume down",
            },
            "page_scroll" => $"Scroll {A("direction")}",
            "page_click" => $"Open {Ordinal(A("number"))} {Singular(A("kind") ?? "link")}",
            "click_control" => A("position") is { } cp && Jarvis.Core.Screen.Positions.Parse(cp) is { } cn
                ? $"Open the {Jarvis.Core.Screen.Positions.Say(cn)} {A("control")}" : $"Click {Title(A("control") ?? "")}",
            "point_at" => A("position") is { } pp && Jarvis.Core.Screen.Positions.Parse(pp) is { } pn
                ? $"Show the {Jarvis.Core.Screen.Positions.Say(pn)} {A("thing")}" : $"Show {Title(A("thing") ?? "")}",
            "guide" => $"Show me how: {A("goal")}",
            "screenshot" => A("target") is { } t ? $"Screenshot to {Title(t)}" : "Screenshot",
            "paste_screenshot" => $"Paste screenshot in {Title(A("target") ?? "")}",
            "type_in_page" => $"Type \"{Short(A("text") ?? "", 30)}\"",
            "briefing" => "Briefing",
            "doctor" => "Health check",
            "daily_reminder" => $"Every {(A("days") is "weekdays" or "weekends" ? A("days")![..^1] : "day")} at {A("time")}: {A("label")}",
            "watch" => "Watch " + (A("kind") == "ram" ? "memory" : A("target") ?? ""),
            "routines" => "Your routines",
            "remove_routine" => $"Stop {A("which")}",
            "learning_review" => "What I learned",
            "learning_accept" => "Learn " + (A("which") is "all" or null ? "them" : "number " + A("which")),
            "learning_reject" => "Don't learn " + (A("which") is "all" or null ? "them" : "number " + A("which")),
            "calendar" => A("day") == "tomorrow" ? "Calendar tomorrow" : "Calendar today",
            "unread_mail" => "New email",
            "google_connect" => "Connect Google",
            QuickCommand.FollowUp => (args["action"]?.ToString() == "close" ? "Close " : "Open ") + Ordinal(args["position"]?.ToString()) + " one",
            QuickCommand.Mode => $"{Title(A("mode") ?? "")} mode",
            _ => Title(tool.Replace('_', ' ')),
        };
    }

    private static string Ordinal(string? n) => n switch
    {
        "1" => "first", "2" => "second", "3" => "third", "4" => "fourth", "5" => "fifth", "-1" => "last",
        null or "" => "the",
        _ => $"number {n}",
    };

    private static string Singular(string kind) => kind.EndsWith('s') ? kind[..^1] : kind;

    private static readonly Dictionary<string, string> Brands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "YouTube", ["chatgpt"] = "ChatGPT", ["github"] = "GitHub", ["gmail"] = "Gmail",
        ["obs"] = "OBS", ["vs code"] = "VS Code", ["vscode"] = "VS Code", ["whatsapp"] = "WhatsApp", ["steamvr"] = "SteamVR",
    };

    /// <summary>"battlefield 6" → "Battlefield 6", "youtube" → "YouTube"; words already capitalised are kept.</summary>
    private static string Title(string s)
    {
        if (s.Length == 0) return s;
        if (Brands.TryGetValue(s.Trim(), out var brand)) return brand;
        return string.Join(' ', s.Split(' ').Select(w => Brands.TryGetValue(w, out var b) ? b : w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>The screen edge the island is stuck to. He never floats: he sits flush against one edge of his monitor.</summary>
public enum IslandEdge { Top, Bottom, Left, Right }

/// <summary>Where the island sits: at home on the screen he's using, and beside (never on) what it points at.</summary>
public static class IslandLayout
{
    /// <summary>The monitor a window is mostly on (its centre), or null.</summary>
    public static MonitorInfo? MonitorOf(ScreenRect window, IReadOnlyList<MonitorInfo> monitors)
    {
        var cx = (window.Left + window.Right) / 2;
        var cy = (window.Top + window.Bottom) / 2;
        return monitors.FirstOrDefault(m => cx >= m.Bounds.Left && cx < m.Bounds.Right && cy >= m.Bounds.Top && cy < m.Bounds.Bottom);
    }

    /// <summary>
    /// Home on a monitor: where he dragged it to (same spot relative to the screen, so it follows him to the
    /// other monitor), otherwise the top centre.
    /// </summary>
    /// <remarks>
    /// Docked (the default): it hangs from the very top edge of the screen like a notch, so only the
    /// left-right spot is kept; its top is always the monitor's top edge.
    /// </remarks>
    public static (int CenterX, int Top) Home(MonitorInfo on, (int X, int Y)? saved, IReadOnlyList<MonitorInfo> monitors, bool docked = false)
    {
        var work = on.Work;
        var dockTop = on.Bounds.Top;
        if (saved is { } p && MonitorOf(new ScreenRect(p.X, p.Y, p.X + 1, p.Y + 1), monitors) is { } from)
        {
            var fx = (p.X - from.Work.Left) / (double)Math.Max(1, from.Work.Width);
            var dy = p.Y - from.Work.Top;
            var x = work.Left + (int)Math.Round(fx * work.Width);
            return (Math.Clamp(x, work.Left + 60, work.Right - 60), docked ? dockTop : Math.Clamp(work.Top + dy, work.Top, work.Bottom - 60));
        }
        return ((work.Left + work.Right) / 2, docked ? dockTop : work.Top + 6);
    }

    /// <summary>
    /// Where he can sit on a monitor without covering a window. The top centre (his home) wins whenever it's clear.
    /// Otherwise he stays where he is if that's clear, then tries the bottom centre, then the left or right side.
    /// Returns null when he is already in the right place, or when nothing on the screen is clear enough to be better.
    /// </summary>
    public static (int CenterX, int Top)? ClearSpot(ScreenRect work, IReadOnlyList<ScreenRect> windows, int width, int height, (int CenterX, int Top) current, int margin = 6)
    {
        var centerX = work.Left + work.Width / 2;
        var midTop = work.Top + (work.Height - height) / 2;
        var top = (CenterX: centerX, Top: work.Top + margin);
        var bottom = (CenterX: centerX, Top: work.Bottom - height - margin);
        var left = (CenterX: work.Left + width / 2 + margin, Top: midTop);
        var right = (CenterX: work.Right - width / 2 - margin, Top: midTop);

        long Covered((int CenterX, int Top) spot)
        {
            var box = new ScreenRect(spot.CenterX - width / 2, spot.Top, spot.CenterX - width / 2 + width, spot.Top + height);
            long total = 0;
            foreach (var w in windows) total += Overlap(box, w);
            return total;
        }

        if (Covered(top) == 0) return top == current ? null : top;
        var here = Covered(current);
        if (here == 0) return null;
        foreach (var spot in new[] { bottom, left, right })
            if (Covered(spot) == 0) return spot;
        var best = current;
        var bestCovered = here;
        foreach (var spot in new[] { top, bottom, left, right })
        {
            var c = Covered(spot);
            if (c < bestCovered) (best, bestCovered) = (spot, c);
        }
        return best == current ? null : best;
    }

    /// <summary>
    /// Where he slides to so he's not over what's being worked on: along his own row, to the right, never up, down or
    /// round a corner. Home (where Salem put him) whenever it's clear; else where he is when that's clear and to the right
    /// of home; else the first clear spot right of home; else, when the window covers the whole row (a maximized browser),
    /// the right end of the row, short of the window's minimize, maximize and close buttons. Null when he should stay.
    /// </summary>
    /// <param name="rightmost">The furthest right his middle may go (the straight part of the top edge).</param>
    /// <param name="captionReserve">How much of the right end to leave for a maximized window's caption buttons.</param>
    public static int? AsideX(ScreenRect work, IReadOnlyList<ScreenRect> windows, int width, int height, int top, int currentX, int homeX,
        int rightmost, int captionReserve, int margin = 6, int step = 8)
    {
        long Covered(int x)
        {
            var box = new ScreenRect(x - width / 2 - margin, top, x - width / 2 + width + margin, top + height);
            long total = 0;
            foreach (var w in windows) total += Overlap(box, w);
            return total;
        }
        int? Move(int x) => Math.Abs(x - currentX) <= 2 ? null : x;

        var leftmost = work.Left + width / 2 + margin;
        rightmost = Math.Max(leftmost, rightmost);
        homeX = Math.Clamp(homeX, leftmost, rightmost);
        if (Covered(homeX) == 0) return Move(homeX);
        if (currentX > homeX && currentX <= rightmost && Covered(currentX) == 0) return null;
        for (var x = homeX + step; x <= rightmost; x += step)
            if (Covered(x) == 0) return Move(x);
        var end = Math.Max(homeX, Math.Min(rightmost, work.Right - captionReserve - width / 2 - margin));
        return Move(end);
    }

    /// <summary>Which edge a spot is flush against. ClearSpot's spots each sit against exactly one edge.</summary>
    public static IslandEdge EdgeOf(ScreenRect work, (int CenterX, int Top) spot, int width, int height, int margin = 6)
    {
        if (spot.Top <= work.Top + margin) return IslandEdge.Top;
        if (spot.Top + height >= work.Bottom - margin) return IslandEdge.Bottom;
        return spot.CenterX <= work.Left + width / 2 + margin ? IslandEdge.Left : IslandEdge.Right;
    }

    /// <summary>
    /// Where he is tucked into an edge: just past it, out of sight. He pops out from there: up from the top,
    /// down from the bottom, in from the left or in from the right. Keeps the spot along the edge.
    /// </summary>
    public static (double CenterX, double Top) Tucked(ScreenRect work, IslandEdge edge, double centerX, double top, int width, int height, int gap = 4) =>
        edge switch
        {
            IslandEdge.Top => (centerX, work.Top - height - gap),
            IslandEdge.Bottom => (centerX, work.Bottom + gap),
            IslandEdge.Left => (work.Left - gap - width / 2.0, top),
            _ => (work.Right + gap + width / 2.0, top),
        };

    private static long Overlap(ScreenRect a, ScreenRect b)
    {
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return w <= 0 || h <= 0 ? 0 : (long)w * h;
    }

    /// <summary>
    /// Where the island goes while it points at a target: outside the window he's working in when there's room
    /// on that screen (nearest side to the target), otherwise just above or below the target, never over it.
    /// </summary>
    public static (int CenterX, int Top) GuideSpot(ScreenRect target, ScreenRect? window, ScreenRect area, int w, int h, int gap = 16)
    {
        var tcx = (target.Left + target.Right) / 2;
        var tcy = (target.Top + target.Bottom) / 2;
        int ClampX(int x) => Math.Clamp(x, area.Left + w / 2 + 8, Math.Max(area.Left + w / 2 + 8, area.Right - w / 2 - 8));
        int ClampTop(int y) => Math.Clamp(y, area.Top + 4, Math.Max(area.Top + 4, area.Bottom - h - 4));

        if (window is { } win && Contains(win, tcx, tcy))
        {
            var spots = new List<(int X, int Top)>();
            if (win.Top - gap - h >= area.Top + 4) spots.Add((ClampX(tcx), win.Top - gap - h));
            if (win.Bottom + gap + h <= area.Bottom - 4) spots.Add((ClampX(tcx), win.Bottom + gap));
            if (win.Left - gap - w >= area.Left + 4) spots.Add((win.Left - gap - w / 2, ClampTop(tcy - h / 2)));
            if (win.Right + gap + w <= area.Right - 4) spots.Add((win.Right + gap + w / 2, ClampTop(tcy - h / 2)));
            if (spots.Count > 0)
                return spots.OrderBy(s => Math.Pow(s.X - tcx, 2) + Math.Pow(s.Top + h / 2.0 - tcy, 2)).First();
        }
        const int near = 90;
        var top = target.Top - near - h >= area.Top + 4 ? target.Top - near - h : Math.Min(target.Bottom + near, area.Bottom - h - 4);
        return (ClampX(tcx), top);
    }

    private static bool Contains(ScreenRect r, int x, int y) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
}

/// <summary>A short card the island shows while JARVIS says something on his own (briefing, reminder, alert).</summary>
public sealed record IslandCard(string Title, string Line, IReadOnlyList<string> Chips, string Tone = "info")
{
    public static string Today(DateTime now) => now.ToString("ddd MMM d", CultureInfo.InvariantCulture);
}
