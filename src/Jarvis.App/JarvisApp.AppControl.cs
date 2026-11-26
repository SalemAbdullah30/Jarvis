using System.Text.Json.Nodes;
using Jarvis.App.Guide;
using Jarvis.Core.Desktop;
using Jarvis.Core.Screen;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Named things in desktop apps, without the model: "in Steam, show me where Battlefield 6 is" points at
/// it, "click Library" presses it, "type Battlefield 6" fills the search box. Everything goes through
/// Windows accessibility (no mouse, no keystrokes). The window is brought forward only when Salem names the app.
/// </summary>
internal sealed partial class JarvisApp
{
    /// <summary>The guide is showing one thing to look at (point_at), not working through a goal.</summary>
    private bool _guidePointOnly;

    private void RegisterAppControlTools(ToolRegistry r)
    {
        var app = new ToolParam("app", "string", "The app, e.g. Steam. Leave out for the window in front.", Required: false);

        r.Add(new ToolSpec("point_at",
            "Point at a named thing in an app window with the on-screen arrow: a game in Steam's list, a tab, a button, a menu item. " +
            "Use for \"show me where X is\", \"highlight X\", \"can you show me\" (give the thing's own name, e.g. \"Battlefield 6\", not a description).",
            [new ToolParam("thing", "string", "The name as it appears on screen, e.g. \"Battlefield 6\", \"Library\"."), app],
            Risk.Change, async (a, ct) => await PointAtNamedAsync(a.Text("thing") ?? "", a.Text("app"), ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("click_control",
            "Press a named button, tab, link or list item in an app window through its accessibility action (no mouse is used), e.g. Library in Steam. " +
            "Works on windows in the background too.",
            [new ToolParam("control", "string", "The name as it appears on screen, e.g. \"Library\"."), app],
            Risk.Change, async (a, ct) => await ClickNamedAsync(a.Text("control") ?? "", a.Text("app"), ct).ConfigureAwait(false), QuickAction: true));
    }

    /// <summary>The app he named, or the window in front (never JARVIS's own).</summary>
    private WindowInfo? PickWindow(string? app)
    {
        var windows = _pc!.Desktop.Windows().Where(w => w.Title != "JARVIS").ToList();
        if (app is not null) return WindowFinder.Find(windows, app, _pc.LastApp);
        var front = _pc.Desktop.Foreground();
        if (front is not null && front.Title != "JARVIS") return front;
        return _pc.LastApp is { } last ? WindowFinder.Find(windows, last) : null;
    }

    /// <summary>
    /// Finds a thing by its name in a window: every control and label Windows reports (not just the first
    /// 80), plus the page's own buttons and links when it's Brave. "Battlefield™ 6" matches "battlefield 6".
    /// </summary>
    private async Task<Uia.Found?> LocateAsync(WindowInfo window, string thing, CancellationToken ct)
    {
        _uia ??= new Uia();
        var hwnd = (IntPtr)window.Handle;
        var rect = Jarvis.App.Tools.DesktopControl.RectOf(window.Handle);
        var native = await Task.Run(() => _uia.Elements(hwnd, rect, max: 600, withText: true), ct).ConfigureAwait(false);
        var web = await WebElementsAsync(hwnd, ct).ConfigureAwait(false);
        var all = native.Concat(web.Items).ToList();
        var element = UiElements.Find(all.Select(f => f.Element).ToList(), thing);
        return element is null ? null : all.FirstOrDefault(f => f.Element == element);
    }

    private async Task<ToolResult> PointAtNamedAsync(string thing, string? app, CancellationToken ct)
    {
        thing = thing.Trim().TrimEnd('.', '?', '!');
        if (thing.Length == 0) return ToolResult.Fail("Tell me what to point at.");
        var window = PickWindow(app);
        if (window is null && app is not null) window = PickWindow(null); // "in my favorites" wasn't an app: look in the window in front
        if (window is null) return ToolResult.Fail("No app window is in front.");
        if (app is not null && _pc!.Desktop.Foreground()?.Handle != window.Handle)
        {
            // He named the app: bring it forward so the arrow points at something he can see.
            _pc.Desktop.Focus(window);
            await Task.Delay(350, ct).ConfigureAwait(false);
        }
        _pc!.NoteApp(window.App);

        var found = await LocateAsync(window, thing, ct).ConfigureAwait(false);
        if (found is not null)
        {
            await OnUi(() =>
            {
                EndGuide();
                _guidePointOnly = true;
                _guideWindow = (IntPtr)window.Handle;
                _guideStep = 1;
                var canDo = found.Element.CanDo && !Risky(found.Element.Name);
                ShowGuide(new GuideStep(1, $"{found.Element.Name} is here", canDo ? "Click it, or tap me and I'll do it." : "Click it.",
                    found.Element.Rect, canDo, Approximate: false, Heading: $"Here it is · {window.App}", Single: true), found);
                return true;
            }).ConfigureAwait(false);
            _actions.Write("point_at", new JsonObject { ["thing"] = thing, ["app"] = window.App }, true, found.Element.Name);
            return ToolResult.Done($"Pointing at {found.Element.Kind} \"{found.Element.Name}\" in {window.App}.", "Here it is.");
        }

        // No control has that name on screen (it may be further down a list, or need a search first):
        // let the guide work out the way to it in this window.
        _log.Write($"Point at: nothing named \"{thing}\" in {window.App}; asking the guide.");
        await OnUi(() => { EndGuide(); _guideGoal = $"find {thing}"; return true; }).ConfigureAwait(false);
        var guided = await GuideStepAsync(window.App, ct).ConfigureAwait(false);
        return guided.Ok ? guided : ToolResult.Fail($"I can't see {thing} in {window.App}. If it's further down, scroll to it or search for it, then ask me again.");
    }

    private async Task<ToolResult> ClickNamedAsync(string control, string? app, CancellationToken ct)
    {
        control = control.Trim().TrimEnd('.', '?', '!');
        if (control.Length == 0) return ToolResult.Fail("Tell me what to click.");
        var window = PickWindow(app);
        if (window is null) return ToolResult.Fail(app is null ? "No app window is in front." : $"No open window matches \"{app}\".");
        var found = await LocateAsync(window, control, ct).ConfigureAwait(false);
        if (found is null) return ToolResult.Fail($"I can't see \"{control}\" in {window.App}.");

        if (Risky(found.Element.Name))
        {
            await PointOnlyAsync(found, window).ConfigureAwait(false);
            return ToolResult.Fail($"\"{found.Element.Name}\" deletes, uninstalls or erases something, so I've only pointed at it. Click it yourself if you're sure.");
        }
        var (ok, message) = Press(found);
        _actions.Write("click_control", new JsonObject { ["control"] = found.Element.Name, ["app"] = window.App }, ok, message);
        _pc!.NoteApp(window.App);
        if (ok) return ToolResult.Done($"Clicked \"{found.Element.Name}\" in {window.App}.", "Done.");
        if (found.Native is not null)
        {
            // A label with no action of its own: show him where it is instead of failing.
            await PointOnlyAsync(found, window).ConfigureAwait(false);
            return ToolResult.Done($"{message} Pointed at it instead.", "I can't press that one for you, so I've highlighted it.");
        }
        return ToolResult.Fail(message);
    }

    private Task PointOnlyAsync(Uia.Found found, WindowInfo window) => OnUi(() =>
    {
        EndGuide();
        _guidePointOnly = true;
        _guideWindow = (IntPtr)window.Handle;
        _guideStep = 1;
        ShowGuide(new GuideStep(1, $"{found.Element.Name} is here", "Click it.", found.Element.Rect, false, Approximate: false,
            Heading: $"Here it is · {window.App}", Single: true), found);
        return true;
    });

    /// <summary>
    /// "Type Battlefield 6" while a desktop app is in front: fills the box the guide is pointing at, or the
    /// window's search box, through its accessibility value. No keystrokes.
    /// </summary>
    private async Task<ToolResult> TypeIntoAppAsync(string text, CancellationToken ct)
    {
        var window = PickWindow(null);
        if (window is null) return ToolResult.Fail("No app window is in front to type into.");
        var guided = _guideTarget is { Native: not null } g && g.Element.Kind is "text box" or "dropdown" && Uia.TakesText(g) ? g : null;
        var box = guided;
        if (box is null)
        {
            _uia ??= new Uia();
            var rect = Jarvis.App.Tools.DesktopControl.RectOf(window.Handle);
            var all = await Task.Run(() => _uia.Elements((IntPtr)window.Handle, rect, max: 600), ct).ConfigureAwait(false);
            var boxes = all.Where(f => f.Element.Kind is "text box" or "dropdown" && Uia.TakesText(f)).ToList();
            box = boxes.FirstOrDefault(f => f.Element.Name.Contains("search", StringComparison.OrdinalIgnoreCase))
                  ?? (boxes.Count == 1 ? boxes[0] : null);
        }
        if (box is null)
            return ToolResult.Fail($"I can't find a box to type into in {window.App}. Say \"show me the search box\", then ask me to type again.");

        var (ok, message) = Uia.SetText(box, text);
        _actions.Write("type_in_app", new JsonObject { ["app"] = window.App, ["box"] = box.Element.Name, ["text"] = text }, ok, message);
        _log.Write($"Type in app: {message}");
        if (!ok) return ToolResult.Fail(message);
        if (guided is not null)
        {
            // The guide was pointing at this box: that step is done.
            await OnUi(() =>
            {
                if (_guideTarget != guided) return true;
                _guidePressed.Add(guided.Element.Name);
                GuideNext("Typed it. Next step.");
                return true;
            }).ConfigureAwait(false);
        }
        return ToolResult.Done($"Typed \"{text}\" into \"{box.Element.Name}\" in {window.App}.", $"Typed it into {window.App}.");
    }
}
