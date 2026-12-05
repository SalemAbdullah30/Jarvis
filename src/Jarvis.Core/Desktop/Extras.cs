using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Desktop;

/// <summary>"6 pm", "18:30", "6:15 in the evening", "noon" → the next time it happens.</summary>
public static partial class ClockTime
{
    public static DateTime? Next(string spoken, DateTime nowLocal)
    {
        var s = spoken.Trim().ToLowerInvariant().Replace(".", "");
        if (s is "noon" or "midday") return Upcoming(nowLocal, 12, 0);
        if (s == "midnight") return Upcoming(nowLocal, 0, 0);
        var m = Clock().Match(s);
        if (!m.Success) return null;
        var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        var half = m.Groups["ap"].Value;
        var part = m.Groups["part"].Value;
        if (hour > 23 || minute > 59) return null;
        if (half is "pm" || part is "evening" or "afternoon" or "night") { if (hour < 12) hour += 12; }
        else if (half is "am" || part == "morning") { if (hour == 12) hour = 0; }
        else if (hour <= 12)
        {
            // No am/pm: the next time that clock time comes round (5:00 at 4 pm means 5 pm).
            var asIs = Upcoming(nowLocal, hour % 24, minute);
            var later = hour < 12 ? Upcoming(nowLocal, hour + 12, minute) : asIs;
            return asIs < later ? asIs : later;
        }
        return Upcoming(nowLocal, hour, minute);
    }

    private static DateTime Upcoming(DateTime now, int hour, int minute)
    {
        var t = now.Date.AddHours(hour).AddMinutes(minute);
        return t <= now ? t.AddDays(1) : t;
    }

    [GeneratedRegex(@"^(at\s+)?(?<h>\d{1,2})(:(?<m>\d{2}))?\s*(?<ap>am|pm|a m|p m)?\s*(in the (?<part>morning|afternoon|evening)|at (?<part>night)|tonight)?$")]
    private static partial Regex Clock();
}

public static class Layout
{
    /// <summary>The two halves of a work area, for "put Brave and Claude side by side".</summary>
    public static (ScreenRect Left, ScreenRect Right) Halves(ScreenRect work)
    {
        var mid = work.Left + work.Width / 2;
        return (new ScreenRect(work.Left, work.Top, mid, work.Bottom), new ScreenRect(mid, work.Top, work.Right, work.Bottom));
    }

    /// <summary>
    /// Where a window goes for "make Steam smaller / bigger / a normal size / the left half". Smaller and bigger
    /// keep its centre; a maximized or minimized window starts from the whole work area. Null for an unknown size.
    /// </summary>
    public static ScreenRect? Resized(string size, ScreenRect current, ScreenRect work, bool fillsArea)
    {
        var (left, right) = Halves(work);
        ScreenRect Centred(int w, int h, int cx, int cy)
        {
            w = Math.Clamp(w, Math.Min(480, work.Width), work.Width);
            h = Math.Clamp(h, Math.Min(360, work.Height), work.Height);
            var x = Math.Clamp(cx - w / 2, work.Left, work.Right - w);
            var y = Math.Clamp(cy - h / 2, work.Top, work.Bottom - h);
            return new ScreenRect(x, y, x + w, y + h);
        }
        var from = fillsArea || current.Width <= 0 || current.Height <= 0 ? work : current;
        var cx = from.Left + from.Width / 2;
        var cy = from.Top + from.Height / 2;
        return size switch
        {
            "smaller" => Centred(from.Width * 3 / 4, from.Height * 3 / 4, cx, cy),
            "bigger" => Centred(from.Width * 5 / 4, from.Height * 5 / 4, cx, cy),
            "normal" => Centred(work.Width * 7 / 10, work.Height * 3 / 4, work.Left + work.Width / 2, work.Top + work.Height / 2),
            // the same size, moved to the middle of its screen (a window that fills it gets the normal size there)
            "center" => fillsArea ? Centred(work.Width * 7 / 10, work.Height * 3 / 4, work.Left + work.Width / 2, work.Top + work.Height / 2)
                : Centred(from.Width, from.Height, work.Left + work.Width / 2, work.Top + work.Height / 2),
            "left_half" => left,
            "right_half" => right,
            _ => null,
        };
    }
}

/// <summary>One step of a workspace preset: an app, a website or a folder, optionally on a monitor.</summary>
public sealed record PresetStep(string Kind, string Target, int? Monitor);

/// <summary>Workspace presets in config/presets.json: "start work" opens exactly these, nothing else.</summary>
public static class Presets
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static Dictionary<string, List<PresetStep>> Load(string file)
    {
        var result = new Dictionary<string, List<PresetStep>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(file)) return result;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file), documentOptions: Lenient) is not JsonObject root) return result;
            foreach (var (name, steps) in root)
            {
                if (name.StartsWith('_') || steps is not JsonArray list) continue;
                result[name] = list.OfType<JsonObject>().Select(Step).OfType<PresetStep>().ToList();
            }
        }
        catch (JsonException)
        {
        }
        return result;
    }

    public static void Save(string file, string name, IReadOnlyList<PresetStep> steps)
    {
        JsonObject root;
        try
        {
            root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file), documentOptions: Lenient) as JsonObject ?? [] : [];
        }
        catch (JsonException)
        {
            root = [];
        }
        root[name] = new JsonArray(steps.Select(s =>
        {
            var o = new JsonObject { [s.Kind] = s.Target };
            if (s.Monitor is { } m) o["monitor"] = m;
            return (JsonNode)o;
        }).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string? Find(IEnumerable<string> names, string spoken)
    {
        var key = AppNames.Normalize(spoken.Replace("mode", "").Replace("setup", "").Replace("preset", "").Replace("workspace", ""));
        return names.Select(n => (Name: n, Score: AppNames.Score(key, n))).Where(x => x.Score >= 70)
            .OrderByDescending(x => x.Score).Select(x => x.Name).FirstOrDefault();
    }

    /// <summary>The apps open right now and where they are, as a preset.</summary>
    public static List<PresetStep> FromWindows(IEnumerable<WindowInfo> windows) =>
        windows.Where(w => w.App is not "File Explorer" and not "Terminal" and not "Task Manager" and not "Settings")
            .GroupBy(w => w.App).Select(g => new PresetStep("app", g.Key, g.First().Monitor)).ToList();

    private static PresetStep? Step(JsonObject o)
    {
        int? monitor = o["monitor"] is JsonValue v && v.TryGetValue<int>(out var m) ? m : null;
        foreach (var kind in new[] { "app", "site", "folder", "game" })
            if (o[kind] is JsonValue t && t.TryGetValue<string>(out var target) && !string.IsNullOrWhiteSpace(target))
                return new PresetStep(kind, target.Trim(), monitor);
        return null;
    }
}

/// <summary>
/// When JARVIS may speak up on his own: a condition must hold for several checks in a row, never
/// while busy or gaming, and each alert waits out its cooldown before it can repeat.
/// </summary>
public sealed class AlertGate(int needed, TimeSpan cooldown)
{
    private readonly Dictionary<string, int> _streak = [];
    private readonly Dictionary<string, DateTime> _last = [];

    public bool Check(string key, bool condition, DateTime now, bool quiet)
    {
        if (!condition)
        {
            _streak.Remove(key);
            return false;
        }
        _streak[key] = _streak.GetValueOrDefault(key) + 1;
        if (quiet || _streak[key] < needed) return false;
        if (_last.TryGetValue(key, out var last) && now - last < cooldown) return false;
        _last[key] = now;
        return true;
    }
}
