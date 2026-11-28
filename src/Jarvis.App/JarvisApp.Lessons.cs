using System.Text.Json.Nodes;
using Jarvis.Core.Learning;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Lessons from correction. When the owner says JARVIS got it wrong, JARVIS does what he meant first (with a real tool),
/// and only then saves the lesson: what he said, what he meant, one line for next time, and the tool that worked.
/// The lessons are read back before each answer, so the same mistake is not made twice.
/// </summary>
internal sealed partial class JarvisApp
{
    private Lessons? _lessons;
    private readonly Lock _turnLock = new();
    private readonly List<(string Tool, JsonObject Args)> _turnDone = [];

    private void RegisterLessonTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("learn_lesson",
            "Salem corrects you (\"I didn't mean that\", \"I meant...\", \"that's not what I said\", \"you should have...\"). " +
            "First do what he meant, with the right tool. Then call this with what he said (heard), what he meant (meant), " +
            "and one short line to remember next time (note). Only after a tool worked this turn. Never for a plain chat reply.",
            [new ToolParam("heard", "string", "What Salem said, as JARVIS heard it."),
             new ToolParam("meant", "string", "What he meant."),
             new ToolParam("note", "string", "One line for next time, e.g. \"'file' means a folder; 'this folder' means the one in front.\"")],
            Risk.Change,
            (a, _) => Task.FromResult(LearnLesson(a)), QuickAction: false));

        r.Add(new ToolSpec("forget_lesson",
            "Salem asks you to forget a lesson he taught you (\"forget that lesson\", \"forget what I said about X\"). Only when he asks.",
            [new ToolParam("heard", "string", "The words the lesson was about.")], Risk.Change,
            (a, _) => Task.FromResult(ForgetLesson(a.Text("heard") ?? "")), QuickAction: true));
    }

    private ToolResult LearnLesson(ToolArgs a)
    {
        var heard = (a.Text("heard") ?? "").Trim();
        var meant = (a.Text("meant") ?? "").Trim();
        var note = (a.Text("note") ?? "").Trim();
        if (heard.Length < 2 || meant.Length < 2 || note.Length < 3)
            return ToolResult.Fail("Tell me what he said, what he meant, and one line to remember.");

        // Commit, then save: the lesson is only kept when the thing he meant has actually been done this turn.
        (string Tool, JsonObject Args) done;
        lock (_turnLock)
        {
            if (_turnDone.Count == 0)
                return ToolResult.Fail("Do what he meant first, with a tool that works. Then save the lesson.");
            done = _turnDone[^1];
        }

        _lessons!.Add(heard, meant, note, done.Tool, done.Args.ToJsonString());
        _log.Write($"Lesson saved: \"{heard}\" meant \"{meant}\" (next time: {note}; tool {done.Tool}).");
        const string say = "Got it. I understand now, and I'll remember it.";
        return ToolResult.Done(say, say);
    }

    private ToolResult ForgetLesson(string heard)
    {
        var gone = _lessons!.Forget(heard);
        if (gone == 0) return ToolResult.Done("I don't have a lesson for that.", "I don't have a lesson for that.");
        _log.Write($"Lesson forgotten at Salem's request: \"{heard}\" ({gone}).");
        return ToolResult.Done("Forgotten.", "Forgotten.");
    }

    /// <summary>Called for every tool that finishes: a success this turn is what a later lesson can point at.</summary>
    private void NoteTurnAction(string tool, JsonObject args, ToolResult result)
    {
        if (!result.Ok || tool is "learn_lesson" or "forget_lesson" or "undo" or "doctor") return;
        lock (_turnLock) _turnDone.Add((tool, (JsonObject)args.DeepClone()));
    }

    /// <summary>Starts a turn with nothing done yet, so a correction only counts what it did itself.</summary>
    private void StartTurnActions()
    {
        lock (_turnLock) _turnDone.Clear();
    }

    /// <summary>The lessons that fit this request, as lines for the model. Empty when none do.</summary>
    private string LessonsFor(string request)
    {
        if (_lessons is null || _lessons.Count == 0) return "";
        return LessonPrompt.For(_lessons.Recall(request, 4));
    }

    /// <summary>At startup: a lesson whose tool the router no longer offers for its own words is logged, so it gets fixed.</summary>
    private void CheckLessons()
    {
        if (_lessons is null || _pc is null || _lessons.Count == 0) return;
        var all = _pc.Registry.All.Select(t => t.Name).ToList();
        var broken = _lessons.Unreachable(text => ToolSelector.For(text, [], all));
        _log.Write($"Lessons: {_lessons.Count} taught; {broken.Count} can't reach their tool with the current tool list" +
                   (broken.Count == 0 ? "." : ": " + string.Join("; ", broken.Select(b => $"\"{b.Heard}\" → {b.Tool}"))));
    }
}
