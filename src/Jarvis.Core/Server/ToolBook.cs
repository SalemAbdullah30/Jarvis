using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

public enum ToolPermission
{
    /// <summary>Done when he asks, and by the planner.</summary>
    Free,
    /// <summary>He is asked "Shall I …?" first, every time.</summary>
    Confirm,
    /// <summary>Only in his own words, never from the planner.</summary>
    OnlyHis,
}

/// <param name="What">What goes in "what"; empty: nothing.</param>
/// <param name="Where">What goes in "where"; empty: nothing.</param>
/// <param name="Checked">How it's known to have happened.</param>
/// <param name="Words">The order as the rules know it, with {what} and {where}: a planned step takes the same way, with the same questions and checks, as his own words.</param>
public sealed record Tool(string Name, string Area, string Does, string What, string Where, ToolPermission Permission, string Checked, string Words);

/// <summary>What one step came to: for the app and the log.</summary>
/// <param name="Status">done, failed, asked (waits for his answer) or left (not started).</param>
public sealed record StepDone(string Asked, string Status, string Say);

/// <summary>
/// Everything he can do on the computer, in one list: for the app, and for the planner, which may only pick from it. The planner is a small
/// model, so its answer is a fixed form, "what" and "where" must be words he said, and every step must be an order the rules know.
/// </summary>
public static partial class ToolBook
{
    private const string Window = "the window is looked for afterwards", Page = "the browser's window is read afterwards", Disk = "looked up on the disk afterwards", Tv = "the picture window is in front on the TV";

    public static readonly IReadOnlyList<Tool> All =
    [
        new("open_app", "apps", "open or show a program", "the program", "", ToolPermission.Free, Window, "open {what}"),
        new("close_app", "apps", "close a program", "the program", "", ToolPermission.Free, Window, "close {what}"),
        new("minimize", "windows", "hide a window", "the program", "", ToolPermission.Free, Window, "minimize {what}"),
        new("maximize", "windows", "make a window fill the screen", "the program", "", ToolPermission.Free, Window, "maximize {what}"),
        new("place_window", "windows", "put a window at a side", "the program", "left, right, top or bottom", ToolPermission.Free, Window, "put {what} on the {where}"),
        new("side_by_side", "windows", "put the last two windows next to each other", "", "", ToolPermission.Free, Window, "put both windows side by side"),
        new("open_folder", "files", "open a folder", "the folder", "", ToolPermission.Free, Window, "open the folder called {what}"),
        new("find_file", "files", "find a file", "its name", "", ToolPermission.Free, Disk, "find the file {what}"),
        new("create_folder", "files", "make a new folder", "its name", "", ToolPermission.Free, Disk, "create a folder named {what}"),
        new("move_file", "files", "move a file into a folder", "the file", "the folder", ToolPermission.Free, Disk, "move the file {what} to {where}"),
        new("copy_file", "files", "copy a file into a folder", "the file", "the folder", ToolPermission.Free, Disk, "copy the file {what} to {where}"),
        new("rename_file", "files", "give a file another name", "the file", "its new name", ToolPermission.OnlyHis, Disk, "rename the file {what} to {where}"),
        new("trash_file", "files", "put a file in the trash; it can be restored", "the file", "", ToolPermission.Confirm, Disk, "delete the file {what}"),
        new("open_site", "browser", "open a website", "the site", "", ToolPermission.Free, Page, "go to {what}"),
        new("search_web", "browser", "search the web", "the words", "", ToolPermission.Free, Page, "search the web for {what}"),
        new("search_youtube", "browser", "search YouTube", "the words", "", ToolPermission.Free, Page, "search youtube for {what}"),
        new("new_tab", "browser", "open a new tab", "", "", ToolPermission.Free, Page, "open a new tab"),
        new("switch_tab", "browser", "go to an open tab", "its name", "", ToolPermission.Free, Page, "switch to the {what} tab"),
        new("close_tab", "browser", "close the tab he's on", "", "", ToolPermission.Free, Page, "close this tab"),
        new("play_first", "browser", "play the first video on the page", "", "", ToolPermission.Free, Page, "play the first video"),
        new("click", "browser", "click something by its name", "its name", "", ToolPermission.OnlyHis, "the window is read before and after", "click {what}"),
        new("pause", "media", "pause what's playing", "", "", ToolPermission.Free, "the player says so", "pause"),
        new("play", "media", "go on playing", "", "", ToolPermission.Free, "the player says so", "play"),
        new("volume", "sound", "louder or quieter", "", "up or down", ToolPermission.Free, "the volume is read afterwards", "volume {where}"),
        new("sound_output", "sound", "choose where the sound comes out", "the TV, the speakers …", "", ToolPermission.OnlyHis, "the output in use is read afterwards", "switch the sound to {what}"),
        new("show_camera", "pictures", "show one still photo of him, his desk or both on the TV", "", "me, desk or both", ToolPermission.Free, Tv, "take a photo of {where} and show it to me on the tv"),
        new("camera_video", "pictures", "show moving live video from a camera in the app until he closes it", "", "myself or desk", ToolPermission.Free, "the camera gives pictures before he says so", "show me {where} live"),
        new("show_screen", "pictures", "a picture of the computer's screen, for the app", "", "", ToolPermission.OnlyHis, "the app fetches it", "send my screen to my phone"),
        new("live_vision", "pictures", "keep looking through a camera, for ten minutes at most", "", "me or desk", ToolPermission.OnlyHis, "new pictures keep coming", "keep looking at {where}"),
        new("settings", "computer", "open a settings page", "the page", "", ToolPermission.Free, Window, "open the {what} settings"),
        new("tv_input", "tv", "switch the TV to a computer, which his orders are for from then on", "", "server 1 or server 2", ToolPermission.OnlyHis, "the TV reports that its inputs opened; which one, he's asked", "switch the tv to {where}"),
        new("tv_power", "tv", "turn the TV on or off", "", "on or off", ToolPermission.OnlyHis, "the TV reports it", "turn {where} the tv"),
        new("tv_volume", "tv", "the TV's own volume", "", "up or down", ToolPermission.OnlyHis, "the TV reports it", "tv volume {where}"),
        new("tv_app", "tv", "open an app on the TV", "youtube, netflix, prime video …", "", ToolPermission.OnlyHis, "the TV reports the app in front", "open {what} on the tv"),
        new("tv_key", "tv", "press a button of the TV's remote", "home, back, up, down, left, right or ok", "", ToolPermission.OnlyHis, "home is reported by the TV, the others aren't", "press {what} on the tv"),
        new("lock", "computer", "lock the screen", "", "", ToolPermission.OnlyHis, "the lock is asked afterwards", "lock the screen"),
    ];

    public static IReadOnlyList<Tool> Planned { get; } = [.. All.Where(t => t.Permission == ToolPermission.Free)];

    /// <summary>Whether the planner is worth asking: he wants something done, and it's about files, the browser, pictures or the computer.</summary>
    public static bool Fits(string request) => request.Length is > 8 and < 300 && !Chat.TalkKind.IsQuestion(request) && Touches().IsMatch(request) && Wants().IsMatch(request.Trim());

    /// <summary>The parts of a sentence that each want something: the model plans them one at a time, or it drops the second.</summary>
    public static IReadOnlyList<string> Parts(string request, Func<string, bool> known) => Assistant.RoutineBook.Steps(request, s => known(s) || Fits(s));

    public static string System() =>
        "You turn one spoken request into steps for a computer, in the order he wants them. Use only these tools:\n" +
        string.Join("\n", Planned.Select(t => $"{t.Name}: {t.Does}{(t.What.Length > 0 ? $"; what: {t.What}" : "")}{(t.Where.Length > 0 ? $"; where: {t.Where}" : "")}")) +
        "\nnot_an_order: talk, a question, or something no tool does.\nwhat and where are his own words, or empty. Only the steps he asks for. Examples.\n" +
        "\"I feel like hearing some jazz on youtube\": search_youtube what=jazz.\n\"get wikipedia up and stick it on the right\": open_site what=wikipedia, place_window what=browser where=right.\n" +
        "\"I need somewhere to keep my recipes, a folder\": create_folder what=recipes.\n\"websites are so slow these days\": not_an_order.";

    public static JsonObject Schema()
    {
        JsonObject Text() => new() { ["type"] = "string", ["maxLength"] = 60 };
        return new()
        {
            ["type"] = "object", ["required"] = new JsonArray("steps"),
            ["properties"] = new JsonObject
            {
                ["steps"] = new JsonObject
                {
                    ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 5,
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object", ["required"] = new JsonArray("tool", "what", "where"),
                        ["properties"] = new JsonObject { ["tool"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Planned.Select(t => (JsonNode)t.Name), "not_an_order"]) }, ["what"] = Text(), ["where"] = Text() },
                    },
                },
            },
        };
    }

    /// <summary>The model's answer as orders in the rules' own words; null when any of it isn't a tool, isn't what he said, or isn't an order they know.</summary>
    public static IReadOnlyList<string>? Orders(string? answer, string request, Func<string, bool> known)
    {
        if (answer is null) return null;
        try
        {
            if (JsonNode.Parse(answer)?["steps"] is not JsonArray { Count: > 0 } plan || plan.Count > (DesktopDialog.Compound(request) ? 5 : 2)) return null; // more than he asked for: it's running on
            var orders = new List<string>();
            foreach (var s in plan)
            {
                if (Planned.FirstOrDefault(t => t.Name == s?["tool"]?.ToString()) is not { } tool) return null;
                var (what, where) = (Tidy(s?["what"]?.ToString()), Tidy(s?["where"]?.ToString()));
                if (tool.Area == "files") (what, where) = (Kindless(what), Kindless(where)); // "budget file" is called budget
                if (tool.What.Length > 0 && !(Said(what, request) || what == "browser" && tool.Area is "apps" or "windows")) return null;
                if (tool.Where.Length > 0 && !(tool.Name is "move_file" or "copy_file" ? Said(where, request) : tool.Where.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Contains(where) && where != "or")) return null;
                var order = tool.Words.Replace("{what}", what).Replace("{where}", tool.Area == "pictures" && where == "desk" ? "my desk" : tool.Area == "pictures" && where == "both" ? "both cameras" : where);
                if (!known(order)) return null;
                if (orders.Count == 0 || orders[^1] != order) orders.Add(order);
            }
            return orders;
        }
        catch (JsonException) { return null; }
    }

    private static string Kindless(string name) => Regex.Replace(name, @"^(?:the|my)\s+|\s+(?:file|folder|document)$", "");
    private static string Tidy(string? words) => Regex.Replace(Regex.Replace(words ?? "", @"[^\p{L}\p{N} .'&+-]", " "), @"\s+", " ").Trim().ToLowerInvariant();

    /// <summary>Every word of it is one he said ("recipes" for "recipe" passes): the small model makes things up.</summary>
    private static bool Said(string words, string request)
    {
        var his = Tidy(request).Split(' ');
        return words.Length > 0 && words.Split(' ').All(w => his.Any(h => h == w || w.Length >= 4 && h.Length >= 4 && (h.StartsWith(w[..^1], StringComparison.Ordinal) || w.StartsWith(h[..^1], StringComparison.Ordinal))));
    }

    /// <summary>"Close it" after something that failed would close whatever came before.</summary>
    public static bool Points(string step) => Pointing().IsMatch(step);

    /// <summary>
    /// It opens like something he wants done. Measured on 27 Dec: qwen3:1.7b plans requests well, but makes steps out of remarks too ("I took a lovely photo last week" → takes one),
    /// so this is a rule's to decide.
    /// </summary>
    [GeneratedRegex(@"^(?:(?:hey|ok|okay|so|well|now|then|and|please|jarvis|alright)[\s,]+)*(?:(?:can|could|would|will) you\b|let me (?:see|have|hear|watch|read)\b|let's (?!say)|i(?:'d| would) (?:like|love) (?:to|you|a|some)\b|i (?:want|need) |i feel like \w+ing\b|i'm in the mood for |i wanna |give me |get (?!over|well|lost)|bring |pull |stick |throw |put |make |have a look |look |dig |grab |fetch |show |open |close |play |find |search |go |take |move |copy |start |set |switch |pop |chuck |fire up |load |check out |head )", RegexOptions.IgnoreCase)]
    private static partial Regex Wants();
    [GeneratedRegex(@"\b(?:it|that|them|both|those|these|there)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Pointing();
    [GeneratedRegex(@"\b(?:files?|folders?|documents?|downloads?|desktop|web|website|sites?|pages?|tabs?|browser|firefox|brave|youtube|google|wikipedia|gmail|videos?|search|look up|camera|photo|picture|screen|tv|settings|wifi|bluetooth|windows?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Touches();
}
