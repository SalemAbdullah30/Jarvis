using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <param name="Private">Holds what's on his screen or clipboard: for him, never for a log.</param>
public sealed record DialogReply(string Say, bool Ok, bool Private = false);

/// <summary>
/// Everything said to the desktop, as one conversation: works out what each order is about (<see cref="ContextResolver"/>), does it,
/// looks at the desktop to see whether it really happened, and only then remembers it as done (<see cref="ActionMemory"/>).
/// "Undo that", "do it again" and "the calculator too" are built from that memory. The room mic, the phone and typed requests share one.
/// </summary>
public sealed partial class DesktopDialog(IDesktop desktop, ActionMemory memory, Func<string, string, JsonObject, CancellationToken, Task<string?>>? interpret = null,
    Func<TimeSpan, CancellationToken, Task>? wait = null, LayoutBook? layouts = null)
{
    /// <summary>Takes a file order back (FileTalk): "undo that" is one thing, whatever was done last.</summary>
    public Func<ActionRecord, DateTime, CancellationToken, Task<DialogReply>>? UndoFile { get; set; }
    private readonly LayoutBook _layouts = layouts ?? new LayoutBook();
    public const string Unreachable = "I can't reach the desktop yet. Log out of Ubuntu and back in once, so it can start.";
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(60);
    private readonly Func<TimeSpan, CancellationToken, Task> _wait = wait ?? Task.Delay;
    /// <summary>His order, waiting for which one he means (subjects), or for a yes (confirm).</summary>
    private (ContextOrder Order, string Request, IReadOnlyList<Subject> Subjects, bool Confirm, DateTime Until)? _pending;

    /// <summary>The answer to "Do you mean Firefox or Calculator?". Null when nothing was asked, or he has moved on.</summary>
    public async Task<DialogReply?> AnswerAsync(string request, DateTime now, CancellationToken ct)
    {
        if (_pending is not { } p) return null;
        _pending = null;
        if (now > p.Until) return null;
        if (No().IsMatch(request.Trim())) return new("Very well, I'll leave it.", true);
        if (p.Confirm)
            return !Yes().IsMatch(request.Trim()) ? null
                : p.Order.Kind == DesktopKind.Click ? await ClickAsync(p.Order, p.Request, now, ct, confirmed: true).ConfigureAwait(false)
                : await RunAsync(p.Order, p.Subjects, p.Request, now, ct).ConfigureAwait(false);
        // A new order is a new order, unless it's only a name ("Firefox", "the second one").
        var parsed = ContextOrders.Parse(request);
        if (parsed is { Verb: OrderVerb.Act }) return null;
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        var chosen = Choose(request, p.Subjects);
        if (chosen is null && p.Subjects.Count == 0)
        {
            var named = ContextResolver.Resolve(p.Order with { Target = ContextOrders.Point(Plain(request)) }, desk, memory, now);
            if (named.Say is { } not) return new(not, false);
            chosen = named is { Ask: null, Subjects.Count: 1 } ? named.Subjects[0] : null;
        }
        return chosen is null ? null : await RunAsync(p.Order, [chosen], p.Request, now, ct).ConfigureAwait(false);
    }

    private static Subject? Choose(string request, IReadOnlyList<Subject> some)
    {
        if (some.Count == 0) return null;
        var t = Plain(request);
        if (Ordinal().Match(t) is { Success: true } o)
        {
            var i = o.Value switch { "first" or "former" => 0, "second" or "latter" => 1, "third" => 2, "fourth" => 3, _ => some.Count - 1 };
            return i < some.Count ? some[i] : null;
        }
        var name = ContextOrders.Point(t) is { Kind: RefKind.Named } n ? n.Name : t;
        var pick = AppMatcher.Best(name, some.Select((s, i) => new DesktopApp(i.ToString(CultureInfo.InvariantCulture), s.App)).ToList())
            ?? AppMatcher.Best(name, some.Select((s, i) => new DesktopApp(i.ToString(CultureInfo.InvariantCulture), s.Window?.Title ?? "")).ToList());
        return pick is null ? null : some[int.Parse(pick.Id, CultureInfo.InvariantCulture)];
    }

    /// <summary>Does what he said, if it's for the desktop. Null: it isn't, so the model answers.</summary>
    public async Task<DialogReply?> HandleAsync(string request, DateTime now, CancellationToken ct)
    {
        if (AsksWhatWasDone(request)) return new(Told(now), true);
        var orders = ContextOrders.ParseAll(request);
        if (orders.Count == 0) return null;
        var said = new List<string>();
        var ok = true;
        foreach (var order in orders)
        {
            var at = now.AddMilliseconds(said.Count); // each step is newer than the one before it
            var reply = await OneAsync(order, request, at, ct).ConfigureAwait(false);
            if (reply is null) return said.Count == 0 ? null : new(string.Join(" ", said) + " I didn't follow the rest.", false);
            said.Add(reply.Say);
            ok &= reply.Ok;
            if (!reply.Ok || _pending is not null) break; // the next step leans on this one
        }
        return new(string.Join(" ", said), ok, orders.Any(o => o.Kind is DesktopKind.ReadScreen or DesktopKind.ReadClipboard));
    }

    private async Task<DialogReply?> OneAsync(ContextOrder order, string request, DateTime now, CancellationToken ct)
    {
        switch (order.Verb)
        {
            case OrderVerb.Undo:
                return await UndoAsync(request, now, ct).ConfigureAwait(false);
            case OrderVerb.Repeat:
                return await RepeatAsync(request, now, ct).ConfigureAwait(false);
            case OrderVerb.Same:
                // Only after something was done to a window, and only when it names one: "what about tomorrow?" is conversation.
                if (memory.All().LastOrDefault(a => a.UndoOf.Length == 0 && a.Desktop is { } k && ContextOrders.TakesWindow(k)) is not { } like
                    || now - like.At > ContextResolver.Recent) return null;
                order = order with { Verb = OrderVerb.Act, Kind = like.Desktop!.Value, Value = like.Value };
                break;
        }
        // "Go back" is the page's when the browser was the last thing he used, else the window he was in before.
        if (order is { Kind: DesktopKind.SwitchTo, Target.Kind: RefKind.Previous } && JustBack().IsMatch(request.Trim()) && memory.Last is { Kind: not (nameof(DesktopKind.SwitchTo) or nameof(DesktopKind.Open) or nameof(DesktopKind.Close) or nameof(DesktopKind.Minimize) or nameof(DesktopKind.Workspace) or FileTalk.Kind) } onPage && now - onPage.At < ContextResolver.Recent
            && (await desktop.StateAsync(ct).ConfigureAwait(false))?.Front is { } used && ComputerOrders.IsBrowser(used.AppId)) order = new(OrderVerb.Act, DesktopKind.Browser, new(RefKind.None), "back");
        if (await WiderAsync(order, request, now, ct).ConfigureAwait(false) is { } wider) return wider;
        if (!ContextOrders.TakesWindow(order.Kind)) return await PlainAsync(order, request, now, ct).ConfigureAwait(false);
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        var found = ContextResolver.Resolve(order, desk, memory, now);
        if (found.Ask is { } ask)
        {
            _pending = (order, request, found.Subjects, false, now + AnswerWithin);
            return new(ask, true);
        }
        if (found.Say is { } say) return new(say, false);
        if (found.Subjects.Count == 0 && order is { Kind: DesktopKind.Open or DesktopKind.SwitchTo, Target.Name: { } site } && ComputerOrders.Sites.TryGetValue(site, out var page))
            return await BrowserAsync("url:" + page, request, now, ct).ConfigureAwait(false); // "open YouTube", with no app of that name
        if (found.Subjects.Count == 0)
            // Something named that isn't here. A plain "open X" says so; anything looser may not be about the desktop at all.
            return DesktopCommands.Parse(request) is { OnThis: false } plain && ContextOrders.TakesWindow(plain.Kind)
                ? new($"I can't find {(plain.Kind is DesktopKind.Open or DesktopKind.SwitchTo ? "an app" : "a window")} called {plain.Target} on this machine.", false) : null;
        // Unsaved work may be in any of them, so more than one is asked about first.
        if (order is { Kind: DesktopKind.Close, Target.Kind: RefKind.All } && found.Subjects.Count > 1)
        {
            _pending = (order, request, found.Subjects, true, now + AnswerWithin);
            return new($"That closes {found.Subjects.Count} windows: {string.Join(", ", found.Subjects.Select(s => s.App).Distinct())}. Shall I?", true);
        }
        return await RunAsync(order, found.Subjects, request, now, ct).ConfigureAwait(false);
    }

    private async Task<DialogReply> RunAsync(ContextOrder order, IReadOnlyList<Subject> subjects, string request, DateTime now, CancellationToken ct)
    {
        var said = new List<string>();
        var ok = true;
        var group = subjects.Count > 1 ? NewGroup() : "";
        // The most recent one last, so it's the one "it" means afterwards and the one left in front.
        foreach (var s in subjects.Reverse())
        {
            var r = await WindowAsync(order.Kind, order.Value, s, request, now.AddMilliseconds(said.Count), ct, group: group).ConfigureAwait(false);
            said.Add(r.Say);
            ok &= r.Ok;
        }
        return new(string.Join(" ", said), ok);
    }

    /// <summary>One order on one window: does it, watches the desktop until it shows, and remembers what really happened.</summary>
    private async Task<DialogReply> WindowAsync(DesktopKind kind, string value, Subject s, string request, DateTime now, CancellationToken ct, string undoOf = "", string group = "")
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        if (undoOf.Length == 0) _layouts.Changing(desk, now);
        var before = s.Window is { } w0 ? desk.Window(w0.Id) : desk.OfApp(s.AppId);
        // "Bring it back" and "restore it": whatever it takes for it to be there again.
        if (kind == DesktopKind.Restore && before is { Minimized: true }) kind = DesktopKind.SwitchTo;
        if (kind is DesktopKind.SwitchTo or DesktopKind.Restore && before is null) kind = DesktopKind.Open;
        if (kind == DesktopKind.Open && before is not null) kind = DesktopKind.SwitchTo;
        // "Smaller" is the normal size for a big window, and really smaller for one that has it already.
        if (kind == DesktopKind.Restore && value == "smaller" && before is { Maximized: false, Fullscreen: false, Frame: not null }) (kind, value) = (DesktopKind.Place, "~smaller");
        if (kind == DesktopKind.Place && before is null)
        {
            var opened = await WindowAsync(DesktopKind.Open, "", s, request, now, ct, undoOf, group).ConfigureAwait(false);
            if (!opened.Ok || await desktop.StateAsync(ct).ConfigureAwait(false) is not { } withIt || withIt.OfApp(s.AppId) is not { } opening) return opened;
            (desk, before) = (withIt, opening);
        }
        if (before is null && kind != DesktopKind.Open)
            return new(kind == DesktopKind.Close ? $"{s.App} is already closed." : $"{s.App} isn't open.", kind == DesktopKind.Close);
        if (kind == DesktopKind.MoveTo)
        {
            if (Screen(value, before!, desk.Monitors) is not { } screen)
                return new(desk.Monitors < 2 ? $"There's only one screen here, so {s.App} stays where it is." : "Which screen? Say the first, the second or the other one.", false);
            value = screen.ToString(CultureInfo.InvariantCulture);
        }
        var spoken = value;
        if (kind == DesktopKind.Place)
        {
            if (before!.Frame is null || desk.Screens is null) return new(NeedsUpdate, false);
            if (Placement.Aim(value, before, desk) is not { } aim) return new($"I'm not sure where you'd like {s.App}.", false);
            if (!before.Resizable) aim = aim with { Width = before.Frame.Width, Height = before.Frame.Height };
            value = aim.ToString();
        }
        if (kind == DesktopKind.ToWorkspace)
        {
            if (Space(value, before!.Workspace, desk.Workspaces) is not { } space) return new($"There's no such workspace. There are {desk.Workspaces}.", false);
            value = space.ToString(CultureInfo.InvariantCulture);
        }
        var command = new DesktopCommand(kind, s.App, value, before?.Id ?? "", s.AppId);
        var record = new ActionRecord(now, kind.ToString(), request, false, "")
        {
            App = s.App, AppId = s.AppId, WindowId = before?.Id ?? "", Before = before is null ? null : before with { Title = "" }, FrontBefore = desk.Front?.Id ?? "", Value = kind == DesktopKind.Place ? spoken : value, UndoOf = undoOf, Group = group,
        };
        if (kind != DesktopKind.Close && before is not null && ContextResolver.Holds(command, before))
        {
            // Nothing to change: still what we're talking about, but nothing to undo.
            memory.Add(record with { Ok = true, Undone = true, Result = "already so" });
            return new(kind == DesktopKind.Place ? $"{s.App} is already there." : $"{s.App} is already {Now(kind)}.", true);
        }
        var known = desk.Windows.Select(w => w.Id).ToHashSet();
        // GNOME makes a minimized window big without giving it the keyboard: bring it to the front first.
        if (kind is DesktopKind.Maximize or DesktopKind.Fullscreen && before is { Minimized: true })
            await desktop.DoAsync(command with { Kind = DesktopKind.SwitchTo, Value = "" }, ct).ConfigureAwait(false);
        // An app closed a moment ago may still be on its way out, and swallow the request to open: then it's asked once more.
        var justClosed = kind == DesktopKind.Open && memory.All().Any(a => a.Kind == nameof(DesktopKind.Close) && a.AppId == s.AppId && now - a.At < TimeSpan.FromSeconds(20));
        var outcome = await desktop.DoAsync(command, ct).ConfigureAwait(false);
        if (kind == DesktopKind.Close && !outcome.Ok && outcome.Say.EndsWith(Devices.AgentGuard.Asks, StringComparison.Ordinal))
        {
            // Something may be running in it (AgentGuard): his yes closes it, and any other one asked about in the same breath.
            var also = _pending is { Confirm: true, Order.Value: Devices.AgentGuard.Confirmed } had ? had.Subjects : [];
            _pending = (new(OrderVerb.Act, DesktopKind.Close, new(RefKind.None), Devices.AgentGuard.Confirmed), request, [.. also, s], true, now + AnswerWithin);
            return new(outcome.Say, true);
        }
        WindowInfo? after = before;
        var holds = false;
        var (stood, still) = ((Box?)null, 0);
        // A window change shows within a moment; an app may take a while to put up its first window.
        for (var i = 0; outcome.Ok && i < (kind == DesktopKind.Open ? 60 : 15); i++)
        {
            if (await desktop.StateAsync(ct).ConfigureAwait(false) is { } later)
            {
                after = before is not null ? later.Window(before.Id) : later.Windows.FirstOrDefault(w => w.AppId == s.AppId && !known.Contains(w.Id)) ?? later.OfApp(s.AppId);
                if (holds = ContextResolver.Holds(command, after)) break;
                if (kind == DesktopKind.Place && after?.Frame is { } at)
                {
                    // GNOME finishes un-maximizing first and may drop the new size: asked once more. Standing still after that: it's as small as it goes.
                    still = at == stood ? still + 1 : 0;
                    stood = at;
                    if (still == 3) await desktop.DoAsync(command, ct).ConfigureAwait(false);
                    if (still >= 6) break;
                }
                if (justClosed && after is null && i is 10 or 25) await desktop.DoAsync(command, ct).ConfigureAwait(false);
                if (kind == DesktopKind.Open && after is { Focused: false } && i % 5 == 1) // new windows don't always get the keyboard
                    await desktop.DoAsync(new DesktopCommand(DesktopKind.SwitchTo, s.App, "", after.Id, s.AppId), ct).ConfigureAwait(false);
            }
            await _wait(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
        }
        var say = !outcome.Ok ? outcome.Say : holds ? Did(kind, s.App, value) : NotSeen(kind, s.App);
        if (kind == DesktopKind.Place && outcome.Ok)
        {
            var aim = Box.Parse(value)!;
            // In its corner, but bigger than asked: the app has a least size. That's as done as it can be, and he's told.
            var least = !holds && after is { Minimized: false, Maximized: false, Frame: { } f } && f.Width >= aim.Width - 24 && f.Height >= aim.Height - 24 && Math.Abs(f.X - aim.X) <= 24 && Math.Abs(f.Y - aim.Y) <= 24;
            holds |= least;
            say = !holds ? $"I tried, but {s.App} didn't go where I put it." : Placed(s.App, spoken) + (least ? " It won't go any smaller than that." : !before!.Resizable ? " Its size can't be changed." : "");
        }
        memory.Add(record with { Ok = holds, Result = say, WindowId = after?.Id ?? record.WindowId });
        return new(say, holds);
    }

    private static string Now(DesktopKind kind) => kind switch
    {
        DesktopKind.Minimize => "minimized", DesktopKind.Maximize => "maximized", DesktopKind.Fullscreen => "full screen", DesktopKind.ExitFullscreen => "out of full screen",
        DesktopKind.Restore => "at its normal size", DesktopKind.MoveTo => "on that screen", DesktopKind.ToWorkspace => "on that workspace", _ => "in front",
    };

    private static string Did(DesktopKind kind, string app, string value) => kind switch
    {
        DesktopKind.Open => $"{app} is open.", DesktopKind.SwitchTo => $"{app} is in front.", DesktopKind.Close => $"Closed {app}.",
        DesktopKind.MoveTo => $"{app} is on screen {int.Parse(value, CultureInfo.InvariantCulture) + 1}.",
        DesktopKind.ToWorkspace => $"{app} is on workspace {int.Parse(value, CultureInfo.InvariantCulture) + 1}.", _ => $"{app}: {Now(kind)}.",
    };

    private static string NotSeen(DesktopKind kind, string app) => kind switch
    {
        DesktopKind.Open => $"I asked {app} to open, but its window hasn't come up yet.",
        DesktopKind.Close => $"{app} hasn't closed. It may be asking you something first.",
        _ => $"I tried, but {app} isn't {Now(kind)}.",
    };

    /// <summary>Which screen (from 0), or null when that can't be told: GNOME numbers them, it doesn't say which is on the left.</summary>
    private static int? Screen(string which, WindowInfo w, int count)
    {
        if (count < 2) return null;
        var n = which.Trim() switch
        {
            "first" or "1st" or "1" or "one" or "main" => 0, "second" or "2nd" or "2" or "two" => 1, "third" or "3rd" or "3" or "three" => 2,
            "other" or "next" or "" => (w.Monitor + 1) % count, var d when d.Length == 1 && char.IsDigit(d[0]) => d[0] - '1', _ => -1,
        };
        return n >= 0 && n < count ? n : null;
    }

    /// <summary>The sound, the player, the keyboard: no window to work out.</summary>
    private async Task<DialogReply> PlainAsync(ContextOrder order, string request, DateTime now, CancellationToken ct, string undoOf = "")
    {
        var done = await desktop.DoAsync(new DesktopCommand(order.Kind, "", order.Value), ct).ConfigureAwait(false);
        if (order.Kind is not (DesktopKind.ListWindows or DesktopKind.Screenshot))
            memory.Add(new ActionRecord(now, order.Kind.ToString(), order.Kind == DesktopKind.Type ? "(typed text)" : request, done.Ok, done.Say)
            {
                Value = order.Value, VolumeBefore = done.VolumeBefore, MutedBefore = done.MutedBefore, UndoOf = undoOf,
            });
        return new(done.Say, done.Ok);
    }

    [GeneratedRegex(@"^(?:please |jarvis,? |ok(?:ay)?,? |now )*go back(?: please)?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex JustBack();

    // ------------------------------------------------------------ undo and again

    private async Task<DialogReply?> UndoAsync(string request, DateTime now, CancellationToken ct)
    {
        var last = memory.All().LastOrDefault(a => a is { Ok: true, Undone: false, UndoOf: "", Result: not "recalled" });
        if (last is null || now - last.At > TimeSpan.FromMinutes(30)) return new("There's nothing recent for me to undo.", false);
        if (last.Group.Length > 0) return await TakeBackAllAsync(last.Group, request, now, ct).ConfigureAwait(false);
        var reply = await TakeBackAsync(last, request, now, ct).ConfigureAwait(false);
        if (reply is { Ok: true }) memory.MarkUndone(last.Id);
        return reply;
    }

    private async Task<DialogReply?> TakeBackAsync(ActionRecord a, string request, DateTime now, CancellationToken ct)
    {
        if (a.Kind == ActionMemory.Remembered) return new("The last thing I did was remember something. Say what to forget and I'll drop it.", false); // just now: MemoryTalk
        if (a.Kind == FileTalk.Kind && UndoFile is not null) return await UndoFile(a, now, ct).ConfigureAwait(false);
        if (a.Kind == ActionMemory.Command) return new("I can't take back a command that has run.", false);
        if (a.Desktop is not { } kind) return new("I can't take that one back from here.", false);
        if (!ContextOrders.TakesWindow(kind))
        {
            if (kind is DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet && a.VolumeBefore is { } volume)
                return await PlainAsync(new(OrderVerb.Act, DesktopKind.VolumeSet, new(RefKind.None), volume.ToString(CultureInfo.InvariantCulture)), request, now, ct, a.Id).ConfigureAwait(false);
            if (kind == DesktopKind.Workspace && a.Value.Length > 0) return await WorkspaceAsync(a.Value, request, now, ct, a.Id).ConfigureAwait(false);
            if (kind == DesktopKind.Browser)
                return a.Value switch
                {
                    "close_tab" => await BrowserAsync("reopen_tab", request, now, ct).ConfigureAwait(false), "new_tab" or "reopen_tab" => await BrowserAsync("close_tab", request, now, ct).ConfigureAwait(false),
                    "next_tab" => await BrowserAsync("previous_tab", request, now, ct).ConfigureAwait(false), "previous_tab" => await BrowserAsync("next_tab", request, now, ct).ConfigureAwait(false),
                    "back" => await BrowserAsync("forward", request, now, ct).ConfigureAwait(false), "forward" => await BrowserAsync("back", request, now, ct).ConfigureAwait(false),
                    _ => new("I can't take that one back.", false),
                };
            DesktopKind? back = kind switch
            {
                DesktopKind.Mute => a.MutedBefore == true ? null : DesktopKind.Unmute, DesktopKind.Unmute => a.MutedBefore == false ? null : DesktopKind.Mute,
                DesktopKind.Play => DesktopKind.Pause, DesktopKind.Pause => DesktopKind.Play, DesktopKind.PlayPause => DesktopKind.PlayPause,
                DesktopKind.Next => DesktopKind.Previous, DesktopKind.Previous => DesktopKind.Next, DesktopKind.ScrollUp => DesktopKind.ScrollDown,
                DesktopKind.ScrollDown => DesktopKind.ScrollUp, _ => null,
            };
            return back is { } b ? await PlainAsync(new(OrderVerb.Act, b, new(RefKind.None)), request, now, ct, a.Id).ConfigureAwait(false)
                : new("I can't take that one back.", false);
        }
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        var s = ContextResolver.Live(a, desk);
        Task<DialogReply> Do(DesktopKind k, string value = "") => WindowAsync(k, value, s, request, now, ct, a.Id);
        if (kind == DesktopKind.Close)
        {
            var opened = await Do(DesktopKind.Open).ConfigureAwait(false);
            return opened.Ok ? new($"{a.App} is open again, though not what was in it.", true) : opened;
        }
        if (s.Window is null) return new($"{a.App} has been closed since, so there's nothing to put back.", false);
        if (a.Before is not { } was) return await Do(DesktopKind.Close).ConfigureAwait(false); // it wasn't open before
        if (kind == DesktopKind.ToWorkspace) return await Do(kind, (was.Workspace + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        if (kind == DesktopKind.Place && was is { Maximized: false, Fullscreen: false, Minimized: false, Frame: { } frame }) return await Do(DesktopKind.Place, "@" + frame).ConfigureAwait(false);
        if (kind == DesktopKind.MoveTo) return await Do(DesktopKind.MoveTo, (was.Monitor + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        if (kind == DesktopKind.Minimize) return await Do(DesktopKind.SwitchTo).ConfigureAwait(false); // it comes back the size it was
        if (was.Minimized) return await Do(DesktopKind.Minimize).ConfigureAwait(false);
        if (kind == DesktopKind.SwitchTo)
        {
            if (desk.Window(a.FrontBefore) is not { } front || front.Id == s.Window.Id) return new("Nothing else was in front before.", false);
            return await WindowAsync(DesktopKind.SwitchTo, "", Subject.Of(front), request, now, ct, a.Id).ConfigureAwait(false);
        }
        return await Do(was.Fullscreen ? DesktopKind.Fullscreen : was.Maximized ? DesktopKind.Maximize : DesktopKind.Restore).ConfigureAwait(false);
    }

    private async Task<DialogReply?> RepeatAsync(string request, DateTime now, CancellationToken ct)
    {
        var last = memory.Last;
        if (last is null || now - last.At > TimeSpan.FromMinutes(30)) return new("I haven't done anything recently to repeat.", false);
        if (last.UndoOf.Length > 0 && memory.Find(last.UndoOf) is { } undone) last = undone; // undo, then "do it again": the thing itself
        if (last.Desktop is not { } kind) return null; // commands and the PC: the brain asks or passes it on
        if (!ContextOrders.TakesWindow(kind))
            return last.Value.Length == 0 && kind is DesktopKind.Type or DesktopKind.Press or DesktopKind.VolumeSet && last.Value.Length == 0
                ? new("I don't keep what I typed, so tell me again.", false)
                : await PlainAsync(new(OrderVerb.Act, kind, new(RefKind.None), last.Value), request, now, ct).ConfigureAwait(false);
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        var value = kind == DesktopKind.MoveTo && int.TryParse(last.Value, out var n) ? (n + 1).ToString(CultureInfo.InvariantCulture) : last.Value;
        return await WindowAsync(kind, value, ContextResolver.Live(last, desk), request, now, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ the model's part

    /// <summary>A desktop order the model made with its tool: the same resolving, checking and remembering as his own.</summary>
    public async Task<DialogReply> ToolAsync(DesktopCommand c, string request, DateTime now, CancellationToken ct)
    {
        // An address or a tab name in the model's call could come from anywhere; the plain keys are all it gets.
        if (c.Kind == DesktopKind.Browser && c.Value is not ("new_tab" or "close_tab" or "reopen_tab" or "next_tab" or "previous_tab" or "back" or "forward" or "reload")) return new("That isn't something I can do in the browser.", false);
        if (c.Kind == DesktopKind.Arrange) return await ArrangeAsync(ContextOrders.Parse($"put {c.Target} side by side") is { Kind: DesktopKind.Arrange } a ? a : new(OrderVerb.Act, c.Kind, new(RefKind.Both), "columns"), request, now, ct).ConfigureAwait(false);
        var order = new ContextOrder(OrderVerb.Act, c.Kind, c.Kind is DesktopKind.Click or DesktopKind.DoubleClick or DesktopKind.RightClick ? new(RefKind.Named, c.Target) : !ContextOrders.TakesWindow(c.Kind) ? new(RefKind.None) : c.OnThis ? new(RefKind.It) : new(RefKind.Named, c.Target), c.Value);
        var reply = await OneAsync(order, request, now, ct).ConfigureAwait(false);
        return reply ?? new($"There's no app or window called {c.Target}.", false);
    }

    /// <summary>
    /// Words the rules don't know, right after something was done to a window ("get that thing out of my face"): the model picks an
    /// action and one of the real windows from a list, nothing else. A guess is never enough to close something, so that is asked first.
    /// </summary>
    public async Task<DialogReply?> InterpretAsync(string request, DateTime now, CancellationToken ct)
    {
        if (interpret is null || !MayBeContextual(request)) return null;
        var past = memory.Subjects(now, ContextResolver.Recent);
        if (past.Count == 0 || await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return null;
        var subjects = past.Select(a => ContextResolver.Live(a, desk)).Concat(desk.Windows.Select(Subject.Of)).DistinctBy(s => s.App).Take(6).ToList();
        var actions = new Dictionary<string, DesktopKind>
        {
            ["show"] = DesktopKind.SwitchTo, ["minimize"] = DesktopKind.Minimize, ["maximize"] = DesktopKind.Maximize, ["normal_size"] = DesktopKind.Restore,
            ["fullscreen"] = DesktopKind.Fullscreen, ["close"] = DesktopKind.Close,
        };
        JsonObject Choice(IEnumerable<string> of) => new() { ["type"] = "string", ["enum"] = new JsonArray(of.Select(x => (JsonNode)x).ToArray()) };
        var schema = new JsonObject
        {
            ["type"] = "object", ["required"] = new JsonArray("action", "app"),
            ["properties"] = new JsonObject { ["action"] = Choice([.. actions.Keys, "undo", "not_about_a_window"]), ["app"] = Choice(subjects.Select(s => s.App)) },
        };
        var last = past[0];
        var system = "You read one spoken request and say which window action it asks for. show: make a window visible again. minimize: hide it. " +
            "close: end the app. undo: put the last change back. not_about_a_window: talk, a question, or anything else. " +
            $"{desk.Describe()} Last action: {last.Kind} {last.App}. \"It\" and \"that\" mean {last.App} unless another app is named.";
        try
        {
            if (await interpret(system, request, schema, ct).ConfigureAwait(false) is not { } answer || JsonNode.Parse(answer) is not JsonObject picked) return null;
            var action = picked["action"]?.ToString() ?? "";
            if (action == "undo") return await UndoAsync(request, now, ct).ConfigureAwait(false);
            if (!actions.TryGetValue(action, out var kind) || subjects.FirstOrDefault(s => s.App == picked["app"]?.ToString()) is not { } subject) return null;
            var order = new ContextOrder(OrderVerb.Act, kind, new(RefKind.Named, subject.App));
            ct.ThrowIfCancellationRequested();
            if (!ContextResolver.Possible(kind, subject)) return null; // it makes no sense for that window: a misreading
            if (kind != DesktopKind.Close) return await RunAsync(order, [subject], request, now, ct).ConfigureAwait(false);
            _pending = (order, request, [subject], true, now + AnswerWithin);
            return new($"Shall I close {subject.App}?", true);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"What did you just do?", "did that work?": answered from the record, which knows, not by the model, which guesses.</summary>
    public static bool AsksWhatWasDone(string request) => WhatDone().IsMatch(Plain(request));

    private string Told(DateTime now)
    {
        if (memory.Last is not { } a || now - a.At > TimeSpan.FromMinutes(30)) return "I haven't done anything in the last half hour.";
        var ago = now - a.At < TimeSpan.FromMinutes(1) ? "just now" : $"{Jarvis.Core.Tools.Durations.Speak(TimeSpan.FromMinutes(Math.Round((now - a.At).TotalMinutes)))} ago";
        var what = a.Kind switch { ActionMemory.Command => "ran the command you confirmed", ActionMemory.OnPc => "passed your request to the PC", ActionMemory.Remembered => "went to my memory for you", _ => null };
        return what is not null ? $"I {what}, {ago}.{(a.Ok ? "" : " It didn't work.")}" : a.Ok ? $"The last thing, {ago}: {(a.Result == "already so" ? $"nothing to change for {a.App}." : a.Result)}" : $"The last thing, {ago}, didn't work. {a.Result}";
    }

    [GeneratedRegex(@"^(?:(?:and|so|jarvis|hey|ok|okay)\s+)*(?:what (?:did|have|was it) you (?:just |last )?(?:do|done|did)(?: (?:just now|last|before|there))?|what was (?:the|your) last (?:thing|action|command)(?: you did)?|what (?:just )?happened(?: just now)?|(?:did|has) (?:it|that|this) (?:work|worked|happen|go through)|did you (?:really |actually )?do (?:it|that))$")]
    private static partial Regex WhatDone();

    /// <summary>What's on the desktop and what was just done, for a request that could be about it. Null for any other: a small model repeats what it's given.</summary>
    public async Task<string?> NoteForAsync(string request, DateTime now, CancellationToken ct)
    {
        if (!AboutDesktop().IsMatch(request)) return null;
        var parts = new[] { (await desktop.StateAsync(ct).ConfigureAwait(false))?.Describe(), memory.Note(now) }.OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    [GeneratedRegex(@"\b(?:windows?|apps?|browser|desktop|screen|open(?:ed)?|clos(?:e|ed)|minimi[sz]ed?|maximi[sz]ed?|running|(?:did|have|are|were) you|you (?:do|did)|happened|undo)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AboutDesktop();

    private static bool MayBeContextual(string request)
    {
        var t = Plain(request);
        return t.Length > 0 && t.Split(' ').Length <= 14 && !request.TrimEnd().EndsWith('?') && !Talk().IsMatch(t) && !Remark().IsMatch(t) && Pointer().IsMatch(t);
    }

    private static string Plain(string text) => Regex.Replace(Regex.Replace(text.ToLowerInvariant(), @"[^\p{L}\p{N}\s']", " "), @"\s+", " ").Trim();

    [GeneratedRegex(@"\b(?:first|second|third|fourth|last|former|latter)\b")]
    private static partial Regex Ordinal();

    [GeneratedRegex(@"^(?:(?:no|nope|nah)(?:\s+(?:thanks|thank you))?|don't|leave it|never ?mind|neither|cancel|forget it)[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex No();

    [GeneratedRegex(@"^(?:yes|yeah|yep|yup|sure|ok|okay|please|do it|go ahead|close it)(?:[,\s]+(?:sir|please|do it|go ahead|close it|jarvis|thanks|thank you))*[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Yes();

    [GeneratedRegex(@"^(?:i(?! (?:want|need|would like))|i'm|i've|you|you're|he|she|they|we|it|it's|that's|what|what's|who|why|how|when|where|which|is|are|was|do|does|did|have|has|tell|explain|thanks|thank|yes|no|good|nice|great|remember|write|say)\b")]
    private static partial Regex Talk();

    [GeneratedRegex(@"\b(?:it|that|this|them|one|window|screen|app)\b")]
    private static partial Regex Pointer();
}
