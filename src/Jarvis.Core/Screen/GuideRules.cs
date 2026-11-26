using System.Text.RegularExpressions;

namespace Jarvis.Core.Screen;

/// <summary>
/// The parts of "show me how" that don't need the model, so it can't point at the wrong thing:
/// which app the goal is about ("…minimize PowerShell" → PowerShell), and the window buttons for
/// minimize / maximize / restore / close, which every app has under the same names.
/// </summary>
public static partial class GuideRules
{
    /// <summary>A window-button goal: the action, the app named (if any), and the button names to look for.</summary>
    public sealed record WindowStep(string Action, string? App, IReadOnlyList<string> Buttons, string Caption);

    public static string Tidy(string goal)
    {
        var g = goal.Trim().TrimEnd('.', '?', '!').ToLowerInvariant();
        g = g.Replace("minimise", "minimize").Replace("maximise", "maximize").Replace("minimum ise", "minimize");
        return Spaces().Replace(g, " ");
    }

    /// <summary>"minimize PowerShell", "close Notepad without saving", "maximize this window".</summary>
    public static WindowStep? WindowAction(string goal)
    {
        var m = Window().Match(Tidy(goal));
        if (!m.Success) return null;
        var verb = m.Groups["verb"].Value;
        var app = AppPart(m.Groups["rest"].Value);
        return verb switch
        {
            "minimize" or "hide" => new WindowStep("minimize", app, ["Minimize", "Minimise"], "Click Minimize"),
            "maximize" or "make full screen" or "make it full screen" => new WindowStep("maximize", app, ["Maximize", "Maximise"], "Click Maximize"),
            "restore" or "unmaximize" => new WindowStep("restore", app, ["Restore", "Restore Down", "Maximize"], "Click Restore"),
            _ => new WindowStep("close", app, ["Close", "Close window"], "Click Close"),
        };
    }

    /// <summary>A window-button goal with nothing after it ("minimize PowerShell"): one click and it's done.</summary>
    public static bool OneStep(string goal) =>
        WindowAction(goal) is not null && !Further().IsMatch(Tidy(goal));

    /// <summary>
    /// Two control names that are the same control, even when its label changed while it worked:
    /// "Stop Recording" and "Stopping Recording...". Each word must match a word of the other
    /// (one may be the start of the other), in the same number of words.
    /// </summary>
    public static bool SameControl(string a, string b)
    {
        if (a.Trim().Length > 0 && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var wa = Words(a);
        var wb = Words(b);
        if (wa.Length == 0 || wa.Length != wb.Length) return false;
        return wa.All(x => wb.Any(y => Related(x, y))) && wb.All(y => wa.Any(x => Related(x, y)));
    }

    /// <summary>
    /// The caption to show for a step. A "Click …" caption must name the control the step points at; the
    /// model sometimes names another control (e.g. "Click Don't save" pointing at "Start Recording").
    /// Other captions ("Search for …", "Choose …") are left alone.
    /// </summary>
    public static string CaptionFor(string caption, string control)
    {
        if (string.IsNullOrWhiteSpace(control) || string.IsNullOrWhiteSpace(caption)) return caption;
        var c = caption.Trim();
        var m = ClickCaption().Match(c);
        if (!m.Success) return caption;
        var named = m.Groups["what"].Value.Trim();
        if (named.Contains(control, StringComparison.OrdinalIgnoreCase) || SameControl(named, control)) return caption;
        return $"Click {control}";
    }

    [GeneratedRegex(@"^click\s+(?<what>.+?)\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClickCaption();

    private static bool Related(string x, string y) =>
        x.StartsWith(y, StringComparison.Ordinal) || y.StartsWith(x, StringComparison.Ordinal);

    private static string[] Words(string s) =>
        Regex.Split(s.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0).ToArray();

    /// <summary>The app a goal is about: "change the font in notepad" → "notepad"; "open settings in brave" → "brave".</summary>
    public static string? AppPhrase(string goal)
    {
        var g = Tidy(goal);
        if (WindowAction(g) is { App: { } app }) return app;
        var m = InApp().Match(g);
        return m.Success ? AppPart(m.Groups["app"].Value) : null;
    }

    /// <summary>
    /// A sanity check on the model's pick for the first step of a window-button goal: if it chose
    /// something else ("Close" for "minimize"), use the right button when the window has it.
    /// </summary>
    public static UiElement? Check(string goal, bool firstStep, UiElement? picked, IReadOnlyList<UiElement> elements)
    {
        if (!firstStep || WindowAction(goal) is not { } step) return picked;
        if (picked is not null && step.Buttons.Any(b => picked.Name.Equals(b, StringComparison.OrdinalIgnoreCase))) return picked;
        return Button(step, elements) ?? picked;
    }

    /// <summary>The window's own button for the action (the title-bar one: the top-most when there are several).</summary>
    public static UiElement? Button(WindowStep step, IReadOnlyList<UiElement> elements) =>
        step.Buttons
            .Select(name => elements.Where(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && e.Kind is "button" or "split button")
                .OrderBy(e => e.Rect.Top).ThenByDescending(e => e.Rect.Left).FirstOrDefault())
            .FirstOrDefault(e => e is not null);

    private static string? AppPart(string rest)
    {
        var r = Tail().Replace(rest, "").Trim();
        r = Lead().Replace(r, "").Trim();
        return r.Length is 0 or > 40 || r is "it" or "this" or "that" or "window" or "the window" or "this window" or "everything" ? null : r;
    }

    [GeneratedRegex(@"^(?:how (?:do i |can i |to )?)?(?:to\s+)?(?<verb>minimize|maximize|restore|unmaximize|close|exit|quit|shut|hide|make (?:it )?full screen)\b\s*(?<rest>.*)$")]
    private static partial Regex Window();

    [GeneratedRegex(@"^.*\b(?:in|on|inside|using|with)\s+(?:the\s+|my\s+)?(?<app>[\w .'-]{2,30})$")]
    private static partial Regex InApp();

    [GeneratedRegex(@"\s*(?:\b(?:without|and|then|but|so|because|after|before|from|to the|on the|on monitor)\b.*|\bwindow\b.*|\bapp\b.*)$")]
    private static partial Regex Tail();

    [GeneratedRegex(@"^(?:the|my|this|that|down)\s+")]
    private static partial Regex Lead();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b(without|and|then|but|save|saving|after|before)\b")]
    private static partial Regex Further();
}
