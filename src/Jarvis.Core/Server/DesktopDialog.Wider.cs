using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>The wider orders: several windows at once, layouts, workspaces, the browser, and what's inside a window.</summary>
public sealed partial class DesktopDialog
{
    private const string NeedsUpdate = "I can't move windows yet: log out of Ubuntu and back in once, so my new desktop extension starts.";
    private static string NewGroup() => Guid.NewGuid().ToString("N")[..8];
    private static ContextOrder Order(DesktopKind kind, string name, string value = "") => new(OrderVerb.Act, kind, new(RefKind.Named, name), value);
    private static string List(IReadOnlyList<string> names) => names.Count < 2 ? names.FirstOrDefault() ?? "" : string.Join(", ", names.SkipLast(1)) + " and " + names[^1];

    private async Task<DialogReply?> WiderAsync(ContextOrder order, string request, DateTime now, CancellationToken ct)
    {
        switch (order.Kind)
        {
            case DesktopKind.Arrange: return await ArrangeAsync(order, request, now, ct).ConfigureAwait(false);
            case DesktopKind.AllBack: return await AllBackAsync(request, now, ct).ConfigureAwait(false);
            case DesktopKind.SaveLayout or DesktopKind.RestoreLayout or DesktopKind.ForgetLayout or DesktopKind.ListLayouts:
                return await LayoutAsync(order, request, now, ct).ConfigureAwait(false);
            case DesktopKind.Workspace: return await WorkspaceAsync(order.Value, request, now, ct).ConfigureAwait(false);
            case DesktopKind.Lock or DesktopKind.ListSound or DesktopKind.SetSound:
                var told = await desktop.DoAsync(new(order.Kind, Value: order.Value), ct).ConfigureAwait(false);
                if (order.Kind != DesktopKind.ListSound) memory.Add(new ActionRecord(now, order.Kind.ToString(), request, told.Ok, told.Say) { Value = order.Value });
                return new(told.Say, told.Ok);
            case DesktopKind.Settings:
                var asked = await desktop.DoAsync(new(DesktopKind.Settings, Value: order.Value), ct).ConfigureAwait(false);
                return !asked.Ok ? new(asked.Say, false) : await ShownAsync(w => w.AppId.Contains("Settings", StringComparison.Ordinal), request, now, ct).ConfigureAwait(false) ? new("The settings are open.", true) : new("I asked for the settings, but no window came up.", false);
            case DesktopKind.Browser when order.Value == "new_window": return await AnotherAsync(request, now, ct).ConfigureAwait(false);
            case DesktopKind.Browser: return await BrowserAsync(order.Value, request, now, ct, order.Target.Name).ConfigureAwait(false);
            case DesktopKind.Click or DesktopKind.DoubleClick or DesktopKind.RightClick or DesktopKind.Drag:
                return await ClickAsync(order, request, now, ct).ConfigureAwait(false);
            case DesktopKind.ReadScreen:
                return await desktop.ReadAsync("", ct).ConfigureAwait(false) is { } seen ? new(ScreenSpeech.Tell(seen), true, true) : new(await WhyNoReadingAsync(ct).ConfigureAwait(false), false);
            case DesktopKind.Press when order.Value is "copy" or "paste": return await CopyPasteAsync(order.Value, request, now, ct).ConfigureAwait(false);
            case DesktopKind.ReadClipboard:
                var clip = await desktop.DoAsync(new(DesktopKind.ReadClipboard), ct).ConfigureAwait(false);
                return new(!clip.Ok ? clip.Say : clip.Say.Length == 0 ? "The clipboard is empty." : $"It says: {(clip.Say.Length > 400 ? clip.Say[..400] + "…" : clip.Say)}", clip.Ok, true);
            case DesktopKind.SetClipboard:
                var set = await desktop.DoAsync(new(DesktopKind.SetClipboard, Value: order.Value), ct).ConfigureAwait(false);
                var now2 = set.Ok ? await desktop.DoAsync(new(DesktopKind.ReadClipboard), ct).ConfigureAwait(false) : set;
                return !set.Ok ? new(set.Say, false) : now2.Say == order.Value ? new(order.Value.Length == 0 ? "The clipboard is empty now." : "It's on the clipboard.", true) : new("I tried, but the clipboard didn't take it.", false);
            default: return null;
        }
    }

    /// <summary>"Open another one": one more window of the app he's in, by the key nearly every app has for it.</summary>
    private async Task<DialogReply> AnotherAsync(string request, DateTime now, CancellationToken ct)
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        if (desk.Front is not { } front) return new("Another what? Nothing is open in front.", false);
        var pressed = await desktop.DoAsync(new(DesktopKind.Press, Value: "ctrl+n"), ct).ConfigureAwait(false);
        return !pressed.Ok ? new(pressed.Say, false) : await ShownAsync(w => w.AppId == front.AppId && desk.Window(w.Id) is null, request, now, ct).ConfigureAwait(false)
            ? new($"Another {front.App} window is open.", true) : new($"I pressed the keys for another {front.App} window, but none came up.", false);
    }

    /// <summary>A folder he opened (FileTalk): its window, in front and remembered like any other.</summary>
    public Task<bool> FolderShownAsync(string name, string request, DateTime now, CancellationToken ct) =>
        ShownAsync(w => (w.AppId.Contains("Nautilus", StringComparison.OrdinalIgnoreCase) || w.App is "Files") && UiMatch.Same(w.Title, name), request, now, ct);

    private async Task<bool> ShownAsync(Func<WindowInfo, bool> its, string request, DateTime now, CancellationToken ct)
    {
        for (var i = 0; i < 24; i++)
        {
            if (await desktop.StateAsync(ct).ConfigureAwait(false) is { } desk && (desk.Front is { } f && its(f) ? f : desk.Windows.FirstOrDefault(its)) is { } w)
            {
                if (!w.Focused) { await desktop.DoAsync(new(DesktopKind.SwitchTo, w.App, "", w.Id, w.AppId), ct).ConfigureAwait(false); if (i < 23) { await _wait(TimeSpan.FromMilliseconds(150), ct).ConfigureAwait(false); continue; } }
                memory.Add(new ActionRecord(now, nameof(DesktopKind.Open), request, true, $"{w.App} is open.") { App = w.App, AppId = w.AppId, WindowId = w.Id });
                return w.Focused;
            }
            await _wait(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
        }
        return false;
    }

    // ------------------------------------------------------------ several windows

    private async Task<DialogReply> ArrangeAsync(ContextOrder order, string request, DateTime now, CancellationToken ct)
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        if (desk.Screens is null) return new(NeedsUpdate, false);
        var who = new List<Subject>();
        if (order.Target.Kind == RefKind.Several)
            foreach (var name in order.Target.Name.Split('|'))
            {
                var one = ContextResolver.Resolve(new(OrderVerb.Act, DesktopKind.Open, name == "it" ? new(RefKind.It) : new(RefKind.Named, name)), desk, memory, now);
                if (one.Subjects.Count == 0) return new(one.Say ?? one.Ask ?? $"I can't find an app called {name} on this machine.", false);
                who.Add(one.Subjects[0]);
            }
        else if (order.Target.Kind == RefKind.All) who.AddRange(desk.Windows.Where(w => !w.Minimized && w.Workspace == desk.Workspace).Take(6).Select(Subject.Of));
        else
        {
            var both = ContextResolver.Resolve(new(OrderVerb.Act, DesktopKind.Place, new(RefKind.Both)), desk, memory, now);
            if (both.Subjects.Count == 0) return new(both.Say ?? "Which windows do you mean?", false);
            who.AddRange(both.Subjects.Reverse()); // the one he spoke of first goes on the left
        }
        who = who.DistinctBy(s => s.Window?.Id ?? s.AppId).ToList();
        if (who.Count == 0) return new("There are no windows to arrange.", false);
        if (who.Count == 1 && order.Target.Kind != RefKind.All) return new($"That's only {who[0].App}. Which other one?", false);

        var group = NewGroup();
        var screen = desk.ScreenOf(who.FirstOrDefault(s => s.Window is not null)?.Window ?? desk.Front)!;
        var boxes = Placement.Several(order.Value, who.Count).Select(p => p.On(screen.Work)).ToList();
        var failed = new List<string>();
        // First everything that isn't open; an app takes the front as it comes up, and may move the others about.
        for (var i = 0; i < who.Count; i++)
        {
            if (who[i].Window is not null) continue;
            var opened = await WindowAsync(DesktopKind.Open, "", who[i], request, now.AddMilliseconds(i), ct, group: group).ConfigureAwait(false);
            if (!opened.Ok) return opened;
            if (await desktop.StateAsync(ct).ConfigureAwait(false) is { } later && later.OfApp(who[i].AppId) is { } w) who[i] = Subject.Of(w);
        }
        for (var i = 0; i < who.Count; i++)
        {
            var r = await WindowAsync(DesktopKind.Place, "@" + boxes[i], who[i], request, now.AddMilliseconds(10 + i), ct, group: group).ConfigureAwait(false);
            if (!r.Ok) failed.Add(r.Say);
        }
        // Two next to each other, and one won't go as narrow as its share: the other one gives way, so neither covers the other.
        if (who.Count == 2 && !order.Value.StartsWith("rows", StringComparison.Ordinal) && failed.Count == 0 && await desktop.StateAsync(ct).ConfigureAwait(false) is { } now2
            && now2.Window(who[0].Window?.Id ?? "")?.Frame is { } a && now2.Window(who[1].Window?.Id ?? "")?.Frame is { } b)
        {
            var work = screen.Work;
            if (a.Right > b.X + 24 && work.Right - a.Right >= 200) await WindowAsync(DesktopKind.Place, $"@{new Box(a.Right, work.Y, work.Right - a.Right, work.Height)}", who[1], request, now.AddMilliseconds(20), ct, group: group).ConfigureAwait(false);
            else if (b.Right > work.Right + 24 && work.Width - b.Width >= 200)
            {
                await WindowAsync(DesktopKind.Place, $"@{new Box(work.Right - b.Width, work.Y, b.Width, work.Height)}", who[1], request, now.AddMilliseconds(20), ct, group: group).ConfigureAwait(false);
                await WindowAsync(DesktopKind.Place, $"@{new Box(work.X, work.Y, work.Width - b.Width, work.Height)}", who[0], request, now.AddMilliseconds(21), ct, group: group).ConfigureAwait(false);
            }
        }
        if (failed.Count > 0) return new(string.Join(" ", failed), false);
        var rows = order.Value.StartsWith("rows", StringComparison.Ordinal);
        return new(who.Count == 2 ? $"{who[0].App} is {(rows ? "at the top" : "on the left")} and {who[1].App} {(rows ? "at the bottom" : "on the right")}." : $"{List(who.Select(w => w.App).ToList())} are arranged.", true);
    }

    private static string Placed(string app, string value) => value.Split(' ')[0] switch
    {
        "~smaller" or "~bigger" or "~narrower" or "~wider" or "~taller" or "~shorter" => $"{app} is {value.Split(' ')[0][1..]} now.",
        ['~', ..] => $"Moved {app} {value.Split(' ')[0][1..]}.",
        ['@', ..] => $"{app} is back where it was.",
        _ => $"{app} is {Placement.Describe(value)}.",
    };

    /// <summary>Takes back everything done together, the last first.</summary>
    private async Task<DialogReply> TakeBackAllAsync(string group, string request, DateTime now, CancellationToken ct)
    {
        var done = memory.All().Where(a => a.Group == group && a is { Ok: true, Undone: false, UndoOf: "" }).ToList();
        var (back, failed) = (new List<string>(), new List<string>());
        // A window placed twice goes back once, to how it was before the first time.
        foreach (var a in done.GroupBy(a => (a.WindowId, a.Kind)).Select(g => g.First()).Reverse())
        {
            var r = await TakeBackAsync(a, request, now.AddMilliseconds(back.Count), ct).ConfigureAwait(false);
            if (r is { Ok: true }) back.Add(a.App); else failed.Add(r?.Say ?? $"{a.App} didn't go back.");
        }
        if (failed.Count == 0) foreach (var a in done) memory.MarkUndone(a.Id);
        var names = back.Distinct().Reverse().ToList();
        return failed.Count > 0 ? new(string.Join(" ", failed), false) : new($"{List(names)} {(names.Count == 1 ? "is" : "are")} back as {(names.Count == 1 ? "it was" : "they were")}.", true);
    }

    // ------------------------------------------------------------ layouts

    private async Task<DialogReply> LayoutAsync(ContextOrder order, string request, DateTime now, CancellationToken ct)
    {
        var saved = _layouts.Named;
        var known = saved.Count == 0 ? "You haven't saved a layout yet. Arrange your windows and say: save this layout as programming." : $"I have {List(saved.Select(l => l.Name).ToList())}.";
        switch (order.Kind)
        {
            case DesktopKind.ListLayouts:
                return new(known, true);
            case DesktopKind.ForgetLayout:
                return _layouts.Forget(order.Value) ? new($"I've forgotten the {order.Value} layout.", true) : new($"I don't have a layout called {order.Value}. {known}", false);
            case DesktopKind.SaveLayout:
                if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
                if (desk.Screens is null) return new(NeedsUpdate, false);
                if (desk.Windows.Count == 0) return new("There are no windows open to save.", false);
                var name = order.Value.Length == 0 ? "usual" : order.Value;
                _layouts.Save(LayoutBook.Snapshot(name, desk, now));
                return new($"Saved as your {name} layout: {List(desk.Windows.Select(w => w.App).Distinct().ToList())}.", true);
            default:
                var layout = order.Value.Length == 0 ? _layouts.Find("usual") ?? (saved.Count == 1 ? saved[0] : null) : _layouts.Find(order.Value);
                if (layout is null) return new(order.Value.Length == 0 ? $"Which one? {known}" : $"I don't have a layout called {order.Value}. {known}", false);
                var (missing, problems) = await RestoreAsync(layout, true, request, now, ct).ConfigureAwait(false);
                return problems.Count + missing.Count > 0 ? new($"Your {layout.Name} layout is partly back. {string.Join(" ", problems.Concat(missing.Select(m => $"{m} didn't open.")))}", false)
                    : new($"Your {layout.Name} layout is ready: {List(layout.Windows.Select(w => w.App).Distinct().ToList())}.", true);
        }
    }

    /// <summary>"Put everything back the way it was": how the desktop stood before the changes of the last while began.</summary>
    private async Task<DialogReply> AllBackAsync(string request, DateTime now, CancellationToken ct)
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        if (_layouts.Before is not { } before) return new("I haven't moved anything, so there's nothing to put back.", false);
        var (missing, problems) = await RestoreAsync(before, false, request, now, ct).ConfigureAwait(false);
        var ids = before.Windows.Select(w => w.WindowId).ToHashSet();
        var since = desk.Windows.Where(w => !ids.Contains(w.Id) && before.Windows.All(b => b.AppId != w.AppId)).Select(Subject.Of).ToList();
        if (problems.Count > 0) return new(string.Join(" ", problems), false);
        var gone = missing.Count > 0 ? $" {List(missing)} {(missing.Count == 1 ? "has" : "have")} been closed since." : "";
        var said = before.Windows.Count > missing.Count ? "Everything is back the way it was." + gone : gone.TrimStart();
        if (since.Count == 0) return new(said.Length == 0 ? "There was nothing open before." : said, true);
        // Closing could lose work, so that part is asked.
        _pending = (new(OrderVerb.Act, DesktopKind.Close, new(RefKind.All)), request, since, true, now + AnswerWithin);
        var names = since.Select(s => s.App).Distinct().ToList();
        return new($"{said} {List(names)} {(names.Count == 1 ? "wasn't" : "weren't")} open before. Shall I close {(names.Count == 1 ? "it" : "them")}?".TrimStart(), true);
    }

    private async Task<(List<string> Missing, List<string> Problems)> RestoreAsync(Layout layout, bool open, string request, DateTime now, CancellationToken ct)
    {
        var (missing, problems, taken, group, step) = (new List<string>(), new List<string>(), new HashSet<string>(), NewGroup(), 0);
        // The window that was in front is first in the list, so it's done last and ends up in front.
        foreach (var p in layout.Windows.Reverse())
        {
            if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) { problems.Add(desktop.Away); break; }
            var w = desk.Window(p.WindowId) is { } same && same.AppId == p.AppId && taken.Add(same.Id) ? same : desk.Windows.FirstOrDefault(x => x.AppId == p.AppId && taken.Add(x.Id));
            Task<DialogReply> Do(DesktopKind kind, Subject s, string value = "") => WindowAsync(kind, value, s, request, now.AddMilliseconds(step++), ct, group: group);
            if (w is null)
            {
                if (!open) { missing.Add(p.App); continue; }
                if (!(await Do(DesktopKind.Open, new(p.App, p.AppId, null)).ConfigureAwait(false)).Ok) { missing.Add(p.App); continue; }
                desk = await desktop.StateAsync(ct).ConfigureAwait(false) ?? desk;
                if ((w = desk.Windows.FirstOrDefault(x => x.AppId == p.AppId && taken.Add(x.Id))) is null) { missing.Add(p.App); continue; }
            }
            var subject = Subject.Of(w);
            if (p.Workspace != w.Workspace && p.Workspace >= 0 && p.Workspace <= desk.Workspaces) await Do(DesktopKind.ToWorkspace, subject, (p.Workspace + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            var work = (desk.Screens?.FirstOrDefault(s => s.Index == p.Screen) ?? desk.ScreenOf(null))?.Work;
            DialogReply? r = null;
            if (p.Place is { } place && work is not null && !p.Maximized && !p.Fullscreen && !p.Minimized) r = await Do(DesktopKind.Place, subject, "@" + place.On(work)).ConfigureAwait(false);
            else
            {
                if (p.Screen != w.Monitor && p.Screen < desk.Monitors) await Do(DesktopKind.MoveTo, subject, (p.Screen + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                r = await Do(p.Minimized ? DesktopKind.Minimize : p.Fullscreen ? DesktopKind.Fullscreen : p.Maximized ? DesktopKind.Maximize : DesktopKind.Restore, subject).ConfigureAwait(false);
            }
            if (!r.Ok) problems.Add(r.Say);
        }
        // An app that had to be opened came up over the others: the one that was in front goes back there.
        if (layout.Windows.FirstOrDefault(p => !p.Minimized) is { } top && await desktop.StateAsync(ct).ConfigureAwait(false) is { } end && end.Workspace == Math.Max(top.Workspace, 0)
            && (end.Window(top.WindowId) is { } t && t.AppId == top.AppId ? t : end.OfApp(top.AppId)) is { Focused: false, Minimized: false } first)
            await desktop.DoAsync(new(DesktopKind.SwitchTo, first.App, "", first.Id, first.AppId), ct).ConfigureAwait(false);
        return (missing, problems);
    }

    // ------------------------------------------------------------ workspaces

    private static int? Space(string which, int now, int count)
    {
        var n = which switch { "next" => now + 1, "previous" => now - 1, var d when int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var x) => x - 1, _ => -1 };
        return n >= 0 && n < count ? n : null;
    }

    private async Task<DialogReply> WorkspaceAsync(string which, string request, DateTime now, CancellationToken ct, string undoOf = "")
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        if (Space(which, desk.Workspace, desk.Workspaces) is not { } to) return new(desk.Workspaces == 1 ? "There's only one workspace." : $"There are only {desk.Workspaces} workspaces, and you're on number {desk.Workspace + 1}.", false);
        var done = await desktop.DoAsync(new(DesktopKind.Workspace, Value: to.ToString(CultureInfo.InvariantCulture)), ct).ConfigureAwait(false);
        var there = false;
        for (var i = 0; done.Ok && !there && i < 10; i++)
        {
            there = (await desktop.StateAsync(ct).ConfigureAwait(false))?.Workspace == to;
            if (!there) await _wait(TimeSpan.FromMilliseconds(150), ct).ConfigureAwait(false);
        }
        memory.Add(new ActionRecord(now, nameof(DesktopKind.Workspace), request, there, "") { Value = (desk.Workspace + 1).ToString(CultureInfo.InvariantCulture), UndoOf = undoOf });
        return there ? new($"You're on workspace {to + 1}.", true) : new(done.Ok ? "I tried, but the workspace didn't change." : done.Say, false);
    }

    // ------------------------------------------------------------ the browser

    private async Task<DialogReply> BrowserAsync(string what, string request, DateTime now, CancellationToken ct, string which = "")
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        var browser = which is not ("" or "browser") ? desk.Windows.FirstOrDefault(w => ComputerOrders.IsBrowser(w.AppId) && w.App.Contains(which, StringComparison.OrdinalIgnoreCase)) : desk.Front is { } f && ComputerOrders.IsBrowser(f.AppId) ? f : desk.Windows.FirstOrDefault(w => ComputerOrders.IsBrowser(w.AppId));
        DialogReply Remember(bool ok, string say, WindowInfo? w)
        {
            memory.Add(new ActionRecord(now, nameof(DesktopKind.Browser), request, ok, say) { App = w?.App ?? "", AppId = w?.AppId ?? "", WindowId = w?.Id ?? "", Value = what });
            return new(say, ok);
        }
        if (what.StartsWith("url:", StringComparison.Ordinal))
        {
            var url = new Uri(what[4..]);
            var site = url.Query.Length > 0 ? "the search" : url.Host.Replace("www.", "");
            var asked = await desktop.DoAsync(new(DesktopKind.OpenUrl, Value: what[4..]), ct).ConfigureAwait(false);
            if (!asked.Ok) return Remember(false, asked.Say, browser);
            var focused = false;
            for (var i = 0; i < 60; i++)
            {
                await _wait(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
                if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } later || later.Windows.FirstOrDefault(w => ComputerOrders.IsBrowser(w.AppId)) is not { } w) continue;
                if (!w.Focused && !focused) { focused = true; await desktop.DoAsync(new(DesktopKind.SwitchTo, w.App, "", w.Id, w.AppId), ct).ConfigureAwait(false); }
                // Seen when a new window came or its title changed; a page can take a while, so the words say no more than that.
                if (w is { Focused: true, Minimized: false } && (browser is null || w.Id != browser.Id || w.Title != browser.Title)) return Remember(true, $"{w.App} has opened {site}.", w);
                if (i >= 24 && w.Focused) return Remember(true, $"I've sent {site} to {w.App}, but its page hasn't changed yet.", w);
            }
            return Remember(false, $"I asked for {site}, but no browser window came up.", null);
        }
        if (browser is null) return new(which is "" or "browser" ? "No browser is open." : $"{char.ToUpperInvariant(which[0])}{which[1..]} isn't open.", false);
        if (!browser.Focused && !(await WindowAsync(DesktopKind.SwitchTo, "", Subject.Of(browser), request, now, ct).ConfigureAwait(false)).Ok) return new($"I couldn't bring {browser.App} to the front.", false);
        if (what == "tabs")
        {
            var names = (await desktop.ReadAsync(browser.Id, ct).ConfigureAwait(false))?.Things.Where(t => t.Role.EndsWith("tab", StringComparison.Ordinal) && t.At is { Y: < 120 }).Select(t => t.Name).ToList();
            return names is null or { Count: 0 } ? new($"I can't see {browser.App}'s tabs yet.", false) : new(names.Count == 1 ? $"One: {names[0]}." : $"{names.Count} tabs: {List(names.Take(8).ToList())}{(names.Count > 8 ? $", and {names.Count - 8} more" : "")}.", true, true);
        }
        if (what.StartsWith("close:", StringComparison.Ordinal))
        {
            var there = await BrowserAsync("tab:" + what[6..], request, now, ct).ConfigureAwait(false);
            return there.Ok ? await BrowserAsync("close_tab", request, now.AddMilliseconds(1), ct).ConfigureAwait(false) : there;
        }
        if (what == "video_full")
        {
            var done = await desktop.DoAsync(new(DesktopKind.Press, Value: "f"), ct).ConfigureAwait(false);
            for (var i = 0; done.Ok && i < 10; i++)
            {
                await _wait(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                if ((await desktop.StateAsync(ct).ConfigureAwait(false))?.Window(browser.Id) is { Fullscreen: true }) return Remember(true, "The video is full screen.", browser);
            }
            return Remember(false, done.Ok ? "I pressed the key for it, but the video didn't go full screen." : done.Say, browser);
        }
        if (what.StartsWith("tab:", StringComparison.Ordinal))
        {
            if (await desktop.ReadAsync(browser.Id, ct).ConfigureAwait(false) is not { } seen) return new($"I can't see {browser.App}'s tabs yet. Close it and open it again, so it lets me read them.", false);
            // The browser's own, along the top; a web page can have things called tabs too.
            var tabs = seen.Things.Where(t => t.Role.EndsWith("tab", StringComparison.Ordinal) && t.At is not { Y: >= 120 }).ToList();
            var tab = ComputerOrders.Counted(what[4..] + " tab") is { } nth ? tabs.OrderBy(t => t.At?.X ?? 0).ElementAtOrDefault(nth.Index < 0 ? tabs.Count - 1 : nth.Index) : UiMatch.Find(what[4..], tabs).FirstOrDefault();
            if (tab is null) return new(tabs.Count == 0 ? $"I can't see any tabs in {browser.App}." : $"I don't see a tab called {what[4..]}. There's {List(tabs.Take(6).Select(t => t.Name).ToList())}.", false, true);
            var picked = await desktop.DoAsync(new(DesktopKind.Click, tab.Name, tab.Role, browser.Id, tab.Path), ct).ConfigureAwait(false);
            if (!picked.Ok) return Remember(false, picked.Say, browser);
            for (var i = 0; i < 10; i++)
            {
                if ((await desktop.StateAsync(ct).ConfigureAwait(false))?.Window(browser.Id) is { } w && UiMatch.Same(w.Title, tab.Name)) return Remember(true, $"You're on the {what[4..]} tab.", browser);
                await _wait(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
            }
            return Remember(false, $"I chose the {what[4..]} tab, but {browser.App} didn't switch to it.", browser);
        }
        var keys = what switch
        {
            "new_tab" => "ctrl+t", "close_tab" => "ctrl+w", "reopen_tab" => "ctrl+shift+t", "next_tab" => "ctrl+page down", "previous_tab" => "ctrl+page up", "back" => "alt+left", "forward" => "alt+right",
            "top" => "ctrl+home", "bottom" => "ctrl+end", "bookmark" => "ctrl+d", "mute_tab" => "ctrl+m", "zoom_in" => "ctrl+=", "zoom_out" => "ctrl+-", "zoom_reset" => "ctrl+0",
            "private" => browser.App.Contains("Firefox", StringComparison.OrdinalIgnoreCase) ? "ctrl+shift+p" : "ctrl+shift+n", _ => "ctrl+r",
        };
        var pressed = await desktop.DoAsync(new(DesktopKind.Press, Value: keys), ct).ConfigureAwait(false);
        if (!pressed.Ok) return Remember(false, pressed.Say, browser);
        if (what switch { "reload" => "Reloading the page.", "top" => "At the top.", "bottom" => "At the bottom.", "zoom_in" => "Zoomed in.", "zoom_out" => "Zoomed out.", "zoom_reset" => "Back to the normal size.",
                "bookmark" => "The bookmark box is open: press Done to keep it.", "mute_tab" => "I switched that tab's sound.", _ => null } is { } simple) return Remember(true, simple, browser);
        if (what == "private")
            return await ShownAsync(w => w.Id != browser.Id && w.AppId == browser.AppId && desk.Window(w.Id) is null, request, now, ct).ConfigureAwait(false) ? new("A private window is open.", true) : Remember(false, "I pressed the keys for a private window, but none came up.", browser);
        for (var i = 0; i < 15; i++)
        {
            await _wait(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
            if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } later) continue;
            if (later.Window(browser.Id) is not { } w) return Remember(true, $"That was the last tab, so {browser.App} closed.", browser);
            if (w.Title != browser.Title) return Remember(true, what switch { "new_tab" => "New tab.", "close_tab" => "Closed the tab.", "reopen_tab" => "The tab is back.", "back" => "Went back.", "forward" => "Went forward.", _ => "Switched tabs." }, browser);
        }
        return Remember(false, $"I pressed the keys for it, but {browser.App} looks the same as before.", browser);
    }

    private async Task<DialogReply> CopyPasteAsync(string which, string request, DateTime now, CancellationToken ct)
    {
        var terminal = (await desktop.StateAsync(ct).ConfigureAwait(false))?.Front is { } front && ComputerOrders.IsTerminal(front.AppId); // there, ctrl+c ends a program
        async Task<string?> Clip() => await desktop.DoAsync(new(DesktopKind.ReadClipboard), ct).ConfigureAwait(false) is { Ok: true } c ? c.Say : null;
        var before = which == "copy" ? await Clip().ConfigureAwait(false) : null;
        var done = await PlainAsync(new(OrderVerb.Act, DesktopKind.Press, new(RefKind.None), $"ctrl+{(terminal ? "shift+" : "")}{(which == "copy" ? "c" : "v")}"), request, now, ct).ConfigureAwait(false);
        if (!done.Ok) return done;
        if (which == "paste") return new("Pasted.", true);
        for (var i = 0; i < 5; i++)
        {
            await _wait(TimeSpan.FromMilliseconds(120), ct).ConfigureAwait(false);
            if (await Clip().ConfigureAwait(false) is { Length: > 0 } now2 && now2 != before) return new("Copied.", true);
        }
        return string.IsNullOrEmpty(before) ? new("Nothing was copied. Is something selected?", false) : new("The clipboard is the same as before. Either that was already on it, or nothing is selected.", true);
    }

    // ------------------------------------------------------------ what's in a window

    private async Task<string> WhyNoReadingAsync(CancellationToken ct) =>
        await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk ? desktop.Away
        : desk.Front is not { } front ? "There's no window in front."
        : $"{front.App} is in front, but it doesn't let me read what's in it.";

    private async Task<DialogReply> ClickAsync(ContextOrder order, string request, DateTime now, CancellationToken ct, bool confirmed = false)
    {
        if (await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return new(desktop.Away, false);
        if (order.Target.Kind == RefKind.None) return await PlainAsync(order, request, now, ct).ConfigureAwait(false); // where the pointer is
        // "Click 7 in the calculator": that window comes to the front first, so he sees what happens there.
        if (InWindow().Match(order.Target.Name) is { Success: true } m && desk.Named(m.Groups["app"].Value) is { } other)
        {
            if (!other.Focused && await WindowAsync(DesktopKind.SwitchTo, "", Subject.Of(other), request, now, ct).ConfigureAwait(false) is { Ok: false } not) return not;
            order = order with { Target = new(RefKind.Named, m.Groups["what"].Value) };
            desk = await desktop.StateAsync(ct).ConfigureAwait(false) ?? desk;
        }
        if (await desktop.ReadAsync("", ct).ConfigureAwait(false) is not { } seen) return new(await WhyNoReadingAsync(ct).ConfigureAwait(false), false);
        var found = ComputerOrders.Counted(order.Target.Name) is { } nth ? Nth(nth.Index, nth.Kind, seen.Things) : UiMatch.Find(order.Target.Name, seen.Things);
        // A page that has just been opened has its title before its contents.
        for (var i = 0; found.Count == 0 && i < 8 && desk.Front is { } page && ComputerOrders.IsBrowser(page.AppId) && memory.Last is { Kind: nameof(DesktopKind.Browser) or nameof(DesktopKind.Click) } just && now - just.At < TimeSpan.FromSeconds(10); i++)
        {
            await _wait(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
            if (await desktop.ReadAsync("", ct).ConfigureAwait(false) is not { } more) break;
            seen = more;
            found = ComputerOrders.Counted(order.Target.Name) is { } again ? Nth(again.Index, again.Kind, seen.Things) : UiMatch.Find(order.Target.Name, seen.Things);
        }
        if (found.Count == 0) return new($"I don't see {order.Target.Name} in {seen.App}.", false);
        var thing = found[0];
        if (order.Kind is DesktopKind.Click or DesktopKind.DoubleClick && !confirmed && ComputerOrders.Risky(thing.Name))
        {
            _pending = (order, request, [], true, now + AnswerWithin);
            return new($"Shall I click \"{thing.Name}\" in {seen.App}?", true);
        }
        var value = thing.Role;
        if (order.Kind == DesktopKind.Drag)
        {
            if (UiMatch.Find(order.Value, seen.Things) is not [var onto, ..]) return new($"I don't see {order.Value} in {seen.App}.", false);
            value = onto.Path;
        }
        var front = desk.Front;
        var done = await desktop.DoAsync(new(order.Kind, thing.Name, value, front?.Id ?? "", thing.Path), ct).ConfigureAwait(false);
        var changed = false;
        for (var i = 0; done.Ok && !changed && i < 6; i++)
        {
            await _wait(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
            if (await desktop.StateAsync(ct).ConfigureAwait(false) is { } later && (later.Front?.Id != front?.Id || later.Front?.Title != front?.Title || later.Windows.Count != desk.Windows.Count)) changed = true;
            else changed = await desktop.ReadAsync("", ct).ConfigureAwait(false) is { } again && !again.Things.SequenceEqual(seen.Things);
        }
        var verb = order.Kind switch { DesktopKind.DoubleClick => "Double-clicked", DesktopKind.RightClick => "Right-clicked", DesktopKind.Drag => "Dragged", _ => "Clicked" };
        var say = !done.Ok ? done.Say : $"{verb} {thing.Name}.{(changed ? "" : " I can't tell from here what it did, though.")}";
        memory.Add(new ActionRecord(now, order.Kind.ToString(), request, done.Ok, say));
        return new(say, done.Ok);
    }

    /// <summary>The first, second or last video, result or link of the page, from top to bottom. A result's heading and its link carry the same words; the site's own menus have no heading.</summary>
    private static IReadOnlyList<UiThing> Nth(int index, string kind, IReadOnlyList<UiThing> things)
    {
        var page = things.FirstOrDefault(t => t.Role == "document web");
        var inside = things.Where(t => t.At is not null && t.Name.Length > 2 && (page is null || t.Path.StartsWith(page.Path + "/", StringComparison.Ordinal))).ToList();
        var links = inside.Where(t => t.Role == "link").ToList();
        var titled = links.Where(l => inside.Any(h => h.Role == "heading" && h.Name.Trim() == l.Name.Trim())).ToList();
        var from = (kind == "link" || titled.Count == 0 ? links : titled).DistinctBy(t => (t.Name, t.At!.Y)).OrderBy(t => t.At!.Y).ThenBy(t => t.At!.X).ToList();
        return from.ElementAtOrDefault(index < 0 ? from.Count - 1 : index) is { } it ? [it] : [];
    }

    [GeneratedRegex(@"^(?<what>.+?)\s+(?:in|on)\s+(?:the\s+|my\s+)?(?<app>[\w' -]+)$")]
    private static partial Regex InWindow();

    /// <summary>The text of the window in front, for a question about it. It may be a web page, so whoever reads it must have no tools.</summary>
    public async Task<string?> ScreenTextAsync(CancellationToken ct) => await desktop.ReadAsync("", ct).ConfigureAwait(false) is { Things.Count: > 0 } seen ? ScreenSpeech.Text(seen, 3000) : null;
}

/// <summary>Which thing in a window he means: "save", "the sign in button", "the YouTube tab".</summary>
public static class UiMatch
{
    private static readonly (string Word, string[] Roles)[] Kinds =
    [
        ("button", ["button", "push button", "toggle button"]), ("link", ["link"]), ("tab", ["page tab", "tab"]), ("menu", ["menu", "menu item", "menu button"]), ("checkbox", ["check box", "switch"]),
        ("check box", ["check box", "switch"]), ("switch", ["switch", "toggle button", "check box"]), ("option", ["radio button", "menu item", "list item"]), ("item", ["list item", "menu item"]), ("icon", ["icon", "image", "button"]),
        ("field", ["entry", "text"]), ("box", ["entry", "text", "check box"]),
    ];

    /// <summary>The matches, best first: the exact name before a part of it, something to press before plain text.</summary>
    public static IReadOnlyList<UiThing> Find(string spoken, IReadOnlyList<UiThing> things)
    {
        var said = Regex.Replace(spoken.Trim().ToLowerInvariant(), @"^(?:the|a|an|on)\s+", "").Trim('"', '\'');
        string[]? roles = null;
        foreach (var (word, of) in Kinds)
            if (said.EndsWith(" " + word, StringComparison.Ordinal)) { (said, roles) = (said[..^(word.Length + 1)], of); break; }
        var want = AppMatcher.Squash(said);
        if (want.Length == 0) return things.Where(t => said.Length > 0 && t.Name.Trim() == said).OrderByDescending(t => t.Pressable).ToList(); // "+", "="
        int Score(UiThing t)
        {
            var name = AppMatcher.Squash(t.Name);
            var match = name.Length == 0 ? 0 : name == want ? 100 : name.StartsWith(want, StringComparison.Ordinal) ? 70
                : want.Length >= 3 && Regex.IsMatch(t.Name.ToLowerInvariant(), $@"(?<!\w){Regex.Escape(said)}(?!\w)") ? 60 : want.Length >= 5 && name.Contains(want, StringComparison.Ordinal) ? 40 : 0;
            return match == 0 ? 0 : match + (roles?.Contains(t.Role) == true ? 25 : 0) + (t.Pressable ? 15 : 0) - Math.Min(name.Length / 40, 10);
        }
        return things.Select(t => (t, s: Score(t))).Where(x => x.s > 0).OrderByDescending(x => x.s).Select(x => x.t).ToList();
    }

    /// <summary>A window's title belongs to a tab: "Inbox — Mozilla Firefox" and "Inbox".</summary>
    public static bool Same(string title, string tab) => AppMatcher.Squash(tab) is { Length: > 0 } t && AppMatcher.Squash(title).StartsWith(t.Length > 30 ? t[..30] : t, StringComparison.Ordinal);
}

/// <summary>What a window shows, said in a few sentences, or as text for the model.</summary>
public static class ScreenSpeech
{
    private static readonly HashSet<string> Buttons = ["button", "push button", "toggle button", "menu button"];

    /// <summary>In a browser, the page: what's around it (tabs, toolbars) is the same everywhere. From top to bottom, as it's read.</summary>
    private static ScreenReading Page(ScreenReading s) => s.Things.FirstOrDefault(t => t.Role == "document web") is { } page
        ? s with { Things = s.Things.Where(t => t.Path.StartsWith(page.Path + "/", StringComparison.Ordinal)).OrderBy(t => t.At?.Y ?? 0).ThenBy(t => t.At?.X ?? 0).ToList() } : s;

    public static string Tell(ScreenReading all)
    {
        var s = Page(all);
        var title = s.Title.Length > 0 && s.Title != s.App ? $", showing \"{s.Title}\"" : "";
        if (s.Things.Count == 0) return $"{s.App} is in front{title}. I can't see anything more in it.";
        var dialog = s.Things.FirstOrDefault(t => t.Role is "dialog" or "alert" && t.Name.Length > 0);
        var texts = s.Things.Where(t => !t.Pressable && t.Role is not ("dialog" or "alert" or "tool bar") && t.Name.Trim().Length > 2 && t.Name != s.Title).Select(t => t.Name.Trim()).Distinct().ToList();
        var buttons = s.Things.Where(t => Buttons.Contains(t.Role)).Select(t => t.Name).Distinct().Take(8).ToList();
        var say = $"{s.App} is in front{title}.";
        if (dialog is not null) say += $" There's a dialog: {dialog.Name}.";
        var text = string.Join(". ", texts);
        if (text.Length > 0) say += $" It says: {(text.Length > 350 ? text[..350] + "…" : text)}{(text.EndsWith('.') || text.Length > 350 ? "" : ".")}";
        return buttons.Count > 0 ? $"{say} Buttons: {string.Join(", ", buttons)}." : say;
    }

    public static string Text(ScreenReading all, int most)
    {
        var s = Page(all);
        var lines = $"{s.App}: {s.Title}\n" + string.Join('\n', s.Things.Select(t => t.Pressable ? $"[{t.Role}] {t.Name}" : t.Name).Distinct());
        return lines.Length > most ? lines[..most] : lines;
    }
}
