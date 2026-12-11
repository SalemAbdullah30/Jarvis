using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Jarvis.App.Guide;
using Jarvis.Core.Browser;
using Jarvis.Core.Desktop;
using Jarvis.Core.Files;
using Jarvis.Core.Screen;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Named things in desktop apps, without the model: "in Steam, show me where Battlefield 6 is" points at
/// it, "click Library" presses it, "type Battlefield 6" fills the search box. Everything goes through
/// Windows accessibility (no mouse, no keystrokes). The window is brought forward only when the owner names the app.
/// </summary>
internal sealed partial class JarvisApp
{
    /// <summary>The guide is showing one thing to look at (point_at), not working through a goal.</summary>
    private bool _guidePointOnly;
    /// <summary>The box he asked about last ("the box near Grades posting"), so "show it to me" means it.</summary>
    private (string Thing, DateTime At)? _lastBoxAsk;
    /// <summary>The boxes on screen when one was shown, so "that's not the box" shows the next one.</summary>
    private (List<Uia.Found> Boxes, IReadOnlyList<Jarvis.Core.Screen.UiElement> All, WindowInfo Window, int Index, DateTime At)? _boxesShown;

    private void RegisterAppControlTools(ToolRegistry r)
    {
        RegisterUndoTools(r);
        RegisterMediaTools(r);
        RegisterLessonTools(r);
        RegisterReleaseTools(r);
        RegisterDictationTools(r);
        RegisterAppTools(r);
        RegisterNotchTools(r);
        RegisterTeachTools(r);
        var app = new ToolParam("app", "string", "The app, e.g. Steam. Leave out for the window in front.", Required: false);

        var position = new ToolParam("position", "string",
            "Only when Salem says which one by place: \"first\", \"second\", \"last\", \"second to last\" or a number, counted left to right. " +
            "\"The first profile on Steam\" is thing \"profile\" with position \"first\". Always pass it when he said a place.", Required: false);
        r.Add(new ToolSpec("point_at",
            "Point at a named thing in an app window with the on-screen arrow: a game in Steam's list, a tab, a button, a menu item, a profile. " +
            "Use for \"show me where X is\", \"highlight X\", \"can you show me\" (give the thing's own name, e.g. \"Battlefield 6\", not a description). " +
            "For \"show me the first/last profile\", give the kind (\"profile\") and the position.",
            [new ToolParam("thing", "string", "The name as it appears on screen, e.g. \"Battlefield 6\", \"Library\", or the kind (\"profile\") with position. " +
                "A small thing with no name (a checkbox) by the words next to it: \"the box near Grades posting\", or \"the small box\"."), app, position,
             new ToolParam("next", "boolean", "True when he says that's not the one: the next box on screen.", Required: false)],
            Risk.Change, async (a, ct) => await PointAtNamedAsync(a.Text("thing") ?? "", a.Text("app"), a.Text("position"), ct, a.Text("next") is "true" or "True").ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("list_boxes",
            "Read the checkboxes on screen by their labels: which are ticked and which aren't (Canvas to-dos, a checklist). " +
            "Use for \"read me the ones not checked\", \"which items are done\". Reads them; never ticks anything.",
            [new ToolParam("state", "string", "Which to read.", Choices: ["unchecked", "checked", "all"]), app], Risk.Read,
            async (a, ct) => await ListBoxesAsync(a.Text("state") ?? "all", a.Text("app"), ct).ConfigureAwait(false)));

        r.Add(new ToolSpec("search_in_app",
            "Search inside the app in front (Steam's library, Discord) by filling its own search box (\"search for Black Ops in my library\"). Not for web searches.",
            [new ToolParam("query", "string", "What to search for."), app], Risk.Change,
            async (a, ct) => await SearchInAppAsync(a.Text("query") ?? "", a.Text("app"), ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("clear_text",
            "Empty the text box he just typed or dictated into (\"delete that\", \"clear it\"): a chat box in Brave or a box in an app. Only that box.",
            [], Risk.Change, async (_, ct) => await ClearTextAsync(ct).ConfigureAwait(false), QuickAction: true));

        _pc!.DesktopScroll = ScrollDesktopAsync;
        _pc.AppTab = AppTabAsync;
        _pc.AppSearchOrNewTab = AppSearchOrNewTabAsync;
        _pc.SiteGuard = SiteGuardAsync;

        r.Add(new ToolSpec("focus_monitor", "Bring forward the window on a monitor (\"focus my second monitor\"). An empty monitor is selected instead, so \"the screen\" means that one.",
            [new ToolParam("monitor", "string", "first, second, left, right, main, or a number.")], Risk.Change,
            (a, _) => Task.FromResult(FocusMonitor(a.Text("monitor") ?? "")), QuickAction: true));

        r.Add(new ToolSpec("lock_pc", "Lock the PC (\"lock my PC\"). Nothing is closed; the sign-in screen comes up.", [], Risk.Change,
            (_, _) => Task.FromResult(LockPc()), QuickAction: true));

        r.Add(new ToolSpec("brave_reload", "Reload the current Brave tab (\"refresh this page\").", [], Risk.Change,
            async (_, ct) => await ReloadTabAsync(ct).ConfigureAwait(false), QuickAction: true));

        r.Add(new ToolSpec("learn_word", "Salem teaches a speech fix: \"whenever I say X, that's Y\". Used straight away.",
            [new ToolParam("heard", "string", "What he says (as JARVIS hears it)."), new ToolParam("meant", "string", "What he means.")], Risk.Change,
            (a, _) =>
            {
                var heard = (a.Text("heard") ?? "").Trim();
                var meant = (a.Text("meant") ?? "").Trim();
                if (heard.Length < 2 || meant.Length < 2) return Task.FromResult(ToolResult.Fail("Tell me what you say and what you mean."));
                _learned!.Teach(heard, meant);
                _fixes = null;
                _log.Write($"Learned (taught by voice): \"{heard}\" means \"{meant}\".");
                return Task.FromResult(ToolResult.Done($"Learned: \"{heard}\" → \"{meant}\".", $"Got it. When I hear {heard}, I'll take it as {meant}."));
            }, QuickAction: true));

        r.Add(new ToolSpec("click_control",
            "Press a named button, tab, link, list item or profile in an app window through its accessibility action (no mouse is used), e.g. Library in Steam, " +
            "or a Steam profile by its name (\"open Dr. Lee profile\" is control \"Dr. Lee\"). Works on windows in the background too. " +
            "A name Salem says while an app is open is something in that app, never a website.",
            [new ToolParam("control", "string", "The name as it appears on screen, e.g. \"Library\", or the kind (\"profile\") with position."), app, position],
            Risk.Change, async (a, ct) => await ClickNamedAsync(a.Text("control") ?? "", a.Text("app"), a.Text("position"), ct).ConfigureAwait(false), QuickAction: true));
    }

    /// <summary>
    /// The model was about to open "Dr. Lee" as a website while Steam's profiles were up. A site opens only when he
    /// asked for the web, it's a site JARVIS knows, or it's a real address; otherwise the name is looked for in the
    /// app in front (and pressed there when it's found), and nothing opens in the browser.
    /// </summary>
    private async Task<ToolResult?> SiteGuardAsync(string site, CancellationToken ct)
    {
        var request = _currentRequest ?? "";
        if (request.Length == 0 || WantsBrowser(request)
            || System.Text.RegularExpressions.Regex.IsMatch(request, @"\b(?:site|web|url|link|search|look up|dot com)\b|[a-z0-9-]\.[a-z]{2,6}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return null;
        // A site he named by its name ("open Netflix"). An address only counts when he said one: the model once
        // turned "play the video jarvis-say" into jarvis-say.com.
        var bare = System.Text.RegularExpressions.Regex.Replace(site, @"^(?:https?://)?(?:www\.)?|\.[a-z]{2,6}(?:/.*)?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (Websites.KnownAddress(bare) is not null && UiElements.NameKey(request).Contains(UiElements.NameKey(bare), StringComparison.Ordinal)) return null;
        var front = PickWindow(null);
        if (front is not null && front.App is "Brave" or "Chrome" or "Google Chrome" or "Microsoft Edge" or "Firefox") return null; // he's on the web already
        // A video or song on the PC with that name ("JARVIS-say-my-name.mp4" on the Desktop).
        if (PlayFile(bare) is { Ok: true } played)
        {
            _log.Write($"Site guard: \"{site}\" wasn't asked for as a site; played the file on the PC instead.");
            return played;
        }
        if (front is null || front.App is "File Explorer" or "Desktop" or "Explorer")
            return ToolResult.Fail($"Not opened in the browser: Salem didn't ask for the web and \"{site}\" isn't a site he named. " +
                                   "Nothing on the PC has that name either. Tell him that; don't open a website or another app for this.",
                                   $"I didn't open \"{site}\" as a website, and nothing on the PC has that name.");
        _log.Write($"Site guard: \"{site}\" isn't a site and the web wasn't asked for; looking in {front.App} instead.");
        // "Open Ryan_Abbot profile": the model passed the name alone; the word profile says what kind of thing it is.
        var control = Positions.IsAccountWord(request) && !Positions.IsAccountWord(bare) ? $"{bare} profile" : bare;
        var inApp = await ClickNamedAsync(control, front.App, null, ct).ConfigureAwait(false);
        if (inApp.Ok) return inApp;
        return ToolResult.Fail($"Not opened in the browser: Salem didn't ask for the web and \"{site}\" isn't a site he named. {inApp.Message} " +
            "Don't open a website or any other app for this; tell him what you can see.",
            $"I didn't open \"{site}\" as a website. {inApp.Spoken}");
    }

    /// <summary>
    /// He named an app that isn't open ("in OBS Studio" with OBS closed): say so, rather than quietly using
    /// the window in front (that once pointed at YouTube's Play button for "start recording").
    /// A phrase that isn't an app name at all ("in my favorites") is not a problem: null.
    /// </summary>
    private string? NamedAppMissing(string? app)
    {
        if (app is null || PickWindow(app) is not null) return null;
        var key = AppNames.Key(app);
        var known = _pc!.AppNamesList().Any(n => AppNames.Key(n) == key || AppNames.Score(key, n) >= 90)
                    || key is "obs" or "steam" or "brave" or "discord" or "claude" or "terminal" or "fileexplorer" or "taskmanager";
        return known ? $"{app} isn't open. Say \"open {app}\" first." : null;
    }

    /// <summary>The windows to look in, best first: the one in front, then the others he can see (newest first).</summary>
    private List<WindowInfo> SearchOrder(WindowInfo? first)
    {
        var all = _pc!.Desktop.Windows().Where(w => w.Title != "JARVIS" && w.State != WindowState.Minimized).ToList();
        var order = new List<WindowInfo>();
        if (first is not null) order.Add(first);
        order.AddRange(all.Where(w => first is null || w.Handle != first.Handle).Take(4));
        return order;
    }

    /// <summary>
    /// The words to try for a thing: as said, then without "my"/"the"/a site's name ("my YouTube account" →
    /// "account"), then what that kind of thing is usually called on screen (account → "Account menu", "Avatar").
    /// </summary>
    private static IReadOnlyList<(string Name, int Min)> Variants(string thing)
    {
        var list = new List<string> { thing };
        // "Dr. Lee profile" → "Dr. Lee": the kind of thing said after a name isn't part of the name on screen.
        if (Positions.StripKindWord(thing) is var named && !named.Equals(thing, StringComparison.OrdinalIgnoreCase) && !Positions.IsKindWord(thing))
            list.Add(named);
        var bare = System.Text.RegularExpressions.Regex.Replace(thing,
            @"\b(my|the|a|an|on|in|youtube|chatgpt|gmail|github|google|steam|brave|button|link|icon|tab)\b", " ",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        bare = System.Text.RegularExpressions.Regex.Replace(bare, @"\s+", " ").Trim();
        if (bare.Length >= 2 && !bare.Equals(thing, StringComparison.OrdinalIgnoreCase)) list.Add(bare);
        // "the final exam for bye" (7 Dec): what it's for may be misheard or not on the button: "final exam" too.
        if ((Positions.WithoutQualifier(thing) ?? Positions.WithoutQualifier(bare)) is { } shorter) list.Add(shorter);
        var key = bare.ToLowerInvariant();
        string[] extra = key switch
        {
            "account" or "profile" or "my account" or "avatar" or "channel" => ["Account menu", "Avatar", "Your channel", "Profile", "Account"],
            "settings" or "setting" or "options" or "preferences" => ["Settings", "Preferences", "Options"],
            "search" or "search box" or "search bar" => ["Search", "Search by Name", "Search the store"],
            "notifications" or "bell" => ["Notifications"],
            "home" => ["Home"],
            "menu" => ["Menu", "Main menu", "Guide"],
            "sign in" or "login" or "log in" => ["Sign in", "Log in"],
            "plus" or "plus sign" or "the plus" or "add account" or "add profile" or "new account" => ["Add Account", "Add Profile", "Add", "+"],
            _ => [],
        };
        // The stand-ins need the whole name (or its start): "Account" must not land on "Add Account".
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Select(n => (n, 70))
            .Concat(extra.Where(e => !list.Contains(e, StringComparer.OrdinalIgnoreCase)).Select(e => (e, 90)))
            .ToList();
    }

    /// <summary>
    /// Finds a thing by name in the window he named, or (none named) the one in front and then the other windows
    /// he can see: so "click Sign In" finds Brave's button even while Claude is in front. A site in the words
    /// ("my YouTube account") looks in Brave first, on that site's tab.
    /// </summary>
    private async Task<(Uia.Found Found, WindowInfo Window)?> LocateAnywhereAsync(string thing, string? app, CancellationToken ct)
    {
        WindowInfo? first = app is not null ? PickWindow(app) : PickWindow(null);
        if (app is null && SiteIn(thing) is { } site && await BringSiteTabAsync(site, ct).ConfigureAwait(false) is { } brave) first = brave;
        var windows = app is not null && first is not null ? [first] : SearchOrder(first);
        // A dialog the app has open ("Close all tabs?") is where its buttons are now: looked at first.
        if (first is not null) windows = [.. _pc!.Desktop.DialogsOf(first), .. windows];
        foreach (var (variant, min) in Variants(thing))
            foreach (var w in windows)
                if (await LocateAsync(w, variant, ct, min).ConfigureAwait(false) is { } found)
                    return (found, w);
        return null;
    }

    private static string? SiteIn(string thing) =>
        System.Text.RegularExpressions.Regex.Match(thing, @"\b(youtube|chatgpt|gmail|github)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m
            ? m.Value.ToLowerInvariant() : null;

    /// <summary>Switches Brave to the tab for a site ("youtube") if one is open; returns Brave's window.</summary>
    private async Task<WindowInfo?> BringSiteTabAsync(string site, CancellationToken ct)
    {
        if (_browser is not { Connected: true }) return null;
        try
        {
            var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
            var tab = TabFinder.Find(windows, site).Tab;
            if (tab is null) return null;
            if (!tab.Active)
            {
                await _browser.SendAsync("activate", new JsonObject { ["tabId"] = tab.Id }, ct).ConfigureAwait(false);
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
            return PickWindow("Brave");
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The monitor picked by "focus monitor N" when nothing was open on it; "the screen" captures this one.</summary>
    private int? _selectedMonitor;
    private int? _focusedMonitor;

    private static ToolResult LockPc()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("rundll32.exe", "user32.dll,LockWorkStation")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return ToolResult.Done("Locked the PC.", "Locked.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ToolResult.Fail($"Windows didn't let me lock the PC ({ex.Message}).");
        }
    }

    private ToolResult FocusMonitor(string which)
    {
        var monitors = _pc!.ListMonitors();
        var w = which.Trim().ToLowerInvariant();
        MonitorInfo? target = w switch
        {
            "first" or "1" or "one" or "main" => monitors.FirstOrDefault(m => m.Number == 1),
            "second" or "2" or "two" or "too" or "other" => monitors.FirstOrDefault(m => m.Number == 2),   // "too": speech often hears "two" that way
            "third" or "3" or "three" => monitors.FirstOrDefault(m => m.Number == 3),
            "left" => monitors.OrderBy(m => m.Bounds.Left).FirstOrDefault(),
            "right" => monitors.OrderByDescending(m => m.Bounds.Left).FirstOrDefault(),
            _ => null,
        };
        if (target is null) return ToolResult.Fail($"There's no {which} monitor.");
        _focusedMonitor = target.Number;   // "tidy up" now means this monitor's desktop icons
        var window = _pc.Desktop.Windows().FirstOrDefault(x => x.Monitor == target.Number && x.State != WindowState.Minimized && x.Title != "JARVIS");
        if (window is null)
        {
            // Nothing to bring forward there. The monitor is selected instead, for "the screen"; nothing is focused or moved.
            _selectedMonitor = target.Number;
            var icons = IconsOn(target.Number, out _);
            var what = icons is null ? "" : icons.Count == 0 ? " No icons on it." : $" {icons.Count} icon{(icons.Count == 1 ? "" : "s")} on it.";
            return ToolResult.Done($"Monitor {target.Number} is selected. Nothing is open on it, so it's the desktop.{what} Tidy, folders and \"show me\" now work on this screen.",
                $"I'm on monitor {target.Number}'s desktop.{what} Tidying works on this screen now.");
        }
        if (!_pc.Desktop.Focus(window)) return ToolResult.Fail($"Windows didn't let me bring {window.App} to the front.");
        _selectedMonitor = null;
        _pc.NoteApp(window.App);
        return ToolResult.Done($"{window.App} on monitor {target.Number} is in front.", $"{window.App}.");
    }

    private async Task<ToolResult> ReloadTabAsync(CancellationToken ct)
    {
        if (PickWindow(null) is { } front && front.App != "Brave" && !WantsBrowser(_currentRequest ?? ""))
            return ToolResult.Fail($"{front.App} has no page I can refresh. Say \"refresh Brave\" if you meant the browser.");
        if (_browser is not { Connected: true }) return ToolResult.Fail("Brave isn't connected.");
        var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
        var tab = windows.FirstOrDefault()?.Tabs.FirstOrDefault(t => t.Active);
        if (tab is null || tab.Url.Length == 0) return ToolResult.Fail("There's no tab to reload.");
        await _browser.SendAsync("navigate", new JsonObject { ["tabId"] = tab.Id, ["url"] = tab.Url }, ct).ConfigureAwait(false);
        return ToolResult.Done($"Reloaded tab {tab.Index + 1}: {tab.Title}.", "Reloaded.");
    }

    /// <summary>The app he named, or the window in front (never JARVIS's own).</summary>
    private WindowInfo? PickWindow(string? app)
    {
        var windows = _pc!.Desktop.Windows().Where(w => w.Title != "JARVIS").ToList();
        if (app is not null) return WindowFinder.Find(windows, app, _pc.LastApp);
        var front = _pc.Desktop.Foreground();
        // "Open Steam", then "open the first profile": Steam is meant, even if its window came up behind the one he was in.
        if (_justOpened is { } opened && DateTime.UtcNow - opened.At < TimeSpan.FromSeconds(20)
            && WindowFinder.Find(windows, opened.App) is { } fresh && (front is null || front.Handle != fresh.Handle))
            return fresh;
        if (front is not null && front.Title != "JARVIS") return front;
        return _pc.LastApp is { } last ? WindowFinder.Find(windows, last) : null;
    }

    /// <summary>
    /// Finds a thing by its name in a window: every control and label Windows reports (not just the first
    /// 80), plus the page's own buttons and links when it's Brave. "Battlefield™ 6" matches "battlefield 6".
    /// </summary>
    private async Task<Uia.Found?> LocateAsync(WindowInfo window, string thing, CancellationToken ct, int minScore = 70)
    {
        var all = await ElementsInAsync(window, ct).ConfigureAwait(false);
        var element = UiElements.Find(all.Select(f => f.Element).ToList(), thing, minScore);
        return element is null ? null : all.FirstOrDefault(f => f.Element == element);
    }

    /// <summary>Every control and label Windows reports in a window, plus the page's own when it's Brave.</summary>
    private async Task<List<Uia.Found>> ElementsInAsync(WindowInfo window, CancellationToken ct)
    {
        _uia ??= new Uia();
        var hwnd = (IntPtr)window.Handle;
        var rect = Jarvis.App.Tools.DesktopControl.RectOf(window.Handle);
        var native = await Task.Run(() => _uia.Elements(hwnd, rect, max: 600, withText: true), ct).ConfigureAwait(false);
        var web = await WebElementsAsync(hwnd, ct).ConfigureAwait(false);
        return native.Concat(web.Items).ToList();
    }

    /// <summary>
    /// Where he said a place ("the first profile", or the model passed position "last"), the position and the kind
    /// of thing; null when it's a plain name. The model has dropped "first" before ("Profile" alone), so his own
    /// words are read for it too.
    /// </summary>
    private (int Position, string Kind)? PositionOf(string thing, string? position)
    {
        if (Positions.Parse(position) is { } p)
            return (p, Positions.Split(thing)?.Thing is { Length: > 0 } rest ? rest : thing);
        // "first profile", "the last account": a place and a kind. "First Light" and "The Last of Us" are names.
        if (Positions.Split(thing) is { } split && Positions.EndsWithKindWord(split.Thing))
            return (split.Position, split.Thing);
        if (Positions.IsKindWord(thing) && Positions.InRequest(_currentRequest, thing) is { } said)
            return (said, thing);
        return null;
    }

    /// <summary>The thing at that place among things of that kind (profiles left to right, the + tile not counted).</summary>
    private async Task<(Uia.Found? Found, WindowInfo? Window, NthPick? Pick, string? Problem)> LocateNthAsync(string kind, int position, string? app, CancellationToken ct)
    {
        if (NamedAppMissing(app) is { } missing) return (null, null, null, missing);
        if (app is not null && PickWindow(app) is null) app = null;
        // Profiles live in a launcher (Steam's "Who's playing?"): with no app named, the window in front and the
        // launchers, never every open window (that once pressed a chat in Claude for "the first profile").
        List<WindowInfo> Windows()
        {
            var first = PickWindow(app);
            return app is not null && first is not null ? [first]
                : Positions.IsAccountWord(kind)
                    ? SearchOrder(first).Where(w => w == first || IsLauncher(w.App)).ToList()
                    : SearchOrder(first);
        }
        NthPick? best = null;
        WindowInfo? bestWindow = null;
        // Steam may still be drawing the profile screen right after "open Steam" (it took over five seconds on 4 Dec):
        // more looks while it was only just opened, one more otherwise.
        var fresh = _justOpened is { } opened && DateTime.UtcNow - opened.At < TimeSpan.FromSeconds(20) && IsLauncher(opened.App);
        for (var attempt = 0; attempt < (fresh ? 6 : 2); attempt++)
        {
            if (attempt > 0) await Task.Delay(1500, ct).ConfigureAwait(false);
            foreach (var w in Windows()) // looked up each time: a launcher just opened may only now have its window
            {
                var all = await ElementsInAsync(w, ct).ConfigureAwait(false);
                var pick = Positions.Nth(all.Select(f => f.Element).ToList(), kind, position);
                _log.Write($"Position pick in {w.App}: {Positions.Say(position)} {kind} → {(pick.Pick is { } e ? $"\"{e.Name}\"" : "none")}; {pick.Note}.");
                if (pick.Pick is not null) return (all.First(f => f.Element == pick.Pick), w, pick, null);
                if (best is null || pick.Group.Count > best.Group.Count) (best, bestWindow) = (pick, w);
                if (app is not null) break;
            }
            if (best is { Group.Count: > 0 }) break; // the row is there, the position just isn't in it
        }
        var where = bestWindow?.App ?? app ?? "the window in front";
        // 6 Dec: "open Steam and click the first profile" with Steam already signed in: there's no "Who's playing?" screen.
        if ((best is null || best.Group.Count == 0) && Positions.IsAccountWord(kind) && best?.Note.Contains("add-account", StringComparison.Ordinal) == true)
            return (null, null, null, $"I don't see a profile picker in {where}. It's probably signed in already: use Switch accounts there first, or tell me the name on the profile.");
        if (best is null || best.Group.Count == 0)
            return (null, null, null, $"I can't tell which things are {kind}s in {where}. Say the name as it's written instead.");
        return (null, bestWindow, best, $"There are only {best.Group.Count} {kind}s in {where} ({string.Join(", ", best.Group.Select(e => e.Name))}), so there's no {Positions.Say(position)} one past that.");
    }

    private static bool IsLauncher(string app) =>
        System.Text.RegularExpressions.Regex.IsMatch(app, @"steam|epic|battle\.?net|ea\b|ea app|origin|ubisoft|uplay|riot|xbox|gog|rockstar",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The names in the profile row of the window, for "I can't see X; I can see A, B, C".</summary>
    private async Task<(NthPick? Row, List<Uia.Found> All, WindowInfo? Window)> AccountRowAsync(string? app, CancellationToken ct)
    {
        var window = PickWindow(app);
        if (window is null) return (null, [], null);
        var all = await ElementsInAsync(window, ct).ConfigureAwait(false);
        var row = Positions.Nth(all.Select(f => f.Element).ToList(), "profile", 1);
        return (row.Group.Count > 0 ? row : null, all, window);
    }

    private async Task<ToolResult> PointAtNamedAsync(string thing, string? app, string? position, CancellationToken ct, bool next = false)
    {
        thing = thing.Trim().TrimEnd('.', '?', '!');
        // "That's not the clickable box": the next box after the one just shown.
        if (next && _boxesShown is { } shown && DateTime.UtcNow - shown.At < TimeSpan.FromMinutes(5) && shown.Boxes.Count > 0)
        {
            if (shown.Boxes.Count == 1)
            {
                var only = Jarvis.Core.Screen.RelativeThing.LabelOf(shown.Boxes[0].Element, shown.All);
                return ToolResult.Fail($"Only one box is on screen in {shown.Window.App}: next to {only}.",
                    $"That's the only box I can see, next to {only}. If yours is further down, scroll to it and ask again.");
            }
            return await ShowBoxAsync(shown.Boxes, shown.All, shown.Window, (shown.Index + 1) % shown.Boxes.Count, ct).ConfigureAwait(false);
        }
        // "Show it to me" right after asking about a box (9 Dec: it pointed at "box" in Claude, then at Search settings).
        if ((thing.Length == 0 || thing is "it" or "that" or "box" or "the box") && _lastBoxAsk is { } asked && DateTime.UtcNow - asked.At < TimeSpan.FromMinutes(3))
        {
            _log.Write($"Point at: \"{(thing.Length == 0 ? "it" : thing)}\" is the box he just asked about: \"{asked.Thing}\".");
            thing = asked.Thing;
        }
        if (PositionOf(thing, position) is { } place)
        {
            var (nth, nthWindow, pick, problem) = await LocateNthAsync(place.Kind, place.Position, app, ct).ConfigureAwait(false);
            if (nth is null || nthWindow is null) return ToolResult.Fail(problem ?? $"I can't find the {Positions.Say(place.Position)} {place.Kind}.");
            if (_pc!.Desktop.Foreground()?.Handle != nthWindow.Handle)
            {
                _pc.Desktop.Focus(nthWindow);
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
            _pc.NoteApp(nthWindow.App);
            await PointOnlyAsync(nth, nthWindow, canDo: nth.Element.CanDo && !Risky(nth.Element.Name)).ConfigureAwait(false);
            _actions.Write("point_at", new JsonObject { ["thing"] = place.Kind, ["position"] = Positions.Say(place.Position), ["app"] = nthWindow.App }, true, nth.Element.Name);
            return ToolResult.Done($"Pointing at the {Positions.Say(place.Position)} {place.Kind} in {nthWindow.App}: \"{nth.Element.Name}\" ({pick!.Group.Count} in the row).",
                $"That's {nth.Element.Name}.");
        }
        thing = System.Text.RegularExpressions.Regex.Replace(thing, @"^(?:the\s+)?(?:game|app|one|item|thing)\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        // "Show me file called games", "show me this folder", "show me." (the folder JARVIS worked on last).
        thing = SpokenNames.PointName(thing);
        if (thing.Length == 0 && LastFolder is { } last) thing = Path.GetFileName(last.TrimEnd('\\'));
        if (thing.Length == 0) return ToolResult.Fail("Which one should I show you? Say its name.");
        if (NamedAppMissing(app) is { } missing) return ToolResult.Fail(missing);
        if (app is not null && PickWindow(app) is null) app = null; // "in my favorites" wasn't an app: look everywhere
        // "Focus monitor one" with nothing open on it means he's on the desktop: look at its icons first.
        if (app is null && _selectedMonitor is not null && await PointAtDesktopAsync(thing, ct).ConfigureAwait(false) is { } onSelected)
            return onSelected;
        var window = PickWindow(app);
        // No window in front: the thing may be on the desktop ("show me where the Minecraft folder is").
        if (window is null)
            return await PointAtDesktopAsync(thing, ct).ConfigureAwait(false)
                ?? ToolResult.Fail($"I can't see \"{thing}\" in an open window or on the desktop.");
        if (app is not null && _pc!.Desktop.Foreground()?.Handle != window.Handle)
        {
            // He named the app: bring it forward so the arrow points at something he can see.
            _pc.Desktop.Focus(window);
            await Task.Delay(350, ct).ConfigureAwait(false);
        }

        // "The small box near Grades posting", "the box between A and B": found by the words next to it (9 Dec: he pointed
        // at the announcement itself, then said to "type find box").
        if (Jarvis.Core.Screen.RelativeThing.Parse(thing) is { } relative)
            return await PointRelativeAsync(relative, thing, window, ct, named: app is not null).ConfigureAwait(false);

        var hit = await LocateAnywhereAsync(thing, app, ct).ConfigureAwait(false);
        if (hit is { } h)
        {
            var found = h.Found;
            window = h.Window;
            _pc!.NoteApp(window.App);
            if (_pc.Desktop.Foreground() is { } front && front.Handle != window.Handle && Covers(front, found.Element.Rect))
            {
                // Found in a window that's behind the one in front: bring it up so he can see what's pointed at.
                _pc.Desktop.Focus(window);
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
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

        // Nothing in the windows has that name: it may be an icon on the desktop.
        if (app is null && await PointAtDesktopAsync(thing, ct).ConfigureAwait(false) is { } onDesktop) return onDesktop;

        // Steam knows its games by id: open the game's own library page (instant, nothing to scroll or search).
        if (SteamGamePage(thing, window) is { } page) return page;

        // Long lists (Steam's library) only build the rows in view: search the app for it, then look again.
        if (app is not null && window.App != "Brave" && await SearchAppForAsync(window, thing, ct).ConfigureAwait(false) is { } searched)
        {
            var again = await LocateAnywhereAsync(thing, window.App, ct).ConfigureAwait(false);
            if (again is { } a2)
            {
                await PointOnlyAsync(a2.Found, a2.Window, canDo: a2.Found.Element.CanDo && !Risky(a2.Found.Element.Name)).ConfigureAwait(false);
                _actions.Write("point_at", new JsonObject { ["thing"] = thing, ["app"] = window.App, ["searched"] = searched }, true, a2.Found.Element.Name);
                return ToolResult.Done($"Searched {window.App} for \"{thing}\" and pointed at \"{a2.Found.Element.Name}\".", "Here it is. I searched for it.");
            }
            // Searched, but no row with that name yet: say so. The guide would wander off to unrelated steps (Store, Learn more).
            _actions.Write("point_at", new JsonObject { ["thing"] = thing, ["app"] = window.App, ["searched"] = searched }, false, "not in the search results");
            return ToolResult.Fail($"I searched {window.App} for \"{thing}\", but I can't see a result with that name yet. Give me a moment and ask again, or say the name as it's written.");
        }

        if (app is null && SiteIn(thing) is not null && PickWindow("Brave") is { } brave) window = brave; // "my YouTube account": look in Brave
        _pc!.NoteApp(window.App);
        // No control has that name on screen (it may be further down a list, or need a search first):
        // let the guide work out the way to it in this window.
        _log.Write($"Point at: nothing named \"{thing}\" in {window.App}; asking the guide.");
        await OnUi(() => { EndGuide(); _guideGoal = $"find {thing}"; return true; }).ConfigureAwait(false);
        var guided = await GuideStepAsync(window.App, ct).ConfigureAwait(false);
        // A "step" that's only typing a search for it ("Type 'find box'", 9 Dec) isn't showing him where it is.
        if (guided.Ok && (guided.Say ?? guided.Message).TrimStart('"', ' ').StartsWith("Type", StringComparison.OrdinalIgnoreCase))
        {
            await OnUi(() => { EndGuide(); return true; }).ConfigureAwait(false);
            _log.Write($"Point at: the guide only suggested typing for \"{thing}\"; said so instead.");
            return ToolResult.Fail($"I can't see \"{thing}\" by name in {window.App}. Tell me the words written next to it, like \"the box next to Grades posting\".",
                $"I can't see that by name. Tell me what's written next to it.");
        }
        return guided.Ok ? guided : ToolResult.Fail($"I can't see {thing} in {window.App}. If it's further down, scroll to it or search for it, then ask me again.");
    }

    /// <summary>The windows to look in for a box: the one he named or is in, then the others; Claude (where he talks to me) last.</summary>
    private List<WindowInfo> BoxWindows(WindowInfo window, bool named) =>
        named ? [window] : SearchOrder(window).OrderBy(w => w.App == "Claude" ? 1 : 0).Take(4).ToList();

    /// <summary>
    /// The element he means by where it is ("the small box near Grades posting") in the windows he can see, with the
    /// window it's in; also the window where his words were seen at all.
    /// </summary>
    private async Task<(Uia.Found? Found, WindowInfo Window, List<Uia.Found> All, WindowInfo? AnchorWindow)> FindRelativeAsync(
        Jarvis.Core.Screen.RelativeAsk ask, WindowInfo window, bool named, CancellationToken ct)
    {
        var all = new List<Uia.Found>();
        WindowInfo? anchorWindow = null;
        var anchorKey = Jarvis.Core.Screen.UiElements.NameKey(ask.Anchor);
        foreach (var w in BoxWindows(window, named))
        {
            var elements = await ElementsInAsync(w, ct).ConfigureAwait(false);
            if (anchorWindow is null && anchorKey.Length > 1 && elements.Any(f => Jarvis.Core.Screen.UiElements.NameKey(f.Element.Name).Contains(anchorKey, StringComparison.Ordinal))) anchorWindow = w;
            var pick = Jarvis.Core.Screen.RelativeThing.Pick(elements.Select(f => f.Element).ToList(), ask);
            if (pick is null) { all.AddRange(elements); continue; }
            return (elements.First(f => f.Element == pick), w, elements, anchorWindow);
        }
        return (null, window, all, anchorWindow);
    }

    /// <summary>
    /// A thing said by where it is ("the small box near Grades posting"): the element of that kind by those words, from
    /// the window's controls and the page's; when none fits, a look at the screen (the vision model's best guess).
    /// "The small box" with no words next to it: the boxes on screen, the first shown and the others named.
    /// </summary>
    private async Task<ToolResult> PointRelativeAsync(Jarvis.Core.Screen.RelativeAsk ask, string thing, WindowInfo window, CancellationToken ct, bool named = false)
    {
        _lastBoxAsk = (thing, DateTime.UtcNow);
        if (ask.NoAnchor) return await PointBoxesAsync(ask, window, named, ct).ConfigureAwait(false);
        var where = $"{ask.Relation} \"{ask.Anchor}\"{(ask.Anchor2 is null ? "" : $" and \"{ask.Anchor2}\"")}{(ask.Side is null ? "" : $" on the {ask.Side}")}";
        var (found, foundWindow, all, anchorWindow) = await FindRelativeAsync(ask, window, named, ct).ConfigureAwait(false);
        if (found is not null)
        {
            _log.Write($"Point at: the {ask.Kind} {where} is {found.Element.Kind} \"{found.Element.Name}\" in {foundWindow.App}.");
            var boxes = Jarvis.Core.Screen.RelativeThing.Boxes(all.Select(f => f.Element).ToList());
            var list = boxes.Select(b => all.First(f => f.Element == b)).ToList();
            var at = list.FindIndex(f => f.Element == found.Element);
            if (at >= 0) _boxesShown = (list, all.Select(f => f.Element).ToList(), foundWindow, at, DateTime.UtcNow);
            return await ShowFoundAsync(found, all.Select(f => f.Element).ToList(), foundWindow, $"the {ask.Kind} {where}", thing, ct).ConfigureAwait(false);
        }
        // Nothing with those words anywhere: the window he was just shown something in (or used last), not the one he talks from.
        window = anchorWindow ?? (_pc!.LastApp is { } lastApp && PickWindow(lastApp) is { } lastWindow ? lastWindow : window);
        if (anchorWindow is not null && _pc!.Desktop.Foreground()?.Handle != anchorWindow.Handle) _pc.Desktop.Focus(anchorWindow); // so the screen shows it
        _log.Write($"Point at: no {ask.Kind} {where} among {all.Count} controls; looking at {window.App} on screen.");
        var looked = await PointAsync($"the small {ask.Kind} {(ask.Relation == "near" ? "next to" : ask.Relation)} the text \"{ask.Anchor}\"" +
                                      (ask.Anchor2 is null ? "" : $" and \"{ask.Anchor2}\""), $"The {ask.Kind}, I think", window.App, ct).ConfigureAwait(false);
        return looked.Ok ? looked
            : ToolResult.Fail($"I can't find a {ask.Kind} {where} in {window.App}. Is it on screen? Scroll to it and ask again.",
                $"I can't find a {ask.Kind} there. Is it on screen?");
    }

    /// <summary>"The small box", "a clickable box on the right": the boxes on screen, top first; the others are named so he can pick.</summary>
    private async Task<ToolResult> PointBoxesAsync(Jarvis.Core.Screen.RelativeAsk ask, WindowInfo window, bool named, CancellationToken ct)
    {
        foreach (var w in BoxWindows(window, named))
        {
            var elements = await ElementsInAsync(w, ct).ConfigureAwait(false);
            var plain = elements.Select(f => f.Element).ToList();
            var boxes = Jarvis.Core.Screen.RelativeThing.Boxes(plain, ask.Side);
            if (boxes.Count == 0) continue;
            var list = boxes.Select(b => elements.First(f => f.Element == b)).ToList();
            _log.Write($"Point at: {list.Count} box(es) in {w.App}{(ask.Side is null ? "" : $" on the {ask.Side}")}: " +
                       string.Join(" | ", list.Take(6).Select(f => Jarvis.Core.Screen.RelativeThing.LabelOf(f.Element, plain))));
            return await ShowBoxAsync(list, plain, w, 0, ct).ConfigureAwait(false);
        }
        var look = _pc!.LastApp is { } lastApp && PickWindow(lastApp) is { } lastWindow ? lastWindow : window;
        _log.Write($"Point at: no checkboxes among the controls of {string.Join(", ", BoxWindows(window, named).Select(w => w.App))}; looking at {look.App} on screen.");
        var looked = await PointAsync($"the small clickable checkbox{(ask.Side is null ? "" : $" on the {ask.Side} side")}", "The box, I think", look.App, ct).ConfigureAwait(false);
        return looked.Ok ? looked : ToolResult.Fail($"I can't see a checkbox in {look.App}. Is it on screen? Tell me the words next to it.",
            "I can't see a box there. Tell me the words next to it.");
    }

    /// <summary>Shows box number <paramref name="index"/> of the boxes on screen and says what it's next to, and the others.</summary>
    private async Task<ToolResult> ShowBoxAsync(List<Uia.Found> boxes, IReadOnlyList<Jarvis.Core.Screen.UiElement> all, WindowInfo window, int index, CancellationToken ct)
    {
        _boxesShown = (boxes, all, window, index, DateTime.UtcNow);
        var box = boxes[index];
        var label = Jarvis.Core.Screen.RelativeThing.LabelOf(box.Element, all);
        var result = await ShowFoundAsync(box, all, window, "a box", label, ct, quiet: true).ConfigureAwait(false);
        if (!result.Ok) return result;
        var state = IsChecked(box) switch { true => " It's ticked.", false => " It isn't ticked.", _ => "" };
        string say;
        if (boxes.Count == 1) say = $"Here it is, next to {label}.{state}";
        else
        {
            var others = boxes.Where((_, i) => i != index).Take(3).Select(b => Jarvis.Core.Screen.RelativeThing.LabelOf(b.Element, all)).ToList();
            var more = boxes.Count - 1 > others.Count ? $", and {boxes.Count - 1 - others.Count} more" : "";
            say = $"I see {boxes.Count} boxes. This one is next to {label}.{state} The others are next to {Join(others)}{more}.";
        }
        return ToolResult.Done($"Pointing at box {index + 1} of {boxes.Count} in {window.App}: \"{box.Element.Name}\" (label: {label}).", say);
    }

    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    private static bool? IsChecked(Uia.Found box) => Jarvis.Core.Screen.RelativeThing.CheckedFromName(box.Element.Name) ?? Uia.IsOn(box);

    /// <summary>Brings the window up if the thing is hidden behind another, and points at it (no click).</summary>
    private async Task<ToolResult> ShowFoundAsync(Uia.Found found, IReadOnlyList<Jarvis.Core.Screen.UiElement> all, WindowInfo window, string what, string thing, CancellationToken ct, bool quiet = false)
    {
        if (_pc!.Desktop.Foreground() is { } front && front.Handle != window.Handle && Covers(front, found.Element.Rect))
        {
            _pc.Desktop.Focus(window); // behind the window in front: brought up so he can see what's pointed at
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        _pc.NoteApp(window.App);
        var isBox = found.Element.Kind == "checkbox";
        var label = isBox ? Jarvis.Core.Screen.RelativeThing.LabelOf(found.Element, all) : found.Element.Name;
        await OnUi(() =>
        {
            EndGuide();
            _guidePointOnly = true;
            _guideWindow = (IntPtr)window.Handle;
            _guideStep = 1;
            var canDo = found.Element.CanDo && !Risky(found.Element.Name);
            ShowGuide(new GuideStep(1, isBox ? "The box is here" : $"{found.Element.Name} is here", canDo ? "Click it, or tap me and I'll do it." : "Click it.",
                found.Element.Rect, canDo, Approximate: false, Heading: $"Here it is · {window.App}", Single: true), found);
            return true;
        }).ConfigureAwait(false);
        _actions.Write("point_at", new JsonObject { ["thing"] = thing, ["app"] = window.App }, true, found.Element.Name);
        if (quiet) return ToolResult.Done("shown");
        var state = isBox ? IsChecked(found) switch { true => " It's ticked.", false => " It isn't ticked.", _ => "" } : "";
        return ToolResult.Done($"Pointing at {what}: {found.Element.Kind} \"{found.Element.Name}\" in {window.App}.",
            isBox ? $"Here it is, the box for {label}.{state}" : "Here it is.");
    }

    /// <summary>"Read me the ones not checked": the boxes on screen by their labels, ticked or not. Reads only.</summary>
    private async Task<ToolResult> ListBoxesAsync(string state, string? app, CancellationToken ct)
    {
        if (NamedAppMissing(app) is { } missing) return ToolResult.Fail(missing);
        var start = PickWindow(app is not null && PickWindow(app) is not null ? app : _pc!.LastApp ?? app);
        if (start is null) return ToolResult.Fail("I can't see a window with boxes in it.");
        foreach (var w in BoxWindows(start, app is not null && PickWindow(app) is not null))
        {
            var elements = await ElementsInAsync(w, ct).ConfigureAwait(false);
            var plain = elements.Select(f => f.Element).ToList();
            var boxes = Jarvis.Core.Screen.RelativeThing.Boxes(plain).Select(b => elements.First(f => f.Element == b)).ToList();
            if (boxes.Count == 0) continue;
            var read = boxes.Select(b => (Label: Jarvis.Core.Screen.RelativeThing.LabelOf(b.Element, plain), On: IsChecked(b))).ToList();
            _log.Write($"Boxes in {w.App}: " + string.Join(" | ", read.Select(r => $"{r.Label} [{r.On switch { true => "x", false => " ", _ => "?" }}]")));
            var full = string.Join("\n", read.Select(r => $"- {r.Label}: {r.On switch { true => "ticked", false => "not ticked", _ => "can't tell" }}"));
            if (state == "all")
                return ToolResult.Done($"{read.Count} boxes in {w.App}:\n{full}", $"{read.Count} boxes: {Join(read.Select(r => r.Label + (r.On is true ? ", ticked" : "")).ToList())}.");
            var want = state == "checked";
            var known = read.Where(r => r.On is not null).ToList();
            if (known.Count == 0)
                return ToolResult.Done($"{read.Count} boxes in {w.App}, but none says whether it's ticked:\n{full}",
                    $"I can't tell which are ticked. The boxes are next to {Join(read.Take(5).Select(r => r.Label).ToList())}.");
            var match = known.Where(r => r.On == want).Select(r => r.Label).ToList();
            var word = want ? "ticked" : "not ticked";
            var spoken = match.Count switch
            {
                0 => $"None of them. All {known.Count} are {(want ? "not ticked" : "ticked")}.",
                1 => $"One is {word}: {match[0]}.",
                _ => $"{match.Count} are {word}: {Join(match)}.",
            };
            return ToolResult.Done($"Boxes in {w.App} ({word} asked):\n{full}", spoken);
        }
        return ToolResult.Fail("I can't see any checkboxes in the windows on screen. Is the list showing?", "I can't see any boxes on screen. Is the list showing?");
    }

    private async Task<ToolResult> ClickNamedAsync(string control, string? app, string? position, CancellationToken ct)
    {
        control = control.Trim().TrimEnd('.', '?', '!');
        if (control.Length == 0) return ToolResult.Fail("Tell me what to click.");
        if (NamedAppMissing(app) is { } missing) return ToolResult.Fail(missing);
        if (app is not null && PickWindow(null) is { } front && PickWindow(app) is { } named && named.Handle != front.Handle
            && !string.IsNullOrWhiteSpace(_currentRequest) && !Jarvis.Core.Desktop.AppNames.Mentioned(_currentRequest, app, named.App))
        {
            // He never said that app ("click the final exam" went to Claude while Brave was in front, 7 Dec):
            // the window in front is looked in first, then the others.
            _log.Write($"Click: \"{app}\" wasn't in what he said and isn't in front; looking in {front.App} first.");
            app = null;
        }
        if (app is not null && PickWindow(app) is null)
        {
            // "In recent, click Math 341": "recent" is a section of the page in front, not an app (7 Dec).
            _log.Write($"Click: \"{app}\" isn't an app or an open window; looking in the windows in front instead.");
            app = null;
        }
        Uia.Found found;
        WindowInfo window;
        var place = PositionOf(control, position);
        // "Click the box near Grades posting": the box found by the words next to it, then pressed.
        if (place is null && Jarvis.Core.Screen.RelativeThing.Parse(control) is { NoAnchor: false } relative && PickWindow(app) is { } start
            && await FindRelativeAsync(relative, start, app is not null, ct).ConfigureAwait(false) is { Found: { } near } rel)
        {
            (found, window) = (near, rel.Window);
            _log.Write($"Click: the {relative.Kind} {relative.Relation} \"{relative.Anchor}\" is {near.Element.Kind} \"{near.Element.Name}\" in {window.App}.");
        }
        else if (place is { } pl)
        {
            var (nth, nthWindow, _, problem) = await LocateNthAsync(pl.Kind, pl.Position, app, ct).ConfigureAwait(false);
            if (nth is null || nthWindow is null) return ToolResult.Fail(problem ?? $"I can't find the {Positions.Say(pl.Position)} {pl.Kind}.");
            (found, window) = (nth, nthWindow);
        }
        else if (await LocateAnywhereAsync(control, app, ct).ConfigureAwait(false) is { } h)
            (found, window) = h;
        else
            return await ClickMissAsync(control, app, ct).ConfigureAwait(false);

        if (Risky(found.Element.Name))
        {
            await PointOnlyAsync(found, window).ConfigureAwait(false);
            return ToolResult.Fail($"\"{found.Element.Name}\" deletes, uninstalls or erases something, so I've only pointed at it. Click it yourself if you're sure.");
        }
        var (ok, message) = Press(found);
        _actions.Write("click_control", new JsonObject { ["control"] = found.Element.Name, ["app"] = window.App }, ok, message);
        _pc!.NoteApp(window.App);
        if (ok) return ToolResult.Done($"Clicked \"{found.Element.Name}\" in {window.App}.", place is null ? "Done." : $"Opening {found.Element.Name}.");
        if (found.Native is not null)
        {
            // A label with no action of its own: show him where it is instead of failing.
            await PointOnlyAsync(found, window).ConfigureAwait(false);
            return ToolResult.Done($"{message} Pointed at it instead.", "I can't press that one for you, so I've highlighted it.");
        }
        return ToolResult.Fail(message);
    }

    /// <summary>
    /// Nothing has that name. For a profile, speech may have got the name a little wrong ("Ryan_Abbot" for
    /// "Ryan_Abbott1"): the clearly closest profile is pointed at (not pressed, it signs in) and he says "do it".
    /// Otherwise the names that are there are said, so he can say one of them.
    /// </summary>
    private async Task<ToolResult> ClickMissAsync(string control, string? app, CancellationToken ct)
    {
        var where = PickWindow(app)?.App ?? app;
        if (Positions.IsAccountWord(control))
        {
            var (row, all, window) = await AccountRowAsync(app, ct).ConfigureAwait(false);
            if (row is not null && window is not null)
            {
                var spoken = Positions.StripKindWord(control);
                var names = string.Join(", ", row.Group.Select(e => e.Name));
                _log.Write($"Click: nothing named \"{control}\" in {window.App}; profiles there: {names}.");
                if (Positions.Closest(row.Group, spoken) is { } near && all.FirstOrDefault(f => f.Element == near) is { } nearFound)
                {
                    await PointOnlyAsync(nearFound, window, canDo: nearFound.Element.CanDo && !Risky(nearFound.Element.Name)).ConfigureAwait(false);
                    return ToolResult.Done($"Nothing in {window.App} is called \"{spoken}\". The closest profile is \"{near.Name}\"; pointed at it, not pressed. Profiles: {names}.",
                        $"I heard {spoken}. Did you mean {near.Name}? Say do it and I'll open it.");
                }
                return ToolResult.Fail($"I can't see a profile called \"{spoken}\" in {window.App}. The profiles there are: {names}. Say one of those, or \"the first profile\".");
            }
        }
        return ToolResult.Fail(where is null ? $"I can't see \"{control}\" in any open window." : $"I can't see \"{control}\" in {where}.");
    }

    private static bool Covers(WindowInfo front, ScreenRect target)
    {
        var r = Jarvis.App.Tools.DesktopControl.RectOf(front.Handle);
        var cx = (target.Left + target.Right) / 2;
        var cy = (target.Top + target.Bottom) / 2;
        return cx >= r.Left && cx < r.Right && cy >= r.Top && cy < r.Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);

    /// <summary>The desktop's icon list (Explorer's SysListView32), so an icon can be pointed at like a row in an app.</summary>
    private static WindowInfo? DesktopIconList(int monitor)
    {
        var host = FindWindow("Progman", null);
        var view = FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
        var worker = IntPtr.Zero;
        // With a split wallpaper, Explorer's icons sit under a WorkerW window instead.
        while (view == IntPtr.Zero && (worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            view = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
        var list = view == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
        return list == IntPtr.Zero ? null : new WindowInfo(list.ToInt64(), "Desktop", "explorer.exe", monitor, WindowState.Normal);
    }

    /// <summary>"Show me where the Minecraft folder is" with nothing to point in: the desktop's icons, found by their label.</summary>
    private async Task<ToolResult?> PointAtDesktopAsync(string thing, CancellationToken ct)
    {
        var icons = DesktopIconList(_selectedMonitor ?? 1);
        if (icons is null) return null;
        var bare = System.Text.RegularExpressions.Regex.Replace(thing, @"\s+(?:folder|file|icon|shortcut|app|program)$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        _uia ??= new Uia();
        var hwnd = (IntPtr)icons.Handle;
        var rect = Jarvis.App.Tools.DesktopControl.RectOf(icons.Handle);
        var items = (await Task.Run(() => _uia.Elements(hwnd, rect, max: 600, withText: true), ct).ConfigureAwait(false)).ToList();
        foreach (var name in new[] { thing, bare }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var element = UiElements.Find(items.Select(f => f.Element).ToList(), name);
            var found = element is null ? null : items.FirstOrDefault(f => f.Element == element);
            if (found is null) continue;
            await PointOnlyAsync(found, icons, canDo: found.Element.CanDo && !Risky(found.Element.Name)).ConfigureAwait(false);
            if (_pc!.Files.Folder("desktop") is { } desk && Directory.Exists(Path.Combine(desk, found.Element.Name)))
                RememberFolder(Path.Combine(desk, found.Element.Name));
            _actions.Write("point_at", new JsonObject { ["thing"] = thing, ["app"] = "Desktop" }, true, found.Element.Name);
            return ToolResult.Done($"Pointing at \"{found.Element.Name}\" on the desktop.", "Here it is, on the desktop.");
        }
        return null;
    }

    private Task PointOnlyAsync(Uia.Found found, WindowInfo window, bool canDo = false) => OnUi(() =>
    {
        EndGuide();
        _guidePointOnly = true;
        _guideWindow = (IntPtr)window.Handle;
        _guideStep = 1;
        ShowGuide(new GuideStep(1, $"{found.Element.Name} is here", canDo ? "Click it, or tap me and I'll do it." : "Click it.", found.Element.Rect, canDo,
            Approximate: false, Heading: $"Here it is · {window.App}", Single: true), found);
        return true;
    });

    // ------------------------------------------------------------ search inside an app, scroll an app, clear a box

    /// <summary>The last box JARVIS typed into, so "delete that" and "undo" empty exactly that box.</summary>
    private sealed record TypedBox(string App, int TabId, Uia.Found? Box, DateTime At);

    private TypedBox? _lastTyped;

    private void NoteTyped(string app, int tabId, Uia.Found? box) => _lastTyped = new TypedBox(app, tabId, box, DateTime.UtcNow);

    /// <summary>The last keystrokes JARVIS typed into an app: keystrokes can't be taken back by JARVIS, so undo says so.</summary>
    private (string App, DateTime At)? _lastKeys;

    /// <summary>Fills the app's own search box with the name (Steam: "Search by Name"). Returns the box's name, or null.</summary>
    private async Task<string?> SearchAppForAsync(WindowInfo window, string text, CancellationToken ct)
    {
        _uia ??= new Uia();
        var rect = Jarvis.App.Tools.DesktopControl.RectOf(window.Handle);
        var box = await Task.Run(() => _uia.SearchBox((IntPtr)window.Handle, rect), ct).ConfigureAwait(false);
        if (box is null) return null;
        var (ok, message) = Uia.SetText(box, text);
        _log.Write($"Search in {window.App} ({box.Element.Name}) for \"{text}\": {message}");
        if (!ok) return null;
        NoteTyped(window.App, 0, box);
        await Task.Delay(800, ct).ConfigureAwait(false); // the list filters itself
        return box.Element.Name;
    }

    private async Task<ToolResult> SearchInAppAsync(string query, string? app, CancellationToken ct)
    {
        query = query.Trim().Trim('"', '\'').TrimEnd('.', '?', '!');
        if (query.Length == 0) return ToolResult.Fail("Tell me what to search for.");
        if (NamedAppMissing(app) is { } missing) return ToolResult.Fail(missing);
        var window = PickWindow(app);
        if (window is null) return ToolResult.Fail("No app window is in front.");
        if (window.App == "Brave")
            return ToolResult.Fail("Brave is in front. For a site say \"search YouTube for …\", or open the app you want to search in.");
        if (app is not null && _pc!.Desktop.Foreground()?.Handle != window.Handle)
        {
            _pc.Desktop.Focus(window);
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        var box = await SearchAppForAsync(window, query, ct).ConfigureAwait(false);
        _pc!.NoteApp(window.App);
        _actions.Write("search_in_app", new JsonObject { ["app"] = window.App, ["query"] = query }, box is not null, box ?? "no search box");
        return box is null
            ? ToolResult.Fail($"I can't find a search box in {window.App}. Say \"go to search\" and I'll show you where it is.")
            : ToolResult.Done($"Searched {window.App} for \"{query}\" (in \"{box}\").", $"Searched {window.App} for {query}.");
    }

    /// <summary>
    /// Tabs in the app he means. The app he named ("in VS Code, close this tab"), else the window in front.
    /// Null means Brave: Brave is that window, or he named Brave, the browser or a site ("close the YouTube tab").
    /// An app with no tabs says so, rather than quietly closing a Brave tab he wasn't looking at.
    /// </summary>
    private async Task<ToolResult?> AppTabAsync(string op, string which, CancellationToken ct)
    {
        var request = _currentRequest ?? "";
        if (System.Text.RegularExpressions.Regex.IsMatch(request, @"\b(brave|browser|chrome|web ?page|website)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || SiteIn(request) is not null || SiteIn(which) is not null)
            return null;
        WindowInfo? window = null;
        var named = System.Text.RegularExpressions.Regex.Match(request,
            @"\b(?:in|on)\s+(?:the\s+)?(?<app>[a-z][\w .]*?)(?=\s*,|\s+(?:close|switch|go|open|and|the|this)\b|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // "…on the left": only a real app counts as named (9 Dec: "the tab next to it on the left" took "left" for an app).
        var namedApp = named.Success && PickWindow(named.Groups["app"].Value.Trim()) is { } inNamed ? inNamed : null;
        if (namedApp is not null) window = namedApp;
        window ??= PickWindow(null);
        if (window is null || window.App == "Brave") return null;

        _uia ??= new Uia();
        var rect = Jarvis.App.Tools.DesktopControl.RectOf(window.Handle);
        var all = await Task.Run(() => _uia.Elements((IntPtr)window.Handle, rect, max: 600), ct).ConfigureAwait(false);
        var braveJustNow = namedApp is null && DateTime.UtcNow - _braveTabAt < TimeSpan.FromMinutes(3); // no waiting for tabs that aren't coming
        for (var attempt = 0; attempt < 2 && !braveJustNow && !all.Any(f => f.Element.Kind == "tab"); attempt++)
        {
            // Apps built on Chromium (VS Code, Discord, Steam) build their accessibility list the first time
            // they're asked; right after "focus VS Code" it can still be empty.
            await Task.Delay(700, ct).ConfigureAwait(false);
            all = await Task.Run(() => _uia.Elements((IntPtr)window.Handle, rect, max: 600), ct).ConfigureAwait(false);
        }
        var tabs = all.Where(f => f.Element.Kind == "tab").Select(f => (Found: f, Selected: Uia.IsSelected(f))).ToList();
        // VS Code also calls its sidebar buttons tabs ("Explorer (Ctrl+Shift+E)"): the real tabs are the ones you can close.
        var closable = tabs.Where(t => AppTabs.CloseButton(t.Found.Element, all.Select(f => f.Element)) is not null).ToList();
        if (closable.Count > 0) tabs = closable;
        _log.Write($"Tabs in {window.App}: {tabs.Count} found ({string.Join(", ", tabs.Take(8).Select(t => (t.Selected ? "*" : "") + t.Found.Element.Name))}).");
        if (tabs.Count == 0)
        {
            // Switching to a tab is harmless: with no tabs here (Steam in front) and Brave open, it's Brave's tabs he means.
            if (op == "switch" && namedApp is null && _pc!.Desktop.Windows().Any(w => w.App == "Brave" && w.State != WindowState.Minimized)) return null;
            // "Open a YouTube tab and search for…", then "close this tab": the tab he just had opened in Brave, even though
            // Brave never came to the front (9 Dec live test: "Claude has no tabs I can see").
            if (namedApp is null && DateTime.UtcNow - _braveTabAt < TimeSpan.FromMinutes(3)) return null;
            return ToolResult.Fail($"{window.App} has no tabs I can see. If you meant Brave, say \"in Brave\" too.");
        }

        var index = AppTabs.Pick(tabs.Select(t => (t.Found.Element, t.Selected)).ToList(), which, AppTabs.SpokenName(request));
        if (index is not { } i)
        {
            // "Switch to the dashboard tab" with File Explorer in front (9 Dec): no Explorer tab by that name, so Brave's.
            if (op == "switch" && namedApp is null && which is not ("next" or "previous" or "last")
                && !System.Text.RegularExpressions.Regex.IsMatch(which, @"^\d+$")
                && _pc!.Desktop.Windows().Any(w => w.App == "Brave" && w.State != WindowState.Minimized))
            {
                _log.Write($"No {window.App} tab called \"{which}\": looking in Brave.");
                return null;
            }
            return ToolResult.Fail($"I can't tell which {window.App} tab you mean. Name it, or say the next or the previous one.");
        }
        var target = tabs[i].Found;
        _pc!.NoteApp(window.App);
        if (op == "switch")
        {
            var (ok, message) = Uia.DoIt(target);
            _actions.Write("app_tab", new JsonObject { ["app"] = window.App, ["op"] = "switch", ["tab"] = target.Element.Name }, ok, message);
            return ok ? ToolResult.Done($"Switched to the {window.App} tab \"{target.Element.Name}\".", $"{target.Element.Name}.") : ToolResult.Fail(message);
        }
        var close = AppTabs.CloseButton(target.Element, all.Select(f => f.Element));
        if (close is null)
            return ToolResult.Fail($"The {window.App} tab \"{target.Element.Name}\" has no close button I can press. Close it yourself, sir.");
        var button = all.First(f => f.Element == close);
        var (closed, why) = Uia.DoIt(button);
        _actions.Write("app_tab", new JsonObject { ["app"] = window.App, ["op"] = "close", ["tab"] = target.Element.Name }, closed, why);
        return closed ? ToolResult.Done($"Closed the {window.App} tab \"{target.Element.Name}\".", $"Closed {target.Element.Name}.") : ToolResult.Fail(why);
    }

    /// <summary>The app JARVIS last brought up ("focus Steam") or scrolled by name: a scroll right after with no app named is its.</summary>
    private (string App, DateTime At, bool Focused)? _scrollTarget;

    /// <summary>For page_scroll: a desktop app in front scrolls itself; Brave (or nothing readable) returns null so the page scrolls.</summary>
    private async Task<ToolResult?> ScrollDesktopAsync(string direction, double screens, string? area, string? app, CancellationToken ct)
    {
        var foreground = _pc!.Desktop.Foreground();
        // Right after "focus Steam" (or a scroll in Steam), "on the left side, go to the top" is still Steam's, even if
        // another window came back in front (9 Dec: three scrolls in a row went to Claude while he meant Steam).
        var recent = _scrollTarget is { } target && DateTime.UtcNow - target.At < TimeSpan.FromSeconds(90) ? target : ((string App, DateTime At, bool Focused)?)null;
        if (app is null && recent is { } meant && foreground is not null && !foreground.App.Equals(meant.App, StringComparison.OrdinalIgnoreCase)
            && !meant.App.Equals("Brave", StringComparison.OrdinalIgnoreCase))
        {
            _log.Write($"Scroll: {foreground.App} is in front, but {meant.App} was just {(meant.Focused ? "brought up" : "scrolled")}: scrolling {meant.App}.");
            app = meant.App;
        }
        var front = foreground;
        if (app is { Length: > 0 } named && !named.Contains("brave", StringComparison.OrdinalIgnoreCase))
        {
            // "In Steam, scroll up": Steam's window, even if another one is in front (never moved, never brought forward).
            var windows = _pc.Desktop.Windows().Where(w => w.Title != "JARVIS" && w.State != WindowState.Minimized).ToList();
            front = WindowFinder.Find(windows, named, _pc.LastApp);
            if (front is null) return ToolResult.Fail($"{named} isn't open.", $"{char.ToUpperInvariant(named[0]) + named[1..]} isn't open.");
        }
        if (front is null || front.Title == "JARVIS" || front.App == "Brave") return null;
        var inFront = foreground is not null && foreground.Handle == front.Handle;
        _uia ??= new Uia();
        var (ok, moved, message) = await Task.Run(() => _uia.Scroll((IntPtr)front.Handle, direction, screens, area), ct).ConfigureAwait(false);
        _actions.Write("scroll_app", new JsonObject { ["app"] = front.App, ["direction"] = direction }, ok, message);
        _pc.NoteApp(front.App);
        if (!ok)
        {
            // Nothing scrolls through accessibility (Steam draws its own page): turn the mouse wheel over the window's
            // middle instead, the way a hand would. Top and bottom: enough notches to get there.
            var r = Jarvis.App.Tools.DesktopControl.RectOf(front.Handle);
            if (r.Width < 80 || r.Height < 80) return ToolResult.Fail($"{message} ({front.App}).");
            // The wheel goes to whatever is under it: only over the window in front. One he just asked to bring up comes up
            // again first (he asked for it to be in front).
            if (!inFront && recent is { Focused: true } asked && asked.App.Equals(front.App, StringComparison.OrdinalIgnoreCase) && _pc.Desktop.Focus(front))
            {
                inFront = true;
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
            if (!inFront) return ToolResult.Fail($"{front.App} is behind another window, and it only scrolls under the mouse wheel. Say \"focus {front.App}\" first.",
                $"{front.App} is behind another window. Bring it up and I'll scroll it.");
            var notches = direction switch { "top" => 60, "bottom" => -60, "up" => (int)Math.Ceiling(5 * screens), _ => -(int)Math.Ceiling(5 * screens) };
            // "On the left side, scroll up": the wheel over that side (Steam's game list), not the middle of the window.
            var x = Jarvis.Core.Screen.ScrollSpot.X(r.Left, r.Width, area);
            var wheeled = await Task.Run(() => Jarvis.App.Tools.KeyboardInput.Wheel(x, r.Top + r.Height / 2, notches), ct).ConfigureAwait(false);
            _actions.Write("scroll_app_wheel", new JsonObject { ["app"] = front.App, ["direction"] = direction }, wheeled, "");
            if (!wheeled) return ToolResult.Fail($"{message} ({front.App}), and the mouse wheel didn't go through.");
            if (app is not null) _scrollTarget = (front.App, DateTime.UtcNow, recent is { Focused: true } f && f.App.Equals(front.App, StringComparison.OrdinalIgnoreCase));
            return ToolResult.Done($"Scrolled {front.App} {direction} with the mouse wheel.",
                direction switch { "top" => "Back to the top.", "bottom" => "At the bottom.", "up" => "Scrolled up.", _ => "Scrolled down." });
        }
        if (app is not null) _scrollTarget = (front.App, DateTime.UtcNow, recent is { Focused: true } kept && kept.App.Equals(front.App, StringComparison.OrdinalIgnoreCase));
        if (!moved) return ToolResult.Done($"{front.App} didn't move: already at the {(direction is "up" or "top" ? "top" : "bottom")}.",
            direction is "up" or "top" ? "That's the top." : "That's the bottom.");
        return ToolResult.Done($"Scrolled {front.App} {direction}.", direction switch { "top" => "Back to the top.", "bottom" => "At the bottom.", "up" => "Scrolled up.", _ => "Scrolled down." });
    }

    /// <summary>"Delete that": empties the box JARVIS last typed into, or the box with the cursor. Never deletes files.</summary>
    private async Task<ToolResult> ClearTextAsync(CancellationToken ct)
    {
        var last = _lastTyped is { } l && DateTime.UtcNow - l.At < TimeSpan.FromMinutes(10) ? l : null;
        var front = _pc!.Desktop.Foreground();
        if (last is { Box: { } box })
        {
            var (ok, message) = Uia.SetText(box, "");
            _actions.Write("clear_text", new JsonObject { ["app"] = last.App }, ok, message);
            if (ok) { _lastTyped = null; return ToolResult.Done($"Cleared \"{box.Element.Name}\" in {last.App}.", "Cleared it."); }
        }
        if (last is { TabId: > 0 } || front?.App == "Brave")
        {
            if (_browser is not { Connected: true }) return ToolResult.Fail("Brave isn't connected, so I can't clear that box.");
            if (_browser.ExtensionProtocol < 15)
                return ToolResult.Fail("Clearing a box needs the Brave extension update: run scripts\\setup-browser.ps1, then reload JARVIS Tab Control in brave://extensions.");
            var tabId = last?.TabId ?? 0;
            if (tabId == 0)
            {
                var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
                tabId = windows.FirstOrDefault()?.Tabs.FirstOrDefault(t => t.Active)?.Id ?? 0;
            }
            if (tabId == 0) return ToolResult.Fail("There's no page with a box to clear.");
            var reply = await _browser.SendAsync("type", new JsonObject { ["tabId"] = tabId, ["text"] = "", ["send"] = false, ["clear"] = true }, ct, 15000).ConfigureAwait(false);
            var done = reply?["ok"]?.GetValue<bool>() == true;
            _actions.Write("clear_text", new JsonObject { ["app"] = "Brave" }, done, reply?["error"]?.GetValue<string>() ?? "");
            if (!done) return ToolResult.Fail(reply?["error"]?.GetValue<string>() ?? "The box didn't empty.");
            _lastTyped = null;
            return ToolResult.Done("Cleared the message box.", "Cleared it.");
        }
        _uia ??= new Uia();
        var focused = await Task.Run(() => _uia.FocusedTextBox(), ct).ConfigureAwait(false);
        if (focused is null) return ToolResult.Fail("I don't know which box to clear. Click into it, or say it right after I type.");
        var (cleared, why) = Uia.SetText(focused, "");
        _actions.Write("clear_text", new JsonObject { ["app"] = front?.App ?? "" }, cleared, why);
        return cleared ? ToolResult.Done($"Cleared \"{focused.Element.Name}\".", "Cleared it.") : ToolResult.Fail(why);
    }

    /// <summary>A document or code area (Notepad's "Text editor", a code editor): typed as keystrokes, not set as a value.</summary>
    private static bool IsDocumentBox(Uia.Found box) =>
        System.Text.RegularExpressions.Regex.IsMatch(box.Element.Name, @"editor content|text editor|^editor\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// "Type Battlefield 6" while a desktop app is in front: fills the box the guide is pointing at, or the
    /// window's search box, through its accessibility value; in a document, or where there's no box, it types
    /// keystrokes into the window in front.
    /// </summary>
    private async Task<ToolResult> TypeIntoAppAsync(string text, CancellationToken ct)
    {
        var window = PickWindow(null);
        if (window is null) return ToolResult.Fail("No app window is in front to type into.");
        if (TypedText.IsSendWord(text)) return await PressKeysAsync("enter", null, ct).ConfigureAwait(false); // "send it": Enter sends in most apps
        text = TypedText.Clean(text);
        var guided =_guideTarget is { Native: not null } g && g.Element.Kind is "text box" or "dropdown" && Uia.TakesText(g) ? g : null;
        var box = guided;
        if (box is null)
        {
            // A plain "type X" goes where the cursor is. It never goes into a search box picked by name
            // (that put "what is wrong with this" into Claude's "Search settings" box in the log).
            _uia ??= new Uia();
            var rect = Jarvis.App.Tools.DesktopControl.RectOf(window.Handle);
            var focused = await Task.Run(() => _uia.FocusedTextBox(), ct).ConfigureAwait(false);
            if (focused is not null && !focused.Element.Name.Contains("search", StringComparison.OrdinalIgnoreCase)) box = focused;
            else
            {
                var all = await Task.Run(() => _uia.Elements((IntPtr)window.Handle, rect, max: 600), ct).ConfigureAwait(false);
                var boxes = all.Where(f => f.Element.Kind is "text box" or "dropdown" && Uia.TakesText(f)
                                           && !f.Element.Name.Contains("search", StringComparison.OrdinalIgnoreCase)).ToList();
                box = boxes.Count == 1 ? boxes[0] : null;
            }
        }
        if (box is null || IsDocumentBox(box))
        {
            // No box JARVIS can set directly (Notepad's document, PowerShell, a code editor, a plain window): the owner
            // asked for keystrokes, so they go where the cursor is in the window in front. Never into another window.
            if (_pc!.Desktop.Foreground()?.Handle != window.Handle)
            {
                _pc.Desktop.Focus(window);
                await Task.Delay(350, ct).ConfigureAwait(false);
            }
            if (_pc.Desktop.Foreground()?.Handle != window.Handle)
            {
                _actions.Write("type_in_app", new JsonObject { ["app"] = window.App, ["text"] = text }, false, "not in front");
                return ToolResult.Fail($"Windows wouldn't put {window.App} in front, so I didn't type anything.");
            }
            var typed = await Task.Run(() => Jarvis.App.Tools.KeyboardInput.TypeText(text), ct).ConfigureAwait(false);
            _actions.Write("type_in_app", new JsonObject { ["app"] = window.App, ["text"] = text, ["method"] = "keys" }, typed, typed ? "typed" : "keys refused");
            if (!typed) return ToolResult.Fail($"Windows didn't accept the keys for {window.App}. If it runs as administrator, Windows blocks typing into it.");
            _lastKeys = (window.App, DateTime.UtcNow);
            return ToolResult.Done($"Typed it into {window.App}.", "Typed it.");
        }

        var (ok, message) = Uia.SetText(box, text);
        if (ok) NoteTyped(window.App, 0, box);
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
