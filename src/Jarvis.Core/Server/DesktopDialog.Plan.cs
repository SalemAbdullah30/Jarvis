using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jarvis.Core.Server;

/// <summary>
/// Orders the rules don't know, one or several in a sentence: the model writes them as steps in a fixed form (an action from a list, an
/// app that's really here, a place), and they are carried out and checked like his own. It never writes free text, commands or addresses.
/// </summary>
public sealed partial class DesktopDialog
{
    private static readonly Dictionary<string, DesktopKind> PlanActions = new()
    {
        ["open"] = DesktopKind.Open, ["show"] = DesktopKind.SwitchTo, ["close"] = DesktopKind.Close, ["minimize"] = DesktopKind.Minimize, ["maximize"] = DesktopKind.Maximize, ["fullscreen"] = DesktopKind.Fullscreen,
        ["normal_size"] = DesktopKind.Restore, ["place"] = DesktopKind.Place, ["volume_up"] = DesktopKind.VolumeUp, ["volume_down"] = DesktopKind.VolumeDown, ["mute"] = DesktopKind.Mute, ["play"] = DesktopKind.Play, ["pause"] = DesktopKind.Pause,
    };
    private static readonly string[] PlanPlaces = ["none", "left", "right", "top", "bottom", "top left", "top right", "bottom left", "bottom right", "middle", "smaller", "bigger"];

    /// <summary>More than one thing in the sentence: that needs steps, where <see cref="InterpretAsync"/> would do the first and drop the rest.</summary>
    public static bool Compound(string request) => System.Text.RegularExpressions.Regex.IsMatch(request, @"\b(?:and|then)\b|,|\sو", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public async Task<DialogReply?> PlanAsync(string request, DateTime now, CancellationToken ct)
    {
        if (interpret is null || request.Length > 300 || await desktop.StateAsync(ct).ConfigureAwait(false) is not { } desk) return null;
        // Only apps he named somehow: a small model otherwise picks one because it's in the list.
        var words = ArabicOrders.IsArabic(request) ? request : Plain(request);
        var apps = desk.Windows.Select(w => new DesktopApp(w.AppId, w.App)).Concat(desk.Apps).DistinctBy(a => a.Name).Where(a => Mentioned(a, words)).Take(6).Select(a => a.Name).ToList();
        var past = memory.Subjects(now, ContextResolver.Recent);
        // An app named in a remark ("the calculator is a great app") isn't an order; without a name there must at least be something to do.
        var asked = Jarvis.Core.Chat.TalkKind.AsksToDo(request) || ArabicOrders.IsArabic(request);
        if (apps.Count == 0 && (past.Count == 0 || !asked) || Remark().IsMatch(words)) return null;
        JsonObject Choice(IEnumerable<string> of) => new() { ["type"] = "string", ["enum"] = new JsonArray(of.Select(x => (JsonNode)x).ToArray()) };
        var step = new JsonObject
        {
            ["type"] = "object", ["required"] = new JsonArray("action", "app", "place"),
            ["properties"] = new JsonObject { ["action"] = Choice([.. PlanActions.Keys, "side_by_side", "undo", "not_an_order"]), ["app"] = Choice([.. apps, "it", "both", "none"]), ["place"] = Choice(PlanPlaces) },
        };
        var schema = new JsonObject { ["type"] = "object", ["required"] = new JsonArray("steps"), ["properties"] = new JsonObject { ["steps"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 5, ["items"] = step } } };
        var system = "You turn one spoken request, in English or Arabic, into steps for a computer's windows, in the order he wants them. place: put an app at a place, or make it smaller or bigger. " +
            "show: bring to the front. side_by_side: two windows next to each other (app: both). \"it\" is the app of the step before. Use not_an_order for talk, questions and anything these actions can't do. " +
            "Only the steps he asks for. Examples. \"chuck firefox on the right and give me files up top\": place Firefox right, place Files top. \"get notes out of my way\": minimize Notes. " +
            "\"I want mail to fill the screen\": maximize Mail. \"I love this browser\": not_an_order. " +
            $" {desk.Describe()}{(past.Count > 0 ? $" Last used: {past[0].App}." : "")}";
        var steps = new List<ContextOrder>();
        try
        {
            if (await interpret(system, request, schema, ct).ConfigureAwait(false) is not { } answer || JsonNode.Parse(answer)?["steps"] is not JsonArray { Count: > 0 and <= 5 } plan) return null;
            foreach (var s in plan)
            {
                var (action, app, place) = (s?["action"]?.ToString() ?? "", s?["app"]?.ToString() ?? "none", s?["place"]?.ToString() ?? "none");
                if (action == "undo") { steps.Add(new(OrderVerb.Undo, default, new(RefKind.None))); continue; }
                if (action == "side_by_side") { steps.Add(new(OrderVerb.Act, DesktopKind.Arrange, apps.Count == 2 ? new(RefKind.Several, string.Join('|', apps)) : new(RefKind.Both), "columns")); continue; }
                if (!PlanActions.TryGetValue(action, out var kind)) return null; // "not_an_order" anywhere: he's talking
                if (!ContextOrders.TakesWindow(kind)) { steps.Add(new(OrderVerb.Act, kind, new(RefKind.None))); continue; }
                TargetRef? target = app switch { "it" => new(RefKind.It), "both" => new(RefKind.Both), _ => apps.Contains(app) ? new(RefKind.Named, app) : null };
                if (target is null || kind == DesktopKind.Place && place == "none") return null;
                if (steps.Count > 0 && steps[^1].Kind == kind && steps[^1].Target == target && kind != DesktopKind.Place) continue; // said twice
                steps.Add(new(OrderVerb.Act, kind, target, kind == DesktopKind.Place ? place is "smaller" or "bigger" ? "~" + place : place : ""));
            }
        }
        catch (JsonException)
        {
            return null;
        }
        var said = new List<string>();
        foreach (var order in steps)
        {
            // Closing on the model's word alone could lose work: that step is asked, and nothing after it is done.
            if (order.Kind == DesktopKind.Close && order.Verb == OrderVerb.Act)
            {
                var found = ContextResolver.Resolve(order, await desktop.StateAsync(ct).ConfigureAwait(false) ?? desk, memory, now);
                if (found.Subjects.Count == 0) return said.Count == 0 ? null : new(string.Join(" ", said), false);
                _pending = (order, request, found.Subjects, true, now + AnswerWithin);
                said.Add($"Shall I close {List(found.Subjects.Select(s => s.App).ToList())}?");
                return new(string.Join(" ", said), true);
            }
            // "Let Firefox fill the screen", and it isn't open: he wants it open.
            if (order is { Kind: DesktopKind.Maximize or DesktopKind.Fullscreen, Target.Kind: RefKind.Named } && await desktop.StateAsync(ct).ConfigureAwait(false) is { } here && here.Named(order.Target.Name) is null
                && await OneAsync(order with { Kind = DesktopKind.Open }, request, now.AddMilliseconds(said.Count * 50 + 1), ct).ConfigureAwait(false) is { Ok: false } shut) return new(string.Join(" ", said.Append(shut.Say)), false);
            if (await OneAsync(order, request, now.AddMilliseconds(said.Count * 50 + 2), ct).ConfigureAwait(false) is not { } reply) return said.Count == 0 ? null : new(string.Join(" ", said) + " I didn't follow the rest.", false);
            said.Add(reply.Say);
            if (!reply.Ok || _pending is not null) return new(string.Join(" ", said), reply.Ok);
        }
        return said.Count == 0 ? null : new(string.Join(" ", said), true);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:(?:the|my|this|that)\s+)?[\w' ]+?\s+(?:is|are|was|were|has|had|looks?|seems?|keeps?|crashed|works?)\b|^(?:i (?:love|like|hate|think|was|am|have|had)|i'm|you|he|she|they|we|it's|that's|what|why|how|who|when|thanks|thank)\b")]
    private static partial System.Text.RegularExpressions.Regex Remark();

    /// <summary>Whether his words name this app at all: its name, a good part of it, or what it is ("the browser").</summary>
    private static bool Mentioned(DesktopApp app, string request)
    {
        var words = request.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var n = 1; n <= 3; n++)
            for (var i = 0; i + n <= words.Length; i++)
            {
                var some = string.Join(' ', words.Skip(i).Take(n));
                if (n == 1 && ArabicOrders.IsArabic(some)) some = ArabicOrders.App(some) ?? some;
                if (some.Length >= 4 && AppMatcher.Best(some, [app]) is not null) return true;
            }
        return false;
    }
}
