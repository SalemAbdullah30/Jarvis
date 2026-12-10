using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>
/// Everyday tools by voice, no model needed: notes, voice memos, clipboard history, text off the
/// screen, keeping the PC awake, a stopwatch, and quick settings (dark mode, brightness, sound
/// output, Wi-Fi, Bluetooth).
/// </summary>
public static partial class QuickCommands
{
    /// <summary>Notes keep his own words and capitals, so they're read from the raw text.</summary>
    private static QuickCommand? NoteCommand(string raw)
    {
        var text = raw.Trim().TrimEnd('.', '!');
        if (NoteAdd().Match(text) is { Success: true } add && add.Groups["text"].Value.Trim().Length >= 2)
            return new QuickCommand("note_add", new JsonObject { ["text"] = add.Groups["text"].Value.Trim() });
        if (ListAdd().Match(text) is { Success: true } list && list.Groups["text"].Value.Trim().Length >= 2)
            return new QuickCommand("note_add", new JsonObject { ["text"] = list.Groups["text"].Value.Trim(), ["note"] = list.Groups["list"].Value.Trim() + " list" });
        return null;
    }

    private static QuickCommand? Everyday(string t)
    {
        static QuickCommand Q(string tool, JsonObject? args = null, bool modelIfFails = false) => new(tool, args ?? [], modelIfFails);

        if (NoteRead().Match(t) is { Success: true } read)
            return Q("note_read", read.Groups["list"].Success ? new JsonObject { ["note"] = read.Groups["list"].Value + " list" } : null);
        if (NoteOpen().Match(t) is { Success: true } open)
            return Q("note_open", open.Groups["list"].Success ? new JsonObject { ["note"] = open.Groups["list"].Value + " list" } : null);

        if (MemoStart().IsMatch(t)) return Q("voice_memo", new JsonObject { ["action"] = "start" });
        if (MemoStop().Match(t) is { Success: true } stopMemo)
            return Q("voice_memo", new JsonObject { ["action"] = "stop" }, modelIfFails: !stopMemo.Groups["memo"].Success);

        if (AwakeOff().IsMatch(t)) return Q("keep_awake", new JsonObject { ["off"] = true });
        if (AwakeOn().Match(t) is { Success: true } awake)
        {
            var args = new JsonObject();
            if (awake.Groups["n"].Success)
            {
                var n = double.Parse(awake.Groups["n"].Value, CultureInfo.InvariantCulture);
                args["minutes"] = awake.Groups["u"].Value.StartsWith('h') ? n * 60 : n;
            }
            return Q("keep_awake", args);
        }

        if (StopwatchWords().Match(t) is { Success: true } sw)
        {
            var action = sw.Groups["start"].Success ? "start" : sw.Groups["lap"].Success ? "lap" : sw.Groups["stop"].Success ? "stop"
                : sw.Groups["reset"].Success ? "reset" : "status";
            return Q("stopwatch", new JsonObject { ["action"] = action });
        }

        if (DarkMode().Match(t) is { Success: true } dark)
            return Q("quick_setting", new JsonObject { ["setting"] = "dark_mode", ["value"] = dark.Groups["off"].Success ? "off" : "on" });
        if (Brightness().Match(t) is { Success: true } bright)
        {
            var value = bright.Groups["n"].Success ? bright.Groups["n"].Value
                : bright.Groups["max"].Success ? "100" : bright.Groups["up"].Success ? "up" : "down";
            var args = new JsonObject { ["setting"] = "brightness", ["value"] = value };
            if (bright.Groups["mon"].Success) args["monitor"] = bright.Groups["mon"].Value;
            return Q("quick_setting", args);
        }
        if (Radio().Match(t) is { Success: true } radio)
        {
            var which = radio.Groups["bt"].Success || radio.Groups["bt2"].Success ? "bluetooth" : "wifi";
            var off = radio.Groups["off"].Success || radio.Groups["off2"].Success;
            return Q("quick_setting", new JsonObject { ["setting"] = which, ["value"] = off ? "off" : "on" });
        }
        if (AudioOut().Match(t) is { Success: true } output && output.Groups["dev"].Value.Trim() is { Length: >= 2 } device)
            return Q("audio_device", new JsonObject { ["device"] = device, ["kind"] = "output" }, modelIfFails: true);
        if (AudioIn().Match(t) is { Success: true } input && input.Groups["dev"].Value.Trim() is { Length: >= 2 } mic)
            return Q("audio_device", new JsonObject { ["device"] = mic, ["kind"] = "input" }, modelIfFails: true);
        if (AudioList().IsMatch(t)) return Q("audio_device", new JsonObject { ["device"] = "list", ["kind"] = "output" });

        if (ClipShow().IsMatch(t)) return Q("clipboard_history");
        if (ClipClear().IsMatch(t)) return Q("clipboard_clear");
        if (ClipPaste().Match(t) is { Success: true } paste)
            return Q("clipboard_copy", new JsonObject { ["item"] = paste.Groups["before"].Success ? "before" : "last", ["into_box"] = true });
        if (ClipBack().Match(t) is { Success: true } back)
            return Q("clipboard_copy", new JsonObject { ["item"] = back.Groups["which"].Value });

        if (ScreenText().IsMatch(t)) return Q("copy_screen_text");

        if (SumWords().Match(t) is { Success: true } words && Jarvis.Core.Everyday.Calculator.Evaluate(words.Groups["expr"].Value).Ok)
            return Q("calculate", new JsonObject { ["expression"] = words.Groups["expr"].Value });
        if (PickColour().IsMatch(t)) return Q("pick_colour");
        if (ColorUnder().IsMatch(t)) return Q("color_under_cursor");
        // "what app is taking much of my RAM": the real list, so JARVIS never guesses it (voice writes RAM as "ramp" too)
        if (TopProcessWords().Match(t) is { Success: true } top)
            return new QuickCommand("top_processes", new JsonObject { ["by"] = top.Groups["by"].Value.Contains("cpu", StringComparison.OrdinalIgnoreCase) || top.Groups["by"].Value.Contains("processor", StringComparison.OrdinalIgnoreCase) ? "cpu" : "memory" });
        if (SystemWords().IsMatch(t)) return Q("system_status");
        if (AccentWords().IsMatch(t)) return Q("accent_colour");
        if (MonthWords().IsMatch(t)) return Q("calendar_month");
        if (MarkupWords().IsMatch(t)) return Q("screenshot_markup");
        if (WallpaperWords().IsMatch(t)) return Q("change_wallpaper");
        return null;
    }

    [GeneratedRegex(@"^(?:(?:jarvis|hey|please)[\s,]+)*(?:what(?:'s| is)|calculate|work out|how much is|quick math)\s+(?<expr>.*\d.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SumWords();

    /// <summary>Sums with symbols ("2 + 2", "what's (3 - 1) * 4") are read from the raw text: Tidy drops the symbols.</summary>
    private static QuickCommand? BareSum(string raw)
    {
        if (SumSymbols().Match(raw.Trim().TrimEnd('?', '.', '!', ' ')) is { Success: true } symbols
            && Jarvis.Core.Everyday.Calculator.HasOperator(symbols.Groups["expr"].Value)
            && Jarvis.Core.Everyday.Calculator.Evaluate(symbols.Groups["expr"].Value).Ok)
            return new QuickCommand("calculate", new JsonObject { ["expression"] = symbols.Groups["expr"].Value });
        return null;
    }

    [GeneratedRegex(@"^(?:(?:what(?:'s| is)|calculate|work out|how much is|quick math)\s+)?(?<expr>[\d\(][\d\s\.\+\-\*/\^%\(\)]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SumSymbols();

    [GeneratedRegex(@"^(?:(?:open|start|use|show|launch|bring up)\s+(?:the\s+|a\s+|my\s+)?)?(?:colou?r\s+picker|(?:pick|grab)\s+(?:a|the|some)?\s*colou?r(?:\s+(?:from|on|off|under)\s+(?:the\s+|my\s+)?(?:screen|cursor|mouse|pointer))?)$", RegexOptions.IgnoreCase)]
    private static partial Regex PickColour();

    [GeneratedRegex(@"^(?:(?:what(?:'s| is)|tell me|pick|grab|read|get)\s+)?(?:the\s+)?(?:colou?r|hex code)(?:\s+(?:is\s+)?(?:under|at|on)\s+(?:my\s+)?(?:cursor|mouse|pointer|this spot)|\s+picker)$|^(?:pick|grab) (?:a|the) colou?r$", RegexOptions.IgnoreCase)]
    private static partial Regex ColorUnder();

    [GeneratedRegex(@"^(?:(?:show me|tell me|check|can you tell me|can you check)\s+)?(?:what(?:'s| is)?\s+(?:the\s+)?(?:app|program|process|thing)s?\s+(?:is\s+|are\s+)?(?:taking|using|eating|hogging)\s+(?:up\s+)?(?:much\s+of\s+|most\s+of\s+|the\s+most\s+|a\s+lot\s+of\s+|all\s+(?:of\s+)?)?(?:my\s+|the\s+)?(?<by>ram|ramp|rap|memory|cpu|processor)|(?:what|that|which app)(?:'s| is)\s+(?:eating|using|hogging|taking)\s+(?:up\s+)?(?:much\s+of\s+|most\s+of\s+|the\s+most\s+|a\s+lot\s+of\s+|all\s+(?:of\s+)?)?(?:my\s+|the\s+)?(?<by>ram|ramp|rap|memory|cpu|processor))[.!?]?$", RegexOptions.IgnoreCase)]
    private static partial Regex TopProcessWords();

    [GeneratedRegex(@"^(?:how(?:'s| is| are)\s+(?:my\s+|the\s+)?(?:pc|computer|laptop|system)(?:\s+doing)?|(?:system|pc|computer) (?:status|health|stats|usage)|(?:check|show|what's) (?:my |the )?(?:pc|computer|system)(?: stats| status| health)?|(?:how much )?(?:cpu|memory|ram) (?:usage|is (?:it|being used))?|how much (?:ram|memory|cpu) (?:am i|is) (?:using|being used|used)(?: right now| now)?|(?:check|show me|show)\s+(?:my |the )?(?:ram|memory|cpu)(?: usage)?|(?:my )?(?:ram|memory) usage)$", RegexOptions.IgnoreCase)]
    private static partial Regex SystemWords();

    /// <summary>Quick launch is read from the raw words so the app names keep their capitals.</summary>
    private static QuickCommand? QuickLaunchCommand(string raw)
    {
        var text = raw.Trim().TrimEnd('.', '!', '?').Trim();
        if (PinApp().Match(text) is { Success: true } pin && pin.Groups["name"].Value.Trim().Length >= 2)
            return new QuickCommand("quick_launch_pin", new JsonObject { ["name"] = pin.Groups["name"].Value.Trim() });
        if (UnpinApp().Match(text) is { Success: true } unpin && unpin.Groups["name"].Value.Trim().Length >= 2)
            return new QuickCommand("quick_launch_unpin", new JsonObject { ["name"] = unpin.Groups["name"].Value.Trim() });
        if (QuickLaunchWords().IsMatch(text)) return new QuickCommand("quick_launch_list", []);
        if (QuickLaunchOpen().Match(text) is { Success: true } open && open.Groups["item"].Value.Trim().Length >= 1)
            return new QuickCommand("quick_launch_open", new JsonObject { ["item"] = open.Groups["item"].Value.Trim() });
        return null;
    }

    [GeneratedRegex(@"^(?:(?:please|jarvis|hey|can you)[\s,]+)*(?:pin|add|put)\s+(?:the\s+|an?\s+)?(?<name>.{2,40}?)\s+(?:to|on|in)\s+(?:my\s+|the\s+)?quick ?launch$", RegexOptions.IgnoreCase)]
    private static partial Regex PinApp();

    [GeneratedRegex(@"^(?:(?:please|jarvis|hey|can you)[\s,]+)*(?:unpin|remove|take)\s+(?:the\s+)?(?<name>.{2,40}?)\s+(?:from|off of|off)\s+(?:my\s+|the\s+)?quick ?launch$", RegexOptions.IgnoreCase)]
    private static partial Regex UnpinApp();

    [GeneratedRegex(@"^(?:what(?:'s| is)?\s+(?:in|on)\s+(?:my\s+|the\s+)?quick ?launch|(?:show|list|read)\s+(?:me\s+)?(?:my\s+|the\s+)?quick ?launch(?:\s+(?:list|pins|apps))?)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuickLaunchWords();

    [GeneratedRegex(@"^(?:launch|open|start)\s+(?:(?:my|the)\s+)?quick ?launch\s+(?:number\s+|item\s+|pin\s+)?(?<item>.{1,40})$|^(?:launch|open|start)\s+(?:number\s+|item\s+)?(?<item>\w+(?: \w+)?)\s+(?:from|in|on)\s+(?:my\s+|the\s+)?quick ?launch$", RegexOptions.IgnoreCase)]
    private static partial Regex QuickLaunchOpen();

    [GeneratedRegex(@"^(?:take a |make a |start a |do a )?(?:screenshot markup|mark ?up (?:my|the) (?:screen|screenshot)|annotate (?:my|the) screen)$", RegexOptions.IgnoreCase)]
    private static partial Regex MarkupWords();

    [GeneratedRegex(@"^(?:(?:please|jarvis|hey|can you)[\s,]+)*(?:draw|sketch|doodle|scribble)\s+(?:on|over)\s+(?:my\s+|the\s+)?screen[.!?]?$", RegexOptions.IgnoreCase)]
    private static partial Regex DrawWords();

    /// <summary>"Draw on the screen" is read from the raw words: the filler trim in Tidy would cut "on the screen" off.</summary>
    private static QuickCommand? DrawCommand(string raw) =>
        DrawWords().IsMatch(raw.Trim()) ? new QuickCommand("draw_on_screen", new JsonObject()) : null;

    [GeneratedRegex(@"^(?:change|new|random|next|switch|rotate)\s+(?:my\s+|the\s+)?(?:desktop\s+)?(?:wallpaper|background)(?:\s+(?:picture|image))?$", RegexOptions.IgnoreCase)]
    private static partial Regex WallpaperWords();

    /// <summary>Unit conversions are read from the raw words ("5 miles in km"); only known units route.</summary>
    private static QuickCommand? ConvertCommand(string raw) =>
        Jarvis.Core.Everyday.Units.TryParse(raw, out var value, out var from, out var to)
            ? new QuickCommand("convert_units", new JsonObject { ["value"] = value, ["from"] = from, ["to"] = to })
            : null;

    [GeneratedRegex(@"^(?:what(?:'s| is)|show|tell me)\s+(?:my\s+|the\s+)?(?:windows\s+)?(?:accent|wallpaper|background) colou?r$", RegexOptions.IgnoreCase)]
    private static partial Regex AccentWords();

    [GeneratedRegex(@"^(?:what(?:'s| is)|show|open|give me)\s+(?:on\s+)?(?:my\s+)?(?:calendar|month)\s+(?:this month|view|for this month)$|^(?:what's on|what is on|what do i have)\s+(?:my\s+calendar\s+)?(?:this month|for the month)$|^(?:calendar|month) view$|^(?:what's|what is) (?:on )?(?:my )?calendar (?:this|for this) month$", RegexOptions.IgnoreCase)]
    private static partial Regex MonthWords();

    [GeneratedRegex(@"^(?:(?:please|jarvis|okay|ok|hey)[\s,]+)*(?:take a note|make a note|add a note|new note|note(?: that| down| this)?|jot (?:this )?down|write (?:this )?down)(?:\s+that)?[\s,:]+(?<text>.{2,400})$", RegexOptions.IgnoreCase)]
    private static partial Regex NoteAdd();

    [GeneratedRegex(@"^(?:(?:please|jarvis|okay|ok|hey|can you)[\s,]+)*(?:add|put)\s+(?<text>.{2,200}?)\s+(?:to|on|onto)\s+(?:my|the)\s+(?<list>[\w' ]{2,30}?)\s+list$", RegexOptions.IgnoreCase)]
    private static partial Regex ListAdd();

    [GeneratedRegex(@"^(?:read|show|tell me|what's in|what is in|what's on|what is on|what are)\s+(?:me\s+)?(?:my|the)\s+(?:(?<list>[\w' ]{2,30}?)\s+list|notes?|latest notes?)$")]
    private static partial Regex NoteRead();

    [GeneratedRegex(@"^(?:open|pull up)\s+(?:my|the)\s+(?:(?<list>[\w' ]{2,30}?)\s+list|notes(?: folder)?|jarvis notes)$")]
    private static partial Regex NoteOpen();

    [GeneratedRegex(@"^(?:start|record|take|begin|make)\s+(?:a\s+|an\s+)?(?:voice\s+)?(?:memo|voice note|audio note|recording of this)$|^(?:start|begin) recording (?:a )?(?:voice )?(?:memo|note)$")]
    private static partial Regex MemoStart();

    [GeneratedRegex(@"^(?:stop|end|finish|save)\s+(?:the\s+|my\s+)?(?:(?<memo>(?:voice\s+)?memo|voice note|memo recording)|recording)$")]
    private static partial Regex MemoStop();

    [GeneratedRegex(@"^(?:keep|leave)\s+(?:my\s+|the\s+)?(?:pc|computer|screen|laptop)\s+(?:awake|on)(?:\s+for\s+(?:(?:the\s+)?next\s+)?(?<n>\d+(?:\.\d+)?)\s*(?<u>minutes?|mins?|hours?|hrs?))?$|^(?:don't|do not) (?:let (?:it|my pc|the pc|my computer) )?(?:go to )?sleep(?: for (?<n>\d+(?:\.\d+)?)\s*(?<u>minutes?|mins?|hours?|hrs?))?$|^(?:turn on |start )?(?:caffeine|coffee)(?: mode)?(?: on)?$")]
    private static partial Regex AwakeOn();

    [GeneratedRegex(@"^(?:let\s+(?:it|my\s+pc|the\s+pc|my\s+computer|the\s+computer|the\s+screen)\s+sleep|stop keeping (?:it|my pc|the pc|my computer|the screen) (?:awake|on)|(?:turn off |stop )?(?:caffeine|coffee)(?: mode)? off|stop (?:caffeine|coffee)(?: mode)?)$")]
    private static partial Regex AwakeOff();

    [GeneratedRegex(@"^(?:(?<start>start|begin)\s+(?:a\s+|the\s+)?stopwatch|(?<lap>lap|split|lap time|mark a lap)|(?<stop>stop|pause)\s+(?:the\s+)?stopwatch|(?<reset>reset|clear)\s+(?:the\s+)?stopwatch|(?<status>how long(?: has it been| on the stopwatch| is the stopwatch at)?|stopwatch time|what's the stopwatch at))$")]
    private static partial Regex StopwatchWords();

    [GeneratedRegex(@"^(?:(?:turn on|switch to|enable|use|go)\s+)?(?:dark mode|dark theme)(?:\s+on)?$|^(?:turn off|disable)\s+(?<off>dark mode|dark theme)$|^(?<off>(?:dark mode off|(?:turn on |switch to |use |go )?light (?:mode|theme)))$")]
    private static partial Regex DarkMode();

    [GeneratedRegex(@"^(?:set\s+|change\s+|put\s+)?(?:the\s+)?(?:screen\s+|monitor\s+)?brightness(?:\s+on\s+(?:monitor\s+)?(?<mon>\d|one|two|three))?\s+(?:to\s+|at\s+)?(?<n>\d{1,3})(?:\s*(?:percent|%))?$|^(?:make\s+(?:it|the screen|my screen)\s+)?(?<up>brighter)$|^(?:turn\s+(?:the\s+)?brightness\s+)(?<up>up)$|^(?:make\s+(?:it|the screen|my screen)\s+)?(?:dimmer|darker)$|^dim (?:the|my) screens?$|^turn\s+(?:the\s+)?brightness\s+down$|^(?<max>max|maximum|full)\s+brightness$")]
    private static partial Regex Brightness();

    [GeneratedRegex(@"^(?:turn|switch)\s+(?:(?<off>off)|on)\s+(?:the\s+|my\s+)?(?:(?<bt>bluetooth)|wi ?fi|wireless)$|^(?:turn|switch)\s+(?:the\s+|my\s+)?(?:(?<bt2>bluetooth)|wi ?fi|wireless)\s+(?:(?<off2>off)|on)$|^(?:(?<bt2>bluetooth)|wi ?fi)\s+(?:(?<off2>off)|on)$")]
    private static partial Regex Radio();

    [GeneratedRegex(@"^(?:switch|change|set|move)\s+(?:the\s+|my\s+)?(?:audio|sound|output|speaker|playback)(?:\s+(?:output|device))?\s+to\s+(?:my\s+|the\s+)?(?<dev>.+)$|^(?:play|use|put)\s+(?:the\s+)?(?:sound|audio)\s+(?:through|on|from|to|out of)\s+(?:my\s+|the\s+)?(?<dev>.+)$|^(?:switch|change)\s+to\s+(?:my\s+|the\s+)?(?<dev>headset|headphones|earbuds|speakers?|monitor speakers?|tv)$|^use\s+(?:my\s+|the\s+)?(?<dev>headset|headphones|earbuds|speakers)$")]
    private static partial Regex AudioOut();

    [GeneratedRegex(@"^(?:switch|change|set)\s+(?:the\s+|my\s+)?(?:mic|microphone|input)(?:\s+(?:input|device))?\s+to\s+(?:my\s+|the\s+)?(?<dev>.+)$|^use\s+(?:my\s+|the\s+)?(?<dev>.+?)\s+(?:mic|microphone)$")]
    private static partial Regex AudioIn();

    [GeneratedRegex(@"^(?:what|which)\s+(?:audio|sound|output)\s+devices\s+(?:do i have|are there)$|^list\s+(?:my\s+)?(?:audio|sound|output)\s+devices$")]
    private static partial Regex AudioList();

    [GeneratedRegex(@"^(?:show|open|what's in|what is in|read)\s+(?:me\s+)?(?:my\s+|the\s+)?clipboard(?:\s+history)?$|^what (?:did|have) i (?:just )?cop(?:y|ied)(?: (?:before|recently|today))?$|^clipboard history$")]
    private static partial Regex ClipShow();

    [GeneratedRegex(@"^(?:clear|empty|wipe|forget)\s+(?:my\s+|the\s+)?clipboard(?:\s+history)?$")]
    private static partial Regex ClipClear();

    [GeneratedRegex(@"^(?:paste|type)\s+(?:in\s+|here\s+)?(?:what i copied|the thing i copied|my (?:last|previous) copy|what i had copied)(?<before>\s+(?:before(?:\s+that)?|earlier|previously))?(?:\s+here)?$")]
    private static partial Regex ClipPaste();

    [GeneratedRegex(@"^(?:copy|put)\s+(?:the\s+)?(?<which>first|second|third|fourth|fifth|previous|one before|\d{1,2})(?:\s+(?:one|thing|item|copy))?\s+(?:back|again)(?:\s+on the clipboard)?$|^(?:copy|put)\s+(?<which>.+?)\s+back on (?:the|my) clipboard$")]
    private static partial Regex ClipBack();

    [GeneratedRegex(@"^(?:copy|grab|extract|get|take)\s+(?:the\s+)?(?:text|words)\s+(?:from|on|off|in|of)\s+(?:the\s+|my\s+|this\s+|that\s+|an?\s+)?(?:screen|area|part of the screen|region|picture|image|photo|video|window|it|this|that)$|^(?:copy|grab) text from screen$|^text extractor$")]
    private static partial Regex ScreenText();
}
