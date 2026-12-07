using System.Text.Json.Nodes;
using Jarvis.Core.Browser;
using Jarvis.Core.Desktop;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>"Type this into ChatGPT": text goes into a page's message box through the Brave extension (DOM), never as keystrokes.</summary>
internal sealed partial class JarvisApp
{
    /// <summary>The page the last screenshot was pasted into, so "type this" after a paste goes to the same chat.</summary>
    private BrowserTab? _lastPasteTab;

    private void RegisterTypeTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("type_in_page",
            "Type text into the message box of a site open in Brave (ChatGPT, Gmail, a search box). Only types; it sends only when send is true. " +
            "Use it for \"type X into ChatGPT\" and for \"type X\" right after a paste.",
            [
                new ToolParam("text", "string", "The words to type, exactly as he said them."),
                new ToolParam("target", "string", "The site, e.g. ChatGPT. Leave out for the page he last pasted into.", Required: false),
                new ToolParam("send", "boolean", "Press the site's Send button after typing (only if he said send).", Required: false),
            ], Risk.Change,
            async (a, ct) => Jarvis.Core.Coding.TypeGuard.IsRequestEcho(a.Text("text") ?? "", _currentRequest)
                ? ToolResult.Fail("That's what you asked me, not a message to type, so I typed nothing.")
                : await TypeInPageAsync(a.Text("text") ?? "", a.Text("target"), SaidSend(a), ct).ConfigureAwait(false),
            QuickAction: true));
        r.Add(new ToolSpec("press_keys",
            "Press a key or shortcut in the app in front: enter (runs a PowerShell command, sends a line), tab, escape, backspace, space, " +
            "arrows, f1-f12, or a combination such as ctrl+s, ctrl+a, ctrl+z, ctrl+shift+t. " +
            "Words that aren't a key are typed as they are. Never invent a folder path or a command Salem didn't say.",
            [new ToolParam("keys", "string", "The key or combination, e.g. enter, ctrl+s."),
             new ToolParam("app", "string", "The app to press them in, when he names one (\"in PowerShell\"). Leave out for the app in front.", Required: false)], Risk.Change,
            async (a, ct) => await PressKeysAsync(a.Text("keys") ?? "", a.Text("app"), ct).ConfigureAwait(false),
            QuickAction: true));
    }

    private async Task<ToolResult> PressKeysAsync(string keys, string? app, CancellationToken ct)
    {
        keys = keys.Trim();
        if (keys.Length == 0) return ToolResult.Fail("Tell me which key to press.");
        var window = PickWindow(string.IsNullOrWhiteSpace(app) ? null : app);
        if (window is null) return ToolResult.Fail(app is null ? "No app window is in front to press keys in." : $"I can't find {app} open to press keys in.");
        var front = _pc!.Desktop.Foreground();
        // PowerShell, Command Prompt, Windows Terminal: the keys go straight into the console, which stays where it
        // is. What he's doing keeps the focus, the keyboard and the mouse (6 Dec: "paste to PowerShell" took his focus).
        if (front?.Handle != window.Handle && Jarvis.App.Tools.ConsoleInput.IsConsole(window) && ConsoleKeysFor(keys) is { } consoleKeys)
        {
            var ok = await Task.Run(() => Jarvis.App.Tools.ConsoleInput.TryWrite(window, consoleKeys.Keys, out var why) ? null : why ?? "refused", ct).ConfigureAwait(false);
            if (ok is null)
            {
                _actions.Write(consoleKeys.Typed ? "type_in_app" : "press_keys", new JsonObject { ["app"] = window.App, ["keys"] = keys, ["background"] = true }, true, "into the console");
                _lastKeys = (window.App, DateTime.UtcNow);
                return consoleKeys.Typed
                    ? ToolResult.Done($"Typed it into {window.App}, without bringing it forward.", "Typed it.")
                    : ToolResult.Done($"Pressed {keys} in {window.App}, without bringing it forward.", keys.Equals("ctrl+v", StringComparison.OrdinalIgnoreCase) ? "Pasted." : $"Pressed {keys}.");
            }
            _log.Write($"Console keys into {window.App} didn't go in ({ok}); bringing it forward for a moment instead.");
        }
        var brought = false;
        if (front?.Handle != window.Handle)
        {
            _pc.Desktop.Focus(window);
            await Task.Delay(350, ct).ConfigureAwait(false);
            brought = true;
        }
        if (_pc.Desktop.Foreground()?.Handle != window.Handle)
            return ToolResult.Fail($"Windows wouldn't put {window.App} in front, so I didn't press anything.");
        try
        {
            var pressed = await Task.Run(() => Jarvis.App.Tools.KeyboardInput.Press(keys), ct).ConfigureAwait(false);
            if (!pressed && keys.Contains(' '))
            {
                // Words, not a key ("go to the project directory"): type them into the window he named, exactly as given.
                var typed = await Task.Run(() => Jarvis.App.Tools.KeyboardInput.TypeText(keys), ct).ConfigureAwait(false);
                _actions.Write("type_in_app", new JsonObject { ["app"] = window.App, ["text"] = keys }, typed, typed ? "typed" : "refused");
                if (!typed) return ToolResult.Fail($"Windows refused the keystrokes in {window.App}.");
                _lastKeys = (window.App, DateTime.UtcNow);
                return ToolResult.Done($"Typed it into {window.App}.", "Typed it.");
            }
            _actions.Write("press_keys", new JsonObject { ["app"] = window.App, ["keys"] = keys }, pressed, pressed ? "pressed" : "unknown key");
            return pressed ? ToolResult.Done($"Pressed {keys} in {window.App}.", $"Pressed {keys}.")
                : ToolResult.Fail($"I don't know the key \"{keys}\". Try enter, tab, escape, backspace, or ctrl plus a letter.");
        }
        finally
        {
            // Brought forward only for the keys: the window he was in goes back in front.
            if (brought && front is not null && front.Handle != window.Handle)
            {
                await Task.Delay(120, CancellationToken.None).ConfigureAwait(false);
                _pc.Desktop.Focus(front);
            }
        }
    }

    /// <summary>The keys for a console: a key he named, the copied text for Control V, or words to type. Null if none fits.</summary>
    private static (IReadOnlyList<Jarvis.Core.Input.ConsoleKeyPress> Keys, bool Typed)? ConsoleKeysFor(string keys)
    {
        var said = keys.Trim().ToLowerInvariant().Replace(" ", "").Replace("control", "ctrl");
        if (said is "ctrl+v")
            return Jarvis.App.Guide.ScreenTools.ClipboardText() is { Length: > 0 } copied ? (Jarvis.Core.Input.ConsoleKeys.ForText(copied), false) : null;
        if (Jarvis.Core.Input.ConsoleKeys.ForKeys(keys) is { } named) return (named, false);
        if (said.Contains('+')) return null; // ctrl+s and the like: only the window itself knows what they do
        return keys.Contains(' ') ? (Jarvis.Core.Input.ConsoleKeys.ForText(keys), true) : null;
    }

    private async Task<ToolResult> TypeInPageAsync(string text, string? target, bool send, CancellationToken ct)
    {
        text = text.Trim();
        if (text.Length == 0) return ToolResult.Fail("Tell me what to type.");
        // "send it" presses Send; it is never typed as the word "send".
        var sendOnly = TypedText.IsSendWord(text);
        text = sendOnly ? text : TypedText.Clean(text);
        send |= sendOnly;

        var t = (target ?? "").Trim();
        var here = t.Length == 0 || AppNames.Normalize(t) is "here" or "this" or "thispage" or "thistab" or "currenttab" or "chat" or "same" or "there";
        // "Type Battlefield 6" with Steam (or any desktop app) in front: type into that app's box, not into a
        // Brave page he isn't looking at. A named site ("type hi into ChatGPT") still goes to that site.
        if (here && _pc!.ForegroundApp() is { } front && front != "Brave")
            return await TypeIntoAppAsync(text, ct).ConfigureAwait(false);
        // "Type X in VS Code" names an app, not a website: type there, never go looking for it in Brave.
        if (!here && PickWindow(t) is { App: not "Brave" } named && !IsSiteName(t))
        {
            if (_pc!.Desktop.Foreground()?.Handle != named.Handle)
            {
                _pc.Desktop.Focus(named);
                await Task.Delay(350, ct).ConfigureAwait(false);
            }
            return await TypeIntoAppAsync(text, ct).ConfigureAwait(false);
        }
        if (_browser is not { Connected: true })
            return ToolResult.Fail("Brave isn't connected, so I can't type into a page. Open Brave with the JARVIS extension first.");
        if (_browser.ExtensionProtocol < 13)
            return ToolResult.Fail("The Brave extension needs its update for typing: run scripts\\setup-browser.ps1, then reload JARVIS Tab Control in brave://extensions.");
        var windows = BrowserProtocol.ParseWindows(await _browser!.SendAsync("list", null, ct).ConfigureAwait(false));
        BrowserTab? tab = here
            ? (_lastPasteTab is { } last && windows.SelectMany(w => w.Tabs).Any(x => x.Id == last.Id)
                ? last
                : windows.FirstOrDefault()?.Tabs.FirstOrDefault(x => x.Active))
            : TabFinder.Find(windows, t).Tab;
        if (tab is null)
            return ToolResult.Fail(here
                ? "There's no page to type into. Paste into a site first, or name the site."
                : $"I can't find {t}: it isn't an open app, and it isn't open in Brave.");

        await _browser.SendAsync("activate", new JsonObject { ["tabId"] = tab.Id }, ct).ConfigureAwait(false);
        JsonNode? result = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            // A send-only request goes as a single space: the page's Send button fires, and nothing is typed.
            result = await _browser.SendAsync("type", new JsonObject { ["tabId"] = tab.Id, ["text"] = sendOnly ? " " : text, ["send"] = send }, ct, 30000).ConfigureAwait(false);
            if (result?["ok"]?.GetValue<bool>() == true || result?["error_code"]?.GetValue<string>() != "PASTE_NO_TARGET") break;
            await Task.Delay(1500, ct).ConfigureAwait(false); // the page may still be loading
        }
        var site = SpokenSite(tab.Site);
        if (result?["ok"]?.GetValue<bool>() != true)
        {
            var code = result?["error_code"]?.GetValue<string>();
            return ToolResult.Fail(code == "PAGE_PERMISSION_REQUIRED"
                ? $"I need permission on {result?["site"]}: click the JARVIS icon in Brave and Allow."
                : result?["error"]?.GetValue<string>() ?? $"{site} didn't take the text.");
        }
        _lastPasteTab = tab;
        NoteTyped("Brave", tab.Id, null);
        _pc!.NoteApp("Brave");
        var sent = result["sent"]?.GetValue<bool>() == true;
        return ToolResult.Done($"Typed the text into {site}{(sent ? " and sent it" : "")}.",
            sent ? $"Sent it to {site}." : $"Typed it into {site}.");
    }

    private volatile string? _currentRequest;

    /// <summary>
    /// "Send" only when the owner said so in this request ("…and send it", "submit", "hit enter"). The model once sent
    /// a message for "add a caption"; this makes that impossible, whatever it puts in the arguments.
    /// </summary>
    private bool SaidSend(ToolArgs a) =>
        a.Values["send"]?.GetValue<bool>() == true && _currentRequest is { } said
        && System.Text.RegularExpressions.Regex.IsMatch(said, @"\b(send|sent|submit|post it|hit enter|press enter|and enter)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Sites that live in Brave even when an app has a similar name ("ChatGPT", "YouTube").</summary>
    private static bool IsSiteName(string name) =>
        AppNames.Normalize(name) is "chatgpt" or "youtube" or "gmail" or "github" or "google" or "reddit" or "twitter" or "x" or "whatsapp";

    /// <summary>How a site is spoken back: "ChatGPT", not "Chatgpt".</summary>
    internal static string SpokenSite(string? site)
    {
        var trimmed = (site ?? "").Trim();
        if (trimmed.Length == 0) return "the page";
        return AppNames.Normalize(trimmed) switch
        {
            "chatgpt" => "ChatGPT",
            "youtube" => "YouTube",
            "github" => "GitHub",
            "gmail" => "Gmail",
            _ => char.ToUpperInvariant(trimmed[0]) + trimmed[1..],
        };
    }
}
