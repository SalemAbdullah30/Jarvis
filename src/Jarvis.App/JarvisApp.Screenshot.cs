using System.Diagnostics;
using System.Text.Json.Nodes;
using Jarvis.App.Guide;
using Jarvis.App.Tools;
using Jarvis.Core.Browser;
using Jarvis.Core.Desktop;
using Jarvis.Core.Tools;
using static Jarvis.App.Native;

namespace Jarvis.App;

/// <summary>
/// "Take a screenshot and paste it in ChatGPT": capture the screen, a monitor, a window or an area
/// the owner selects, keep a copy in Pictures\Screenshots\JARVIS, put it on the clipboard, then deliver it:
/// into any site open in Brave (pasted into its message box through the extension, optionally with a
/// message and Send), into a folder, or next to the app he named (which is brought forward so a
/// Ctrl+V from him finishes it; JARVIS never presses keys).
/// </summary>
internal sealed partial class JarvisApp
{
    private (byte[] Png, string File, byte[]? Pixels, int Width, int Height)? _lastShot;
    private BrowserTab? _lastShotTab;

    /// <summary>
    /// Saves a copy: Pictures\Screenshots\JARVIS, or JARVIS's own data\screenshots folder when Windows
    /// won't allow writing to Pictures (Controlled folder access answers "could not find file").
    /// </summary>
    private bool _picturesBlocked;

    private async Task<string?> SaveShotAsync(byte[] png, CancellationToken ct)
    {
        var name = $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png";
        var pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots", "JARVIS");
        // Windows blocked Pictures once already this session: don't try (and log) it on every screenshot.
        foreach (var folder in _picturesBlocked ? [Path.Combine(_paths.Data, "screenshots")] : new[] { pictures, Path.Combine(_paths.Data, "screenshots") })
        {
            try
            {
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, name);
                await File.WriteAllBytesAsync(file, png, ct).ConfigureAwait(false);
                return file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write($"Screenshot: couldn't save in {folder} ({ex.Message}).{(folder == pictures ? " Using data\\screenshots from now on (the health check says how to allow Pictures)." : "")}");
                if (folder == pictures) _picturesBlocked = true;
            }
        }
        return null;
    }

    private void RegisterScreenshotTools(ToolRegistry r)
    {
        RegisterTypeTools(r);
        var target = new ToolParam("target", "string",
            "Where it goes: a site (\"ChatGPT\", \"Claude\", \"Gmail\", \"Discord\"), \"here\" (the page or app in front), an app, a folder (\"Downloads\"), or \"clipboard\". Empty = clipboard.", Required: false);
        var message = new ToolParam("message", "string", "Text to type with the image, e.g. his question about it.", Required: false);
        var send = new ToolParam("send", "boolean", "Press the site's Send button afterwards (only if he said send / ask).", Required: false);
        r.Add(new ToolSpec("screenshot",
            "Take a screenshot and put it where Salem says (any site open in Brave, the page or app in front, a folder) or on the clipboard.",
            [
                new ToolParam("what", "string", "What to capture: \"screen\" (the monitor in front), \"monitor 1\"/\"monitor 2\", \"window\" (the window in front), an app's name, or \"area\" (he drags a box).", Required: false),
                target, message, send,
            ], Risk.Change,
            async (a, ct) =>
            {
                var what = a.Text("what") ?? "screen";
                var target = a.Text("target");
                // The model sometimes puts the monitor in "target" ("screenshot of my second monitor"): it's what to capture.
                if (target is not null && MonitorWords().IsMatch(target) && what is "screen")
                    (what, target) = (target, null);
                var (shot, problem) = await TakeScreenshotAsync(what, ct).ConfigureAwait(false);
                if (shot is null) return ToolResult.Fail(problem!);
                return await DeliverAsync(shot.Value.Png, target, a.Text("message"), SaidSend(a), ct).ConfigureAwait(false);
            }, QuickAction: true));
        r.Add(new ToolSpec("paste_screenshot",
            "Paste the last screenshot (or the image on the clipboard) into a site open in Brave, the app in front, or a folder.",
            [target, message, send], Risk.Change,
            async (a, ct) =>
            {
                // "Paste to PowerShell" with text copied: the text, pasted there (6 Dec: it looked for a screenshot instead).
                var clipImage = await OnUi(ScreenTools.ClipboardImagePng).ConfigureAwait(false);
                var wantsImage = System.Text.RegularExpressions.Regex.IsMatch(_currentRequest ?? "", @"\b(?:screen ?shots?|images?|pictures?|photos?|snips?|shots?)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!wantsImage && clipImage is null && !string.IsNullOrWhiteSpace(ScreenTools.ClipboardText()))
                    return await PasteTextAsync(a.Text("target"), SaidSend(a), ct).ConfigureAwait(false);
                var png = _lastShot?.Png ?? clipImage;
                if (png is null) return ToolResult.Fail("There's no screenshot yet. Say \"take a screenshot\" first.");
                // "Paste." with no place named: the place he last pasted into, not a guess.
                var where = string.IsNullOrWhiteSpace(a.Text("target")) && _lastPasteTab is { } last ? SpokenSite(last.Site) : a.Text("target");
                return await DeliverAsync(png, where, a.Text("message"), SaidSend(a), ct).ConfigureAwait(false);
            }, QuickAction: true));
    }

    /// <summary>The copied text, pasted with Control V into the app he named (or the one in front), then Enter if he said send.</summary>
    private async Task<ToolResult> PasteTextAsync(string? target, bool send, CancellationToken ct)
    {
        var app = string.IsNullOrWhiteSpace(target) || System.Text.RegularExpressions.Regex.IsMatch(target.Trim(),
            @"^(?:here|there|this|it|that|the app|this app|this window|the window|in front)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? null : target;
        var pasted = await PressKeysAsync("ctrl+v", app, ct).ConfigureAwait(false);
        if (!pasted.Ok) return pasted;
        var where = PickWindow(app)?.App ?? "the app in front";
        if (!send) return ToolResult.Done($"Pasted the copied text into {where}.", "Pasted.");
        await Task.Delay(150, ct).ConfigureAwait(false);
        var sent = await PressKeysAsync("enter", app, ct).ConfigureAwait(false);
        return sent.Ok ? ToolResult.Done($"Pasted the copied text into {where} and pressed Enter.", "Pasted and sent.") : sent;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:(?:my|the)\s+)?(?:(?:first|second|third|main|other|left|right)\s+(?:monitor|screen|display)|(?:monitor|screen|display)\s*(?:1|2|3|one|two|three))$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex MonitorWords();

    private async Task<((byte[] Png, string File)? Shot, string? Problem)> TakeScreenshotAsync(string what, CancellationToken ct)
    {
        var w = System.Text.RegularExpressions.Regex.Replace(what.Trim().ToLowerInvariant(), @"^(?:an?|the|my)\s+", "");
        byte[]? png;
        (byte[] Pixels, int Width, int Height)? raw = null;
        if (w is "area" or "part" or "region" or "a part of the screen" or "snip" or "selection")
        {
            // Windows' own snipping overlay: the owner drags the box himself; the result lands on the clipboard.
            var before = GetClipboardSequenceNumber();
            ShellExecuteW(IntPtr.Zero, "open", "ms-screenclip:", null, null, 1);
            png = null;
            for (var i = 0; i < 120 && png is null; i++) // up to 30 s to drag the box
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                if (GetClipboardSequenceNumber() != before) png = await OnUi(ScreenTools.ClipboardImagePng).ConfigureAwait(false);
            }
            if (png is null) return (null, "No area was selected.");
        }
        else
        {
            _lastShotTab = null;
            var (area, problem) = ShotArea(w);
            if (area is null && await BraveTabAreaAsync(w, ct).ConfigureAwait(false) is { } tabArea) (area, problem) = (tabArea, null);
            if (area is null) return (null, problem);
            var shot = ScreenTools.Screenshot(area);
            if (shot is null) return (null, "Windows wouldn't give me the screen image.");
            png = shot.Value.Png;
            raw = (shot.Value.Pixels, shot.Value.Width, shot.Value.Height);
            var pixels = shot.Value;
            await OnUi(() => ScreenTools.SetClipboardImage(_window, pixels.Pixels, pixels.Width, pixels.Height, pixels.Png)).ConfigureAwait(false);
        }
        var file = await SaveShotAsync(png, ct).ConfigureAwait(false) ?? "(not saved)";
        _lastShot = (png, file, raw?.Pixels, raw?.Width ?? 0, raw?.Height ?? 0);
        _log.Write($"Screenshot ({what}) saved to {file}, {png.Length / 1024} KB, and copied to the clipboard.");
        return ((png, file), null);
    }

    /// <summary>"Screenshot of ChatGPT": a site open in Brave. Switch to its tab, then capture Brave's window.</summary>
    private async Task<ScreenRect?> BraveTabAreaAsync(string what, CancellationToken ct)
    {
        if (_browser is not { Connected: true }) return null;
        var name = System.Text.RegularExpressions.Regex.Replace(what, @"\b(in|on|from)\s+brave\b", "").Trim();
        var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
        var (tab, _) = TabFinder.Find(windows, name);
        if (tab is null) return null;
        await _browser.SendAsync("activate", new JsonObject { ["tabId"] = tab.Id }, ct).ConfigureAwait(false);
        await Task.Delay(450, ct).ConfigureAwait(false); // let the tab paint
        var brave = _pc!.Desktop.Windows().FirstOrDefault(x => x.App == "Brave" && x.State != WindowState.Minimized);
        if (brave is null) return null;
        _lastShotTab = tab;
        return DwmGetWindowRect((IntPtr)brave.Handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0
            ? new ScreenRect(r.Left, r.Top, r.Right, r.Bottom) : DesktopControl.RectOf(brave.Handle);
    }

    private (ScreenRect? Area, string? Problem) ShotArea(string what)
    {
        var monitors = _pc!.Desktop.Monitors();
        var front = _pc.Desktop.Foreground();
        if (what is "screen" or "my screen" or "the screen" or "everything" or "this")
        {
            var m = monitors.FirstOrDefault(x => x.Number == _selectedMonitor) ?? monitors.FirstOrDefault(x => front is not null && x.Number == front.Monitor) ?? monitors.FirstOrDefault(x => x.Primary) ?? monitors[0];
            return (m.Bounds, null);
        }
        if (what.Contains("monitor") || what.Contains("display") || what is "main" or "other")
        {
            var m = Monitors.Resolve(what, monitors, front?.Monitor ?? 1);
            return m is null ? (null, $"There's no {what}; you have {monitors.Count} monitors.") : (m.Bounds, null);
        }
        var window = what is "window" or "this window" or "it" or "the window" ? front
            : WindowFinder.Find(_pc.Desktop.Windows(), what, _pc.LastApp);
        if (window is null) return (null, $"I can't see {what} open.");
        if (window.State == WindowState.Minimized) return (null, $"{window.App} is minimized, so there's nothing to capture.");
        var rect = DwmGetWindowRect((IntPtr)window.Handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0
            ? new ScreenRect(r.Left, r.Top, r.Right, r.Bottom) : DesktopControl.RectOf(window.Handle);
        return (rect, null);
    }

    /// <summary>Puts the image where the owner said.</summary>
    private async Task<ToolResult> DeliverAsync(byte[] png, string? target, string? message, bool send, CancellationToken ct)
    {
        var t = (target ?? "").Trim();
        var key = AppNames.Normalize(t);
        if (key is "" or "clipboard" or "theclipboard")
            return ToolResult.Done("Screenshot taken and copied to the clipboard.", "Screenshot copied. Press Control V wherever you want it.");

        // A folder: save a copy there.
        var folder = KnownFolderPath(t) ?? (Directory.Exists(t) ? t : null);
        if (folder is not null)
        {
            var file = Path.Combine(folder, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
            try
            {
                Directory.CreateDirectory(folder); // Pictures\Screenshots\JARVIS may not exist yet
                await File.WriteAllBytesAsync(file, png, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ToolResult.Fail($"I couldn't save the screenshot in {Path.GetFileName(folder.TrimEnd('\\'))}: {ex.Message}");
            }
            return ToolResult.Done($"Saved the screenshot to {file}.", $"Saved it to {Path.GetFileName(folder.TrimEnd('\\'))}.");
        }

        var front = _pc!.ForegroundApp();
        var here = key is "here" or "this" or "it" or "thispage" or "thistab" or "currenttab";
        // "paste it in the same chat / there / that tab": the tab the screenshot came from.
        if (_lastShotTab is { } shotTab && System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(same|there|that (chat|tab|page|conversation)|this chat)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return await PasteInTabAsync(shotTab, png, message, send, ct).ConfigureAwait(false);
        // A site in Brave: an open tab first, else open the site if JARVIS knows it.
        if (_browser is { Connected: true } && (!here || front == "Brave"))
        {
            var windows = BrowserProtocol.ParseWindows(await _browser.SendAsync("list", null, ct).ConfigureAwait(false));
            BrowserTab? tab = here ? windows.FirstOrDefault()?.Tabs.FirstOrDefault(x => x.Active) : TabFinder.Find(windows, t).Tab;
            if (tab is null && Websites.KnownAddress(t) is { } url)
            {
                var created = await _browser.SendAsync("create", new JsonObject { ["url"] = url }, ct).ConfigureAwait(false);
                if (created?["id"] is JsonValue idv && idv.TryGetValue<int>(out var newId))
                {
                    await Task.Delay(3500, ct).ConfigureAwait(false); // let the site load its message box
                    tab = new BrowserTab(newId, 0, 0, t, url, true, false);
                }
            }
            if (tab is not null) return await PasteInTabAsync(tab, png, message, send, ct).ConfigureAwait(false);
        }

        // A desktop app: bring it forward; the image is on the clipboard for his Ctrl+V.
        var window = here ? _pc.Desktop.Foreground() : WindowFinder.Find(_pc.Desktop.Windows(), t, _pc.LastApp);
        if (window is not null)
        {
            // Make sure the clipboard holds this image (it may have been replaced since the screenshot).
            var last = _lastShot;
            if (last is { Pixels: { } px } && ReferenceEquals(last.Value.Png, png))
                await OnUi(() => ScreenTools.SetClipboardImage(_window, px, last.Value.Width, last.Value.Height, png)).ConfigureAwait(false);
            if (!here) _pc.Desktop.Focus(window);
            return ToolResult.Done($"The screenshot is on the clipboard and {window.App} is in front; Salem presses Ctrl+V to paste it.",
                $"It's ready in {window.App}. Press Control V to paste it.");
        }
        return ToolResult.Fail($"I couldn't find \"{t}\" open in Brave or as an app. The screenshot is on the clipboard.");
    }

    private async Task<ToolResult> PasteInTabAsync(BrowserTab tab, byte[] png, string? message, bool send, CancellationToken ct)
    {
        if (_browser!.ExtensionProtocol < 11)
            return ToolResult.Fail("The Brave extension needs its update for pasting: run scripts\\setup-browser.ps1, then reload JARVIS Tab Control in brave://extensions. The screenshot is on the clipboard meanwhile.");
        await _browser.SendAsync("activate", new JsonObject { ["tabId"] = tab.Id }, ct).ConfigureAwait(false);
        var args = new JsonObject { ["tabId"] = tab.Id, ["png"] = Convert.ToBase64String(png), ["send"] = send };
        if (!string.IsNullOrWhiteSpace(message)) args["text"] = message;
        JsonNode? result = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            result = await _browser.SendAsync("paste_image", args, ct, 30000).ConfigureAwait(false);
            if (result?["ok"]?.GetValue<bool>() == true || result?["error_code"]?.GetValue<string>() != "PASTE_NO_TARGET") break;
            await Task.Delay(1500, ct).ConfigureAwait(false); // the page may still be loading
        }
        var site = SpokenSite(tab.Site);
        if (result?["ok"]?.GetValue<bool>() != true)
        {
            var code = result?["error_code"]?.GetValue<string>();
            return ToolResult.Fail(code == "PAGE_PERMISSION_REQUIRED"
                ? $"I need permission on {result?["site"]}: click the JARVIS icon in Brave and Allow. The screenshot is on the clipboard."
                : $"{result?["error"]?.GetValue<string>() ?? "The page didn't take the image."} The screenshot is on the clipboard.");
        }
        _lastPasteTab = tab;
        _pc!.NoteApp("Brave");
        var sent = result["sent"]?.GetValue<bool>() == true;
        return ToolResult.Done($"Screenshot {result["how"]} into {site}{(message is null ? "" : " with the message")}{(sent ? ", and sent" : "")}.",
            sent ? $"Sent it to {site}." : $"Pasted it into {site}.");
    }
}
