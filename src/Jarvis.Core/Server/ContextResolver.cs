namespace Jarvis.Core.Server;

/// <summary>Something an order can be about: an open window, or an app that isn't open any more.</summary>
public sealed record Subject(string App, string AppId, WindowInfo? Window)
{
    public static Subject Of(WindowInfo w) => new(w.App, w.AppId, w);
}

/// <summary>What a pointer came to: the subjects, or a question for him, or words saying why not. All empty: not a desktop order after all.</summary>
public sealed record Resolution(IReadOnlyList<Subject> Subjects, string? Ask = null, string? Say = null)
{
    public static readonly Resolution NotMine = new([]);
}

/// <summary>
/// Which window he means by "it", "that one", "the previous one" or nothing at all. What was just talked about comes from
/// <see cref="ActionMemory"/>; what's possible comes from the real desktop: a window that's already minimized can't be the one to
/// minimize. When two are equally likely he is asked, never guessed for.
/// </summary>
public static class ContextResolver
{
    /// <summary>Within this, "it" is what was just done, whatever is in front.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);
    /// <summary>After this, "it" isn't about an old action any more (except to open something again).</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromMinutes(15);

    public static Resolution Resolve(ContextOrder order, DesktopState desk, ActionMemory memory, DateTime now)
    {
        var kind = order.Kind;
        var opening = kind is DesktopKind.Open or DesktopKind.SwitchTo;
        var past = memory.Subjects(now, opening ? TimeSpan.FromHours(12) : Recent);
        var subjects = past.Select(a => (Subject: Live(a, desk), a.At)).ToList();
        var front = desk.Front is { } f ? Subject.Of(f) : null;

        switch (order.Target.Kind)
        {
            case RefKind.Named:
            {
                var name = order.Target.Name;
                if (desk.Named(name) is { } window) return One(Subject.Of(window));
                // Not open: something he had open a moment ago, or an installed app.
                var known = AppMatcher.Best(name, past.Select(a => new DesktopApp(a.AppId, a.App)).ToList()) ?? desk.Installed(name);
                if (known is null) return Resolution.NotMine;
                return opening || kind == DesktopKind.Place ? One(new(known.Name, known.Id, null)) : new([], Say: $"{known.Name} isn't open.");
            }
            case RefKind.This:
                return front is not null ? One(front) : new([], Say: "There's no window in front.");
            case RefKind.ByAction:
            {
                var did = memory.All().LastOrDefault(a => a.Kind == order.Target.Name && a.Ok && a.App.Length > 0);
                return did is null ? new([], Say: "I don't remember doing that to anything.") : One(Live(did, desk));
            }
            case RefKind.Both:
            {
                // Done together a moment ago ("minimize both", "side by side"): those, however many.
                if (memory.All().LastOrDefault(a => a.App.Length > 0) is { Group: { Length: > 0 } group } latest && now - latest.At <= Recent)
                {
                    var all = memory.All().Where(a => a.Group == group).Select(a => Live(a, desk)).DistinctBy(s => s.Window?.Id ?? s.AppId).Where(s => Possible(kind, s)).ToList();
                    if (all.Count > 1) return new(all);
                }
                var two = subjects.Select(s => s.Subject).Where(s => Possible(kind, s)).Take(2).ToList();
                if (two.Count < 2 && desk.Windows.Count == 2) two = desk.Windows.Select(Subject.Of).ToList();
                return two.Count == 2 ? new(two) : new([], Say: "I'm not sure which two you mean. Tell me their names.");
            }
            case RefKind.All:
            {
                if (kind is not (DesktopKind.Close or DesktopKind.Minimize)) return Resolution.NotMine;
                var all = desk.Windows.OrderByDescending(w => w.Focused).Select(Subject.Of).Where(s => Possible(kind, s)).ToList();
                return all.Count > 0 ? new(all) : new([], Say: kind == DesktopKind.Close ? "Nothing is open." : "There's nothing left to minimize.");
            }
            case RefKind.Previous:
            {
                // The one before the one we're on: never the latest subject, nor the window in front.
                var latest = subjects.Count > 0 ? subjects[0].Subject : front;
                bool Other(Subject s) => !Same(s, latest) && (kind == DesktopKind.Close || !Same(s, front));
                var earlier = subjects.Select(s => s.Subject).Where(Other).Where(s => Possible(kind, s)).ToList();
                if (earlier.Count > 0) return One(earlier[0]);
                var others = desk.Windows.Select(Subject.Of).Where(Other).Where(s => Possible(kind, s)).ToList();
                if (others.Count == 1) return One(others[0]);
                if (others.Count > 1) return Which(others);
                // Only one thing there ever was: "go back to the last one" after minimizing it means that one.
                return latest is not null && opening && Possible(kind, latest) ? One(latest) : new([], Say: "I don't have another window to go to.");
            }
            default:
            {
                (Subject Subject, DateTime At)? last = subjects.Count > 0 ? subjects[0] : null;
                if (last is null)
                    return front is not null && !opening ? One(front)
                        : opening && desk.Windows.Where(w => w.Minimized).ToList() is { Count: 1 } hidden ? One(Subject.Of(hidden[0]))
                        : new([], Ask: "Which app do you mean?");
                var (subject, at) = last.Value;
                if (front is null || Same(subject, front) || opening) return One(subject);
                var canLast = Possible(kind, subject);
                var canFront = Possible(kind, front);
                if (canLast != canFront) return One(canLast ? subject : front);
                // He may have moved on to another window by hand since. Just now: no. A while ago: ask.
                return now - at <= Fresh ? One(subject) : Which([front, subject]);
            }
        }
    }

    private static Resolution One(Subject s) => new([s]);

    private static Resolution Which(IReadOnlyList<Subject> some)
    {
        var names = some.Take(4).Select(s => s.App).Distinct().ToList();
        // Two windows of one app: their titles tell them apart.
        if (names.Count < Math.Min(some.Count, 4)) names = some.Take(4).Select(s => $"\"{s.Window?.Title ?? s.App}\"").ToList();
        return new(some.Take(4).ToList(), Ask: $"Do you mean {string.Join(", ", names.SkipLast(1))} or {names[^1]}?");
    }

    /// <summary>The subject as it is now: the same window, or another of that app, or the app closed.</summary>
    public static Subject Live(ActionRecord a, DesktopState desk)
    {
        var w = desk.Window(a.WindowId);
        if (w is not null && a.AppId.Length > 0 && w.AppId != a.AppId) w = null; // the number now belongs to another app
        w ??= desk.OfApp(a.AppId);
        return new(a.App, a.AppId, w);
    }

    private static bool Same(Subject? a, Subject? b) => a is not null && b is not null &&
        (a.Window is not null && b.Window is not null ? a.Window.Id == b.Window.Id : a.AppId.Length > 0 ? a.AppId == b.AppId : a.App == b.App);

    /// <summary>Whether the order would change anything for this one, as it is now.</summary>
    public static bool Possible(DesktopKind kind, Subject s) => s.Window is not { } w ? kind is DesktopKind.Open or DesktopKind.SwitchTo : kind switch
    {
        DesktopKind.Minimize => !w.Minimized,
        DesktopKind.Maximize => !w.Maximized || w.Minimized || w.Fullscreen,
        DesktopKind.Restore => w.Maximized || w.Fullscreen || w.Minimized,
        DesktopKind.Fullscreen => !w.Fullscreen || w.Minimized,
        DesktopKind.ExitFullscreen => w.Fullscreen,
        DesktopKind.SwitchTo or DesktopKind.Open => !w.Focused || w.Minimized,
        _ => true,
    };

    /// <summary>Whether the desktop now shows what was asked for. The only thing that makes an action a success.</summary>
    public static bool Holds(DesktopCommand c, WindowInfo? w) => c.Kind switch
    {
        DesktopKind.Close => w is null,
        DesktopKind.Minimize => w is { Minimized: true },
        DesktopKind.Maximize => w is { Maximized: true, Minimized: false },
        DesktopKind.Restore => w is { Maximized: false, Fullscreen: false, Minimized: false },
        DesktopKind.Fullscreen => w is { Fullscreen: true, Minimized: false },
        DesktopKind.ExitFullscreen => w is { Fullscreen: false },
        DesktopKind.Open or DesktopKind.SwitchTo => w is { Focused: true, Minimized: false },
        DesktopKind.Place => w is { Minimized: false, Maximized: false, Fullscreen: false, Frame: { } f } && Box.Parse(c.Value) is { } aim && f.Near(aim),
        DesktopKind.ToWorkspace => w is not null && w.Workspace.ToString(System.Globalization.CultureInfo.InvariantCulture) == c.Value,
        DesktopKind.MoveTo => w is not null && w.Monitor.ToString(System.Globalization.CultureInfo.InvariantCulture) == c.Value,
        _ => true,
    };
}
