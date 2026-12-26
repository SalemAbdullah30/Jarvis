using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

public enum DesktopKind
{
    Open, Close, SwitchTo, Fullscreen, ExitFullscreen, Minimize, Maximize, Restore,
    PlayPause, Play, Pause, Next, Previous,
    VolumeUp, VolumeDown, VolumeSet, Mute, Unmute,
    Type, Press, ScrollUp, ScrollDown, ListWindows, Screenshot, MoveTo,
    /// <summary>To a spot or size on its screen (Placement).</summary>
    Place,
    /// <summary>Several windows next to each other.</summary>
    Arrange,
    ToWorkspace, Workspace,
    SaveLayout, RestoreLayout, ForgetLayout, ListLayouts, AllBack,
    Click, DoubleClick, RightClick, Drag, ScrollLeft, ScrollRight,
    ReadScreen, ReadClipboard, SetClipboard,
    /// <summary>A tab, a page, a search (<see cref="ComputerOrders"/>); OpenUrl is the agent's part of it.</summary>
    Browser, OpenUrl,
    /// <summary>The screen lock; what sound comes out of; a page of the system settings.</summary>
    Lock, ListSound, SetSound, Settings,
}

/// <summary>
/// A quick desktop command on an Ubuntu machine: what to do, and to what. <see cref="Target"/> is an app or window
/// name, "this" for the window in front, or empty; <see cref="Value"/> is a number (volume, screen) or text (type, press).
/// <see cref="WindowId"/> and <see cref="AppId"/> name the exact window or app, once it's known which one he means.
/// </summary>
public sealed record DesktopCommand(DesktopKind Kind, string Target = "", string Value = "", string WindowId = "", string AppId = "")
{
    public bool OnThis => Target is "" or "this";
}

/// <summary>
/// Plain desktop orders said the way Salem says them ("close this", "open Firefox", "switch to Jellyfin", "make it full
/// screen", "volume up", "pause", "type hello", "press F11"). They run at once on the Ubuntu desktop, with no model in
/// between; anything else ("close the movie tab and open the dashboard") goes to the model with the same tools.
/// </summary>
public static partial class DesktopCommands
{
    public static DesktopCommand? Parse(string text)
    {
        var raw = text.Trim().TrimEnd('.', '!', '?').Trim();
        var t = LeadIn().Replace(Clean(raw), "").Trim();
        t = Trailing().Replace(t, "").Trim();
        if (t.Length == 0) return null;
        Match m;

        // Typing keeps his words as said, except the full stop speech-to-text adds to every sentence.
        var said = text.Trim();
        if (said.EndsWith('.') && !said.EndsWith("..", StringComparison.Ordinal)) said = said[..^1];
        if (Type().Match(said) is { Success: true } typed) return new DesktopCommand(DesktopKind.Type, Value: typed.Groups["text"].Value.Trim().Trim('"', '\''));
        if ((m = Press().Match(t)).Success) return new DesktopCommand(DesktopKind.Press, Value: m.Groups["keys"].Value.Trim());
        // Two steps in one sentence ("open Firefox and make it full screen"): the model does them one by one.
        if (Steps().IsMatch(t)) return null;

        if (ExitFull().IsMatch(t)) return new DesktopCommand(DesktopKind.ExitFullscreen, TargetOf(ExitFull().Match(t)));
        if ((m = Full().Match(t)).Success) return new DesktopCommand(DesktopKind.Fullscreen, TargetOf(m));
        if ((m = Minimize().Match(t)).Success) return new DesktopCommand(DesktopKind.Minimize, TargetOf(m));
        if ((m = Maximize().Match(t)).Success) return new DesktopCommand(DesktopKind.Maximize, TargetOf(m));
        if ((m = Restore().Match(t)).Success) return new DesktopCommand(DesktopKind.Restore, TargetOf(m));

        if ((m = VolumeTo().Match(t)).Success) return new DesktopCommand(DesktopKind.VolumeSet, Value: m.Groups["n"].Value);
        if (VolumeUp().IsMatch(t)) return new DesktopCommand(DesktopKind.VolumeUp);
        if (VolumeDown().IsMatch(t)) return new DesktopCommand(DesktopKind.VolumeDown);
        if (Unmute().IsMatch(t)) return new DesktopCommand(DesktopKind.Unmute);
        if (Mute().IsMatch(t)) return new DesktopCommand(DesktopKind.Mute);
        if (PlayPause().IsMatch(t)) return new DesktopCommand(DesktopKind.PlayPause);
        if (PauseIt().IsMatch(t)) return new DesktopCommand(DesktopKind.Pause);
        if (PlayIt().IsMatch(t)) return new DesktopCommand(DesktopKind.Play);
        if (NextTrack().IsMatch(t)) return new DesktopCommand(DesktopKind.Next);
        if (PreviousTrack().IsMatch(t)) return new DesktopCommand(DesktopKind.Previous);

        if (ScrollUp().IsMatch(t)) return new DesktopCommand(DesktopKind.ScrollUp);
        if (ScrollDown().IsMatch(t)) return new DesktopCommand(DesktopKind.ScrollDown);
        if (List().IsMatch(t)) return new DesktopCommand(DesktopKind.ListWindows);
        if (Screenshot().IsMatch(t)) return new DesktopCommand(DesktopKind.Screenshot);

        if ((m = Close().Match(t)).Success) return new DesktopCommand(DesktopKind.Close, TargetOf(m));
        if ((m = SwitchTo().Match(t)).Success) return Named(DesktopKind.SwitchTo, m);
        if ((m = Open().Match(t)).Success) return Named(DesktopKind.Open, m);
        return null;
    }

    private static DesktopCommand? Named(DesktopKind kind, Match m)
    {
        var target = TargetOf(m);
        if (target is "" or "this") return null; // "open it" with nothing named: let the model ask
        // "open a new tab", "open the door": not an app. "open the editor then full screen it": two steps, for the model.
        if (NotAnApp().IsMatch(target) || Steps().IsMatch(target)) return null;
        return new DesktopCommand(kind, target);
    }

    private static string TargetOf(Match m)
    {
        var target = m.Groups["target"].Success ? m.Groups["target"].Value.Trim() : "";
        target = Article().Replace(target, "").Trim();
        target = Where().Replace(target, "").Trim();  // "steam on my second monitor" → "steam"
        target = AppWord().Replace(target, "").Trim();
        return target is "it" or "this" or "that" or "this window" or "that window" or "the window" or "window" or "this one" or "this app" ? "this" : target;
    }

    private static string Clean(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"[^\p{L}\p{N}\s'+%-]", " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    /// <summary>A spoken volume: "fifty" → 50, "30" → 30, "a hundred" → 100. Null if it isn't a number from 0 to 100.</summary>
    public static int? Percent(string value)
    {
        var v = value.Trim().ToLowerInvariant().Replace("percent", "").Replace("%", "").Trim();
        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n is >= 0 and <= 100 ? n : null;
        var words = new Dictionary<string, int>
        {
            ["zero"] = 0, ["ten"] = 10, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60,
            ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90, ["hundred"] = 100, ["a hundred"] = 100, ["one hundred"] = 100,
            ["half"] = 50, ["max"] = 100, ["maximum"] = 100, ["full"] = 100,
        };
        var parts = v.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (words.TryGetValue(v, out var exact)) return exact;
        if (parts.Length == 2 && words.TryGetValue(parts[0], out var tens) && tens % 10 == 0 && tens < 100)
        {
            var ones = Array.IndexOf(["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"], parts[1]);
            if (ones > 0) return tens + ones;
        }
        return null;
    }

    [GeneratedRegex(@"^(?:(?:hey|ok|okay|so|um|uh|now|alright|all right|actually|please|just|quickly|jarvis|go ahead and|i need you to|i want you to|i'd like you to|(?:can|could|would|will) you(?: please)?|would you mind)\s+)+")]
    private static partial Regex LeadIn();

    [GeneratedRegex(@"\s+(?:please|for me|now|right now|thanks|thank you|jarvis|sir)$")]
    private static partial Regex Trailing();

    [GeneratedRegex(@"^(?:the|a|an|my|our|that|this)\s+(?=\S)")]
    private static partial Regex Article();

    [GeneratedRegex(@"\s+(?:on|in) (?:my |the )?(?:first |second |other |left |right |main |big )?(?:monitor|screen|tv|display)(?: \w+)?$")]
    private static partial Regex Where();

    [GeneratedRegex(@"\s+(?:app|application|program|window|again)$")]
    private static partial Regex AppWord();

    [GeneratedRegex(@"\b(?:then|and then|after that|and (?:make|put|type|close|open|switch|play|pause|full ?screen|minimi[sz]e|maximi[sz]e))\b")]
    private static partial Regex Steps();

    [GeneratedRegex(@"^(?:a |an |the )?(?:new )?(?:tab|door|window|link|file|folder|page|email|message|mind|ticket|account|issue)\b|^(?:up|it up)$")]
    private static partial Regex NotAnApp();

    // "type hello world" keeps his capitals and punctuation, so it's matched on the original words.
    [GeneratedRegex(@"^(?:(?:hey|ok|okay|please|jarvis|can you|could you|would you)[\s,]+)*(?:type|write|enter the text)\s+(?<text>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Type();

    [GeneratedRegex(@"^(?:press|hit|push|tap)\s+(?:the\s+)?(?<keys>(?:ctrl|control|alt|shift|super|windows|cmd|escape|esc|enter|return|space|spacebar|tab|backspace|delete|home|end|page up|page down|up|down|left|right|f\d{1,2}|[a-z0-9])(?:\s*(?:\+|plus|and)?\s*(?:ctrl|control|alt|shift|super|windows|escape|esc|enter|return|space|spacebar|tab|backspace|delete|home|end|page up|page down|up|down|left|right|f\d{1,2}|[a-z0-9]))*)(?:\s+key)?$")]
    private static partial Regex Press();

    [GeneratedRegex(@"^(?:make |put |turn |go |set )?(?:(?<target>.+?)\s+)?(?:full ?screen|fullscreen)(?:\s+(?:mode|on))?$|^(?:full ?screen|fullscreen)\s+(?<target>.+)$|^(?:make|put)\s+(?<target>.+?)\s+(?:in |into )?full ?screen$")]
    private static partial Regex Full();

    [GeneratedRegex(@"^(?:exit|leave|quit|get out of|stop|turn off|undo|no more)\s+(?:the\s+)?full ?screen(?:\s+(?:mode|on|for))?(?:\s+(?<target>.+))?$|^(?:make\s+)?(?<target>.+?)\s+not full ?screen$")]
    private static partial Regex ExitFull();

    [GeneratedRegex(@"^(?:minimi[sz]e|hide)(?:\s+(?<target>.+))?$")]
    private static partial Regex Minimize();

    [GeneratedRegex(@"^(?:maximi[sz]e|make\s+(?<target>.+?)\s+(?:bigger|big|fill the screen))(?:\s+(?<target>.+))?$")]
    private static partial Regex Maximize();

    [GeneratedRegex(@"^(?:restore|unminimi[sz]e|unmaximi[sz]e|make\s+(?<target>.+?)\s+smaller)(?:\s+(?<target>.+))?$")]
    private static partial Regex Restore();

    [GeneratedRegex(@"^(?:set |put |turn )?(?:the )?(?:volume|sound)\s+(?:to|at)\s+(?<n>[\w\s-]+?)(?:\s*(?:percent|%))?$|^(?:volume)\s+(?<n>\d{1,3})(?:\s*(?:percent|%))?$")]
    private static partial Regex VolumeTo();

    [GeneratedRegex(@"^(?:turn (?:it|the volume|the sound|the tv) up|turn up the (?:volume|sound|tv)|volume up|louder|make it louder|raise the volume|increase the volume|more volume)(?:\s+(?:a bit|a little|more))?$")]
    private static partial Regex VolumeUp();

    [GeneratedRegex(@"^(?:turn (?:it|the volume|the sound|the tv) down|turn down the (?:volume|sound|tv)|volume down|quieter|softer|make it quieter|lower the volume|decrease the volume|less volume)(?:\s+(?:a bit|a little|more))?$")]
    private static partial Regex VolumeDown();

    [GeneratedRegex(@"^(?:mute|mute the (?:sound|volume|tv|audio)|mute it|turn off the sound)$")]
    private static partial Regex Mute();

    [GeneratedRegex(@"^(?:unmute|unmute the (?:sound|volume|tv|audio)|unmute it|turn (?:the )?sound (?:back )?on)$")]
    private static partial Regex Unmute();

    [GeneratedRegex(@"^(?:play pause|play/pause|toggle play)$")]
    private static partial Regex PlayPause();

    [GeneratedRegex(@"^(?:pause|pause it|pause the (?:music|movie|video|show|song|episode|film|player)|pause (?:music|jellyfin|the tv)|hold on pause)$")]
    private static partial Regex PauseIt();

    [GeneratedRegex(@"^(?:play|resume|unpause|continue playing|keep playing|play it|resume it|resume the (?:music|movie|video|show|song|episode|film)|play the (?:music|movie|video|show|episode))$")]
    private static partial Regex PlayIt();

    [GeneratedRegex(@"^(?:next|skip|skip it|skip this|next (?:song|track|episode|video|one)|skip (?:the |this )?(?:song|track|episode|video)|play the next (?:song|track|episode|one))$")]
    private static partial Regex NextTrack();

    [GeneratedRegex(@"^(?:previous|go back a (?:song|track)|previous (?:song|track|episode|video|one)|last (?:song|track)|play the previous (?:song|track|episode|one))$")]
    private static partial Regex PreviousTrack();

    [GeneratedRegex(@"^scroll up(?:\s+(?:a bit|a little|more))?$")]
    private static partial Regex ScrollUp();

    [GeneratedRegex(@"^scroll(?: down)?(?:\s+(?:a bit|a little|more))?$")]
    private static partial Regex ScrollDown();

    [GeneratedRegex(@"^(?:what(?:'s| is| are)? (?:open|running)(?: on (?:the )?(?:tv|screen|desktop))?|what (?:windows|apps|programs) are (?:open|running)|list (?:the |my |all )?(?:windows|open apps|apps)|show (?:me )?(?:the |my )?(?:open )?windows)$")]
    private static partial Regex List();

    [GeneratedRegex(@"^(?:take a screenshot|screenshot|take a screen shot|capture the screen|grab the screen)$")]
    private static partial Regex Screenshot();

    // Not "shut down": that's the machine, never a window.
    [GeneratedRegex(@"^(?:close|quit|exit|kill)\b\s*(?<target>.*)$")]
    private static partial Regex Close();

    [GeneratedRegex(@"^(?:switch to|go to|go back to|bring up|bring back|focus on|focus|show me|show|jump to|take me to|back to)\s+(?<target>.+)$")]
    private static partial Regex SwitchTo();

    [GeneratedRegex(@"^(?:open up|open|launch|start|run|load|fire up|pull up|put on)\s+(?<target>.+)$")]
    private static partial Regex Open();
}

/// <summary>An installed app or an open window, as the desktop helper reports them.</summary>
public sealed record DesktopApp(string Id, string Name);

/// <summary>
/// Which app or window he means: "firefox", "fire fox", "the browser", "movies", "home server", "jelly fin". Exact
/// names first, then the start of a name, then the words in it, then a few everyday words for common apps.
/// </summary>
public static class AppMatcher
{
    private static readonly Dictionary<string, string[]> Everyday = new(StringComparer.OrdinalIgnoreCase)
    {
        ["browser"] = ["firefox", "chrome", "chromium", "brave", "epiphany"],
        ["internet"] = ["firefox", "chrome", "chromium", "brave"],
        ["web"] = ["firefox", "chrome", "chromium", "brave"],
        ["files"] = ["nautilus", "files"],
        ["file manager"] = ["nautilus", "files"],
        ["terminal"] = ["ptyxis", "gnome-terminal", "terminal", "console"],
        ["settings"] = ["gnome-control-center", "settings"],
        ["text editor"] = ["gnome-text-editor", "text editor", "gedit"],
        ["calculator"] = ["gnome-calculator", "calculator"],
        ["music"] = ["rhythmbox", "spotify", "music"],
        ["videos"] = ["totem", "videos", "showtime"],
        ["dashboard"] = ["home server", "dashboard"],
        ["store"] = ["snap-store", "app center", "software"],
    };

    /// <summary>The best match, or null when nothing is close enough to act on.</summary>
    public static DesktopApp? Best(string spoken, IReadOnlyList<DesktopApp> candidates)
    {
        var want = Squash(spoken);
        if (want.Length == 0 || candidates.Count == 0) return null;
        DesktopApp? best = null;
        var bestScore = 0;
        foreach (var app in candidates)
        {
            var score = Score(want, spoken, app);
            if (score > bestScore) { best = app; bestScore = score; }
        }
        if (bestScore == 0 && Everyday.TryGetValue(spoken.Trim(), out var hints))
            foreach (var hint in hints)
                if (candidates.FirstOrDefault(a => Squash(a.Name).Contains(Squash(hint)) || Squash(a.Id).Contains(Squash(hint))) is { } found)
                    return found;
        return bestScore >= 40 ? best : null;
    }

    private static int Score(string want, string spoken, DesktopApp app)
    {
        var name = Squash(app.Name);
        var id = Squash(Path.GetFileNameWithoutExtension(app.Id).Split('.').Last().Split('_').First());
        if (name == want || id == want) return 100;
        if (name.StartsWith(want, StringComparison.Ordinal) || id.StartsWith(want, StringComparison.Ordinal)) return 80;
        var words = spoken.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).ToList();
        var nameWords = app.Name.ToLowerInvariant().Split(' ', '-', '_');
        if (words.Count > 0 && words.All(w => nameWords.Any(n => n.StartsWith(w, StringComparison.Ordinal)))) return 70;
        if (want.Length >= 4 && (name.Contains(want, StringComparison.Ordinal) || id.Contains(want, StringComparison.Ordinal))) return 60;
        if (want.Length >= 5 && Close(want, name)) return 45; // "jelly fin" → "jellyfin", one letter off
        return 0;
    }

    /// <summary>Lower case, letters and digits only: "Fire Fox" and "firefox" are the same.</summary>
    public static string Squash(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static bool Close(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length] <= 1;
    }
}

/// <summary>Words for the desktop: key names, the volume as wpctl reports it, and what's open, said aloud.</summary>
public static partial class DesktopSpeech
{
    /// <summary>"ctrl plus t" → [ctrl, t]; "ctrl+shift+t" → [ctrl, shift, t]; "page down" → [page down]; "f11" → [f11].</summary>
    public static IReadOnlyList<string> Keys(string spoken)
    {
        var t = Regex.Replace(spoken.Trim().ToLowerInvariant(), @"\s*(?:\+|\bplus\b|\band\b)\s*", "+");
        t = Regex.Replace(t, @"\bpage\s+(up|down)\b", "page $1").Replace("control", "ctrl").Replace("spacebar", "space");
        var keys = new List<string>();
        foreach (var part in t.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = part.Trim();
            if (p.StartsWith("page ", StringComparison.Ordinal)) { keys.Add(p); continue; }
            // "ctrl t" said without "plus": modifiers first, then the key.
            keys.AddRange(p.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        return keys;
    }

    /// <summary>wpctl get-volume: "Volume: 0.40" → (40, false); "Volume: 0.35 [MUTED]" → (35, true).</summary>
    public static (int Percent, bool Muted)? Volume(string wpctl)
    {
        var m = VolumeLine().Match(wpctl);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        return ((int)Math.Round(v * 100), wpctl.Contains("[MUTED]", StringComparison.Ordinal));
    }

    /// <summary>"Open: Firefox, Jellyfin and Files. Firefox is in front." (each app once, the one in front first).</summary>
    public static string OpenWindows(IReadOnlyList<(string App, bool Focused)> windows)
    {
        var apps = windows.OrderByDescending(w => w.Focused).Select(w => w.App).Where(a => a.Length > 0).Distinct().ToList();
        if (apps.Count == 0) return "Nothing's open on the desktop.";
        var list = apps.Count == 1 ? apps[0] : string.Join(", ", apps.Take(apps.Count - 1)) + " and " + apps[^1];
        var front = windows.FirstOrDefault(w => w.Focused).App;
        return $"Open: {list}." + (!string.IsNullOrEmpty(front) && apps.Count > 1 ? $" {front} is in front." : "");
    }

    [GeneratedRegex(@"Volume:\s*([0-9.]+)")]
    private static partial Regex VolumeLine();
}

/// <summary>The model's "desktop" tool: its action names, and the command each one is.</summary>
public static class DesktopToolActions
{
    public static readonly IReadOnlyDictionary<string, DesktopKind> Names = new Dictionary<string, DesktopKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["open"] = DesktopKind.Open, ["close"] = DesktopKind.Close, ["switch_to"] = DesktopKind.SwitchTo,
        ["fullscreen"] = DesktopKind.Fullscreen, ["exit_fullscreen"] = DesktopKind.ExitFullscreen, ["minimize"] = DesktopKind.Minimize,
        ["maximize"] = DesktopKind.Maximize, ["restore"] = DesktopKind.Restore, ["play"] = DesktopKind.Play, ["pause"] = DesktopKind.Pause,
        ["play_pause"] = DesktopKind.PlayPause, ["next"] = DesktopKind.Next, ["previous"] = DesktopKind.Previous,
        ["volume_up"] = DesktopKind.VolumeUp, ["volume_down"] = DesktopKind.VolumeDown, ["volume_set"] = DesktopKind.VolumeSet,
        ["mute"] = DesktopKind.Mute, ["unmute"] = DesktopKind.Unmute, ["type"] = DesktopKind.Type, ["press"] = DesktopKind.Press,
        ["scroll_up"] = DesktopKind.ScrollUp, ["scroll_down"] = DesktopKind.ScrollDown, ["list_windows"] = DesktopKind.ListWindows,
        ["screenshot"] = DesktopKind.Screenshot, ["move_to_screen"] = DesktopKind.MoveTo,
        ["place"] = DesktopKind.Place, ["side_by_side"] = DesktopKind.Arrange, ["put_everything_back"] = DesktopKind.AllBack, ["save_layout"] = DesktopKind.SaveLayout, ["restore_layout"] = DesktopKind.RestoreLayout,
        ["workspace"] = DesktopKind.Workspace, ["move_to_workspace"] = DesktopKind.ToWorkspace, ["click"] = DesktopKind.Click, ["double_click"] = DesktopKind.DoubleClick, ["right_click"] = DesktopKind.RightClick,
        ["browser"] = DesktopKind.Browser,
    };

    /// <summary>
    /// Not for the model. What's on his screen or clipboard may be a stranger's words (a web page), and must not reach a model that holds
    /// tools; an address could carry something out. The others are only said by him.
    /// </summary>
    public static readonly IReadOnlySet<DesktopKind> OnlyHis = new HashSet<DesktopKind>
    {
        DesktopKind.Lock, DesktopKind.ListSound, DesktopKind.SetSound, DesktopKind.Settings,
        DesktopKind.ReadScreen, DesktopKind.ReadClipboard, DesktopKind.SetClipboard, DesktopKind.OpenUrl, DesktopKind.Drag, DesktopKind.ScrollLeft, DesktopKind.ScrollRight, DesktopKind.ForgetLayout, DesktopKind.ListLayouts,
    };

    /// <summary>The command for the model's call, or null when the action isn't one of the names.</summary>
    public static DesktopCommand? Command(string? action, string? target, string? value)
    {
        if (action is null || !Names.TryGetValue(action.Trim(), out var kind)) return null;
        var t = (target ?? "").Trim();
        if (t is "active" or "current" or "it" or "focused" or "front") t = "this";
        return new DesktopCommand(kind, t, (value ?? "").Trim());
    }
}
