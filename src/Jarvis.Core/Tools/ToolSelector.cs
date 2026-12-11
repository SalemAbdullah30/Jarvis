using System.Text.RegularExpressions;

namespace Jarvis.Core.Tools;

/// <summary>
/// Picks the tools the model sees for one request. Sixty-odd tool descriptions don't fit well in a
/// small local model's context (it starts answering "I'll do it" without calling anything), so each
/// request gets the everyday window and app tools, the groups its words point to, and whatever was
/// used in the last turns (so "minimize it" still has its tool).
/// </summary>
public static partial class ToolSelector
{
    private static readonly string[] Always = ["focus_window", "window_action", "resize_window", "move_window", "open_app", "launch_game", "type_in_page", "press_keys", "focus_monitor", "remember", "undo", "swap_windows", "dictation_start", "summarize_page"];

    private static readonly (Regex Trigger, string[] Tools)[] Groups =
    [
        (G(@"\b(tabs?|brave|browser|youtube|video|videos|page|scroll|click|link|result|search|google|website|site|go to)\b"),
            ["brave_tabs", "brave_switch_tab", "brave_close_tab", "brave_new_tab", "brave_go", "brave_reload", "brave_tab_to_new_window", "page_click", "page_items", "page_scroll", "youtube", "open_website"]),
        (G(@"\b(volume|louder|quieter|loud|quiet|mute|unmute|sound|pause|play|resume|skip|next|previous|song|music|spotify|track|video|youtube)\b"),
            ["volume", "media", "youtube", "now_playing"]),
        // "Play the video JARVIS say": a video or song on the PC, opened in its player (not a website)
        (G(@"\b(play|watch|video|movie|clip|song|audio|recording|mp4|mkv|mp3|desktop)\b"),
            ["play_file", "now_playing"]),
        (G(@"\b(ram|memory|cpu|gpu|slow|lag|temperature|hot|process|processes|kill|force|disk|space|storage|drive|drives|internet|wi-?fi|network|online|ping|installed|programs|admin|terminal|eating|using)\b"),
            ["system_status", "top_processes", "kill_process", "disk_space", "biggest_folders", "biggest_files", "folder_size", "installed_apps", "network_status", "open_admin_terminal"]),
        // Tidying the desktop and making folders: these come first, so "tidy up" never ends at undo or focus_monitor.
        (G(@"\b(tidy|tidi|tadi|tidey|organi[sz]e|organi[sz]ing|clean ?up|messy|mess|sort (out|my|the)|new folder|make (a )?folder|create (a )?folder|(re)?arrang\w*|line (them |it |everything |the icons )?up|straighten\w*|neat\w*|beautiful|look(s)? (nice|beautiful|good|clean|tidy)|(put|move) (every|all|any|each|them|it|those|these)\w*|(every|any|all) (the )?files?|(that|which) (is|are)(n'?t| not)|not (a |an )?(desktop )?(apps?|games?)|(in|into|inside) (that|the|a|this) .{1,30}folder)\b"),
            ["tidy_desktop", "arrange_desktop", "gather_desktop", "undo_tidy", "new_folder", "desktop_items", "rename_file", "recycle_file", "move_file"]),
        (G(@"\b(files?|folders?|pdf|docs?|document|downloads|desktop|documents|pictures|find|rename|delete|recycle|move .* to .*folder|read|explorer|newest|oldest|path)\b"),
            ["search_files", "open_file", "read_file", "move_file", "rename_file", "recycle_file", "open_folder", "new_folder", "desktop_items", "explorer_tabs", "explorer_switch_tab", "explorer_close_tab", "explorer_new_tab", "biggest_files", "folder_size"]),
        (G(@"\b(timers?|remind|reminder|alarm|minutes?|hours?|seconds?|at \d|o'clock|pm|am|tonight|tomorrow)\b"),
            ["set_timer", "list_timers", "cancel_timer", "reminder_at"]),
        (G(@"\b(show me|how (do|to|can)|screen|see|look|answer|question|quiz|homework|solve|options?|read this|read (it|that|the|what)|says?|written|text|what does|error|button|press|do it|click it|for me|clipboard|copied|point|where is|where's|highlight|click|guide|step|box|boxes|checkbox|checked|unchecked|ticked|bullet|bullets)\b"),
            ["point_at", "list_boxes", "click_control", "guide", "show_me", "screen_controls", "do_it", "look_at_screen", "answer_on_screen", "fill_answers_on_screen", "drag_answers_on_screen", "read_screen", "point_on_screen", "stop_guide", "read_clipboard"]),
        (G(@"\b(brief|briefing|morning|calendar|schedule|meetings?|events?|e-?mails?|mail|inbox|gmail|google|weather|today|tomorrow)\b"),
            ["briefing", "calendar", "unread_mail", "google_connect", "google_disconnect"]),
        (G(@"\b(every (day|weekday|weekend|morning|night|evening)|daily|watch|watching|warn me|alert me|tell me (if|when)|routines?|keep an eye)\b"),
            ["daily_reminder", "watch", "routines", "remove_routine"]),
        (G(@"\b(i meant|meant|didn'?t mean|not what i|i said|i wanted|wrong|should have|that's not|forget)\b"),
            ["learn_lesson", "forget_lesson"]),
        (G(@"\b(learn|learned|learnt|suggestions?|noticed|check yourself|health|diagnos\w*|doctor|are you (ok|okay|working)|broken)\b"),
            ["doctor", "learning_review", "learning_accept", "learning_reject", "learning_forget", "learn_word"]),
        (G(@"\b(preset|layout|side by side|next to each other|split|work mode|setup|set up)\b"),
            ["start_preset", "save_preset", "list_presets", "side_by_side"]),
        (G(@"\b(projects?|code|repo|git|tests?|commits?|changes|build)\b"),
            ["list_projects", "project_changes", "run_project_tests"]),
        // Coding: writing code for him, and fixing himself (his logs, then himself, Claude Code or Codex)
        (G(@"\b(code|coding|script|program|function|class|write me|yourself|your (own )?(errors?|bugs?|logs?|code|mistakes?)|wrong with you|bugs?|claude|codex|apply (it|the fix)|the fix)\b"),
            ["write_code", "check_myself", "fix_myself", "apply_fix", "open_in_vscode"]),
        (G(@"\b(vs ?code|visual studio|directory|directly|folder|project)\b"),
            ["open_in_vscode", "open_terminal"]),
        (G(@"\b(power ?shell|pwsh|terminal|command prompt|cmd|command line)\b"),
            ["open_terminal"]),
        (G(@"\b(focused|focus on|in front|using right now|what app)\b"),
            ["front_window"]),
        (G(@"\b(remember|forget|recall|you know|my \w+ (is|are)|what do you know)\b"),
            ["remember", "recall", "forget", "recall_conversation"]),
        (G(@"\b(notes?|note that|jot|write (this |that )?down|lists?|memos?|voice notes?|recording)\b"),
            ["note_add", "note_read", "note_open", "note_delete", "voice_memo"]),
        (G(@"\b(clipboard|copied|copy|paste|pasted)\b"),
            ["clipboard_history", "clipboard_copy", "clipboard_clear", "copy_screen_text", "read_clipboard"]),
        (G(@"\b(awake|sleep|caffeine|coffee|stopwatch|lap|dark mode|light mode|dark theme|brightness|brighter|dimmer|wi-?fi|bluetooth|headset|headphones|speakers?|audio (output|device)|sound output|microphone|mic)\b"),
            ["keep_awake", "stopwatch", "quick_setting", "audio_device", "volume"]),
        (G(@"\b(text (from|on|off|in) (the )?(screen|image|picture|video)|extract text|grab (the )?text)\b"),
            ["copy_screen_text", "read_screen"]),
        (G(@"\b((what|when) did (we|i|you)|did (i|you|we) (say|ask|tell|mention)|you (said|told me|mentioned|recommended|suggested)|i (told|asked) you|last time|earlier|yesterday|conversations?|we (talked|spoke|discussed|chatted)|our (chat|talk)s?)\b"),
            ["recall_conversation", "forget_conversations", "recall"]),
        (G(@"\b(mcp|plug-?ins?|plugged in|tool servers?|connectors?|integrations?)\b"),
            ["mcp_status"]),
        (G(@"\b(mode|detail|detailed|brief|quiet|mute yourself|talk again|hud|dashboard|settings)\b"),
            ["answer_mode", "open_hud"]),
        (G(@"\b(windows?|apps?|open|close|minimi[sz]e|maximi[sz]e|restore|focus|monitor|screen|move|put|bring|switch to|what's open|running)\b"),
            ["list_windows", "side_by_side", "open_folder", "open_website"]),
        (G(@"\b(screenshot|screen shot|snip|snapshot|capture|paste|clipboard|copied|image|picture)\b"),
            ["screenshot", "paste_screenshot", "read_clipboard"]),
        (G(@"\b(song|songs|music|playing|listening|lyrics|track|album|artist|shelf|notch|island|these files|these)\b"),
            ["now_playing", "lyrics", "shelf", "notch_page", "media", "volume", "move_file", "open_file", "paste_screenshot"]),
        // The small bubble: "where are you?", "go undercover", "make yourself bigger"
        (G(@"\b(island|notch|bubble|mini hud|where are you|where did you go|undercover|hide yourself|show yourself|make yourself (bigger|smaller)|yourself|you're covering|you are covering|in my way|still covering|stay put|corner|right side|left side|top side)\b"),
            ["island_locate", "island_undercover", "island_size", "island_style", "island_move", "island_place"]),
        (G(@"\b(game|games|play|launch|steam|epic)\b"),
            ["launch_game", "open_app", "steam", "point_at", "search_in_app", "move_games"]),
        (G(@"\b((file|folder)s? (called|named)|this (file|folder)|that (file|folder)|show me)\b"),
            ["move_games", "gather_desktop", "new_folder", "point_at", "desktop_items"]),
        (G(@"\b(to|onto|into|on|back to) (the |my )?desk(top)?\b"),
            ["move_games", "desktop_items", "arrange_desktop", "move_file"]),
        (G(@"\b(vs ?code|visual studio|code|editor|new file|files?|line|project|workspace|main\.\w+|\w+\.(py|js|ts|cs|json|md|txt|html|css))\b"),
            ["vscode", "list_projects", "open_file", "brave_close_tab", "brave_switch_tab"]),
        (G(@"\b(steam|library|store page|downloads|friends)\b"),
            ["steam", "point_at", "search_in_app", "launch_game"]),
        // "open Dr. Lee profile", "the first account": a profile tile in the app in front (Steam's "Who's playing?"), not a website
        (G(@"\b(profiles?|accounts?|users?|log ?in(to)?|sign in)\b"),
            ["click_control", "point_at"]),
        (G(@"\b(settings?|bluetooth|wi-?fi|display|resolution|night light|dark mode|light mode|wallpaper|background|notifications|default apps?|startup apps?|windows update|sound settings|microphone settings)\b"),
            ["windows_settings", "open_hud"]),
        // "in VS Code, …", "in Steam, …", "the search bar", "that button": the app's own controls, whatever the app
        (G(@"\b(in|inside|on) (the )?(steam|discord|vs ?code|visual studio|terminal|explorer|spotify|obs|notepad|settings|claude|this app|the app)\b|\b(search bar|search box|menu|button|tab|delete that|clear it|erase)\b"),
            ["click_control", "point_at", "search_in_app", "clear_text", "page_scroll", "brave_close_tab", "brave_switch_tab"]),
    ];

    /// <summary>Tools to offer for this request. recent: tools used in the last turns. available: all registered names.</summary>
    public static IReadOnlySet<string> For(string request, IEnumerable<string> recent, IEnumerable<string> available, int max = 30,
        IEnumerable<(Regex Trigger, string[] Tools)>? extra = null)
    {
        var have = available.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chosen = new List<string>();
        void Add(string name)
        {
            if (have.Contains(name) && !chosen.Contains(name, StringComparer.OrdinalIgnoreCase)) chosen.Add(name);
        }
        foreach (var t in Always) Add(t);
        foreach (var t in recent) Add(t);
        var text = request.ToLowerInvariant();
        var matched = Groups.Where(g => g.Trigger.IsMatch(text)).ToList();
        // Plugged-in tools (MCP servers) come first when his words point at them: they're the reason he asked.
        var plugged = (extra ?? []).Where(g => g.Trigger.IsMatch(text)).SelectMany(g => g.Tools).ToList();
        if (plugged.Count > 0)
        {
            chosen.InsertRange(Math.Min(chosen.Count, 6), plugged.Where(have.Contains).Distinct(StringComparer.OrdinalIgnoreCase).Take(12)
                .Where(p => !chosen.Contains(p, StringComparer.OrdinalIgnoreCase)));
        }
        if (matched.Count == 0 && plugged.Count == 0) matched = [Groups[0], Groups[1], Groups[2]]; // nothing obvious: the everyday groups
        foreach (var (_, tools) in matched)
            foreach (var t in tools)
                Add(t);
        return chosen.Take(max).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A trigger for plugged-in tools: the server's name, the words in its tool names, and the owner's own words for it.</summary>
    public static Regex Trigger(IEnumerable<string> words, string? extraPattern)
    {
        var parts = words.Where(w => w.Length >= 3).Distinct().Select(Regex.Escape).ToList();
        var pattern = parts.Count == 0 ? "" : @"\b(" + string.Join("|", parts) + @")s?\b";
        if (!string.IsNullOrWhiteSpace(extraPattern)) pattern = pattern.Length == 0 ? $"(?:{extraPattern})" : $"{pattern}|(?:{extraPattern})";
        return pattern.Length == 0 ? new Regex("(?!)") : new Regex(pattern, RegexOptions.IgnoreCase);
    }

    private static Regex G(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
}
