using System.Runtime.InteropServices;
using Jarvis.Core.Desktop;
using Jarvis.Core.Screen;

namespace Jarvis.App.Guide;

/// <summary>
/// Windows UI Automation (the accessibility interface): reads the names and positions of buttons,
/// tabs and menu items, and can press them through their own accessibility actions. No mouse
/// movement, no synthetic clicks or keys, no focus change.
/// </summary>
internal sealed class Uia
{
    private const int TreeScopeDescendants = 4;
    private const int InvokePattern = 10000, SelectionItemPattern = 10010, TogglePattern = 10015, ExpandCollapsePattern = 10005, ValuePattern = 10002, ScrollPattern = 10004;
    private const int ControlTypeProperty = 30003;

    private readonly IUIAutomation _automation;
    private readonly IUIAutomationCondition _all;

    public Uia()
    {
        _automation = (IUIAutomation)new CUIAutomation();
        Check(_automation.CreateTrueCondition(out _all));
    }

    /// <summary>A live handle to an element, so "do it for me" acts on exactly what was shown.</summary>
    /// <summary>WebTag/TabId: a thing on a Brave page (found through the extension; no UIA handle).</summary>
    public sealed record Found(UiElement Element, IUIAutomationElement? Native, int WebTag = 0, int TabId = 0);

    public IReadOnlyList<Found> Elements(IntPtr window, ScreenRect within, int max = 80, bool withText = false)
    {
        if (_automation.ElementFromHandle(window, out var root) != 0 || root is null) return [];
        if (root.FindAll(TreeScopeDescendants, _all, out var array) != 0 || array is null) return [];
        array.get_Length(out var count);
        var raw = new List<(string, int, ScreenRect, bool)>();
        var natives = new Dictionary<ScreenRect, IUIAutomationElement>();
        var deadline = DateTime.UtcNow.AddSeconds(3); // huge pages (browsers) are cut off, not waited on
        for (var i = 0; i < count && i < 4000 && DateTime.UtcNow < deadline; i++)
        {
            if (array.GetElement(i, out var e) != 0 || e is null) continue;
            try
            {
                if (e.get_CurrentControlType(out var type) != 0 || UiElements.Kind(type, withText) is null) continue;
                if (e.get_CurrentIsOffscreen(out var off) == 0 && off != 0) continue;
                if (e.get_CurrentIsEnabled(out var enabled) == 0 && enabled == 0) continue;
                e.get_CurrentName(out var name);
                if (string.IsNullOrWhiteSpace(name)) continue;
                e.get_CurrentBoundingRectangle(out var r);
                var rect = new ScreenRect(r.left, r.top, r.right, r.bottom);
                var canDo = HasAction(e);
                raw.Add((name, type, rect, canDo));
                if (canDo || !natives.ContainsKey(rect)) natives[rect] = e;
            }
            catch (COMException)
            {
            }
        }
        return UiElements.Tidy(raw, within, max, withText)
            .Select(el => natives.TryGetValue(el.Rect, out var n) ? new Found(el, n) : null)
            .OfType<Found>().ToList();
    }

    /// <summary>Where the element is now, or null if it's gone or hidden (the owner clicked it, the dialog closed).</summary>
    public static ScreenRect? CurrentRect(IUIAutomationElement e)
    {
        try
        {
            if (e.get_CurrentBoundingRectangle(out var r) != 0 || r.right - r.left <= 0 || r.bottom - r.top <= 0) return null;
            if (r.left <= -20000 || r.top <= -20000) return null; // its window was minimized
            if (e.get_CurrentIsOffscreen(out var off) == 0 && off != 0) return null;
            return new ScreenRect(r.left, r.top, r.right, r.bottom);
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Still on screen where it was? (false once the owner clicked it and it went away)</summary>
    public static bool StillThere(IUIAutomationElement e, ScreenRect where)
    {
        try
        {
            if (e.get_CurrentBoundingRectangle(out var r) != 0) return false;
            if (e.get_CurrentIsOffscreen(out var off) == 0 && off != 0) return false;
            return r.right - r.left > 0 && Math.Abs(r.left - where.Left) < 40 && Math.Abs(r.top - where.Top) < 40;
        }
        catch (COMException)
        {
            return false;
        }
    }

    /// <summary>"Do it for me": the element's own accessibility action (press, select, toggle, expand).</summary>
    public static (bool Ok, string Message) DoIt(Found found)
    {
        if (found.Native is not { } e) return (false, "That's on a web page; it's clicked through the browser.");
        var name = found.Element.Name;
        try
        {
            if (Pattern<IUIAutomationInvokePattern>(e, InvokePattern) is { } invoke && invoke.Invoke() == 0) return (true, $"Pressed \"{name}\".");
            if (Pattern<IUIAutomationSelectionItemPattern>(e, SelectionItemPattern) is { } select && select.Select() == 0) return (true, $"Selected \"{name}\".");
            if (Pattern<IUIAutomationTogglePattern>(e, TogglePattern) is { } toggle && toggle.Toggle() == 0) return (true, $"Switched \"{name}\".");
            if (Pattern<IUIAutomationExpandCollapsePattern>(e, ExpandCollapsePattern) is { } expand && expand.Expand() == 0) return (true, $"Opened \"{name}\".");
            return (false, $"\"{name}\" doesn't offer an action I can trigger without clicking; please click it yourself.");
        }
        catch (COMException ex)
        {
            return (false, $"\"{name}\" refused the action ({ex.Message}).");
        }
    }

    /// <summary>
    /// Puts text into a text box through its accessibility value (no keystrokes, no focus change).
    /// Used for "type Battlefield 6" into Steam's search box.
    /// </summary>
    public static (bool Ok, string Message) SetText(Found found, string text)
    {
        if (found.Native is not { } e) return (false, "That box is on a web page.");
        try
        {
            if (Pattern<IUIAutomationValuePattern>(e, ValuePattern) is not { } value)
                return (false, $"\"{found.Element.Name}\" doesn't take text from me.");
            if (value.get_CurrentIsReadOnly(out var readOnly) == 0 && readOnly != 0)
                return (false, $"\"{found.Element.Name}\" is read-only.");
            return value.SetValue(text) == 0 ? (true, $"Typed into \"{found.Element.Name}\".") : (false, $"\"{found.Element.Name}\" didn't take the text.");
        }
        catch (COMException ex)
        {
            return (false, $"\"{found.Element.Name}\" refused the text ({ex.Message}).");
        }
    }

    /// <summary>The box that has the keyboard focus right now, if it takes text (for dictation).</summary>
    public Found? FocusedTextBox()
    {
        try
        {
            if (_automation.GetFocusedElement(out var e) != 0 || e is null) return null;
            e.get_CurrentControlType(out var type);
            e.get_CurrentName(out var name);
            e.get_CurrentBoundingRectangle(out var r);
            var found = new Found(new UiElement(0, string.IsNullOrWhiteSpace(name) ? "the text box" : name, UiElements.Kind(type) ?? "text box",
                new ScreenRect(r.left, r.top, r.right, r.bottom), false), e);
            return TakesText(found) ? found : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Adds words to the end of what's already in a text box (a space between), through its accessibility value.</summary>
    public static (bool Ok, string Message) AppendText(Found found, string text)
    {
        if (found.Native is not { } e) return (false, "That box is on a web page.");
        try
        {
            if (Pattern<IUIAutomationValuePattern>(e, ValuePattern) is not { } value) return (false, $"\"{found.Element.Name}\" doesn't take text from me.");
            value.get_CurrentValue(out var current);
            current ??= "";
            var joined = current.Length == 0 || current.EndsWith(' ') || current.EndsWith('\n') ? current + text : current + " " + text;
            return value.SetValue(joined) == 0 ? (true, "Typed.") : (false, $"\"{found.Element.Name}\" didn't take the text.");
        }
        catch (COMException ex)
        {
            return (false, $"\"{found.Element.Name}\" refused the text ({ex.Message}).");
        }
    }

    /// <summary>
    /// Scrolls a desktop app (Steam, Discord, Settings) through its accessibility scroll action: no mouse wheel,
    /// no focus change. Picks the biggest part that scrolls up and down, or the leftmost/rightmost one for an area.
    /// </summary>
    public (bool Ok, bool Moved, string Message) Scroll(IntPtr window, string direction, double screens, string? area)
    {
        try
        {
            if (_automation.ElementFromHandle(window, out var root) != 0 || root is null) return (false, false, "I can't read that window.");
            var candidates = new List<(IUIAutomationScrollPattern Pattern, ScreenRect Rect)>();
            void Consider(IUIAutomationElement e)
            {
                try
                {
                    if (Pattern<IUIAutomationScrollPattern>(e, ScrollPattern) is not { } p) return;
                    if (p.get_CurrentVerticallyScrollable(out var can) != 0 || can == 0) return;
                    if (e.get_CurrentIsOffscreen(out var off) == 0 && off != 0) return;
                    e.get_CurrentBoundingRectangle(out var r);
                    if (r.right - r.left < 40 || r.bottom - r.top < 40) return;
                    candidates.Add((p, new ScreenRect(r.left, r.top, r.right, r.bottom)));
                }
                catch (COMException)
                {
                }
            }
            Consider(root);
            if (root.FindAll(TreeScopeDescendants, _all, out var array) == 0 && array is not null)
            {
                array.get_Length(out var count);
                var deadline = DateTime.UtcNow.AddSeconds(2);
                for (var i = 0; i < count && i < 5000 && DateTime.UtcNow < deadline; i++)
                    if (array.GetElement(i, out var e) == 0 && e is not null) Consider(e);
            }
            if (candidates.Count == 0) return (false, false, "Nothing in that window scrolls for me.");
            var pick = area switch
            {
                "left" => candidates.OrderBy(c => c.Rect.Left + c.Rect.Width / 2).First(),
                "right" => candidates.OrderByDescending(c => c.Rect.Left + c.Rect.Width / 2).First(),
                _ => candidates.OrderByDescending(c => (long)c.Rect.Width * c.Rect.Height).First(),
            };
            pick.Pattern.get_CurrentVerticalScrollPercent(out var before);
            if (direction is "top" or "bottom")
                Check(pick.Pattern.SetScrollPercent(-1, direction == "top" ? 0 : 100));
            else
            {
                var large = direction == "up" ? 0 : 3; // LargeDecrement / LargeIncrement = a page
                var small = direction == "up" ? 1 : 4;
                if (screens < 0.75)
                    for (var i = 0; i < 3; i++) pick.Pattern.Scroll(2, small);
                else
                    for (var i = 0; i < Math.Clamp((int)Math.Round(screens), 1, 10); i++) pick.Pattern.Scroll(2, large);
            }
            pick.Pattern.get_CurrentVerticalScrollPercent(out var after);
            return (true, Math.Abs(after - before) > 0.01, "Scrolled.");
        }
        catch (COMException ex)
        {
            return (false, false, $"That window refused to scroll ({ex.Message}).");
        }
    }

    /// <summary>
    /// The words a window shows, in reading order, for "summarize this" in any app: labels and text, plus the
    /// contents of documents and text boxes. Never a password box. Cut off at maxChars.
    /// </summary>
    public string ReadText(IntPtr window, int maxChars = 16000)
    {
        if (_automation.ElementFromHandle(window, out var root) != 0 || root is null) return "";
        if (root.FindAll(TreeScopeDescendants, _all, out var array) != 0 || array is null) return "";
        array.get_Length(out var count);
        var parts = new List<(int Top, int Left, string Text)>();
        var seen = new HashSet<string>();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        var total = 0;
        for (var i = 0; i < count && i < 6000 && total < maxChars && DateTime.UtcNow < deadline; i++)
        {
            if (array.GetElement(i, out var e) != 0 || e is null) continue;
            try
            {
                if (e.get_CurrentIsOffscreen(out var off) == 0 && off != 0) continue;
                if (e.get_CurrentIsPassword(out var pw) == 0 && pw != 0) continue;
                e.get_CurrentControlType(out var type);
                string? text = null;
                if (type is 50030 or 50004 && Pattern<IUIAutomationValuePattern>(e, ValuePattern) is { } v && v.get_CurrentValue(out var value) == 0)
                    text = value; // document or text box: what's in it
                if (string.IsNullOrWhiteSpace(text) && type is 50020 or 50030 or 50004 or 50005 or 50007 or 50024 or 50019 or 50029 or 50035 or 50025 or 50006)
                    e.get_CurrentName(out text); // text, links, list and tree items, tabs, table cells, headers, images' labels
                if (string.IsNullOrWhiteSpace(text)) continue;
                text = text.Trim();
                if (text.Length > 4000) text = text[..4000];
                if (!seen.Add(text)) continue;
                e.get_CurrentBoundingRectangle(out var r);
                parts.Add((r.top, r.left, text));
                total += text.Length + 1;
            }
            catch (COMException)
            {
            }
        }
        var joined = string.Join("\n", parts.OrderBy(p => p.Top / 8).ThenBy(p => p.Left).Select(p => p.Text));
        return joined.Length > maxChars ? joined[..maxChars] : joined;
    }

    /// <summary>The app's search box (Steam's "Search by Name", Discord's "Search"), if it takes text.</summary>
    public Found? SearchBox(IntPtr window, ScreenRect within) =>
        Elements(window, within, 200, withText: true)
            .Where(f => f.Element.Name.Contains("search", StringComparison.OrdinalIgnoreCase) && TakesText(f))
            .OrderBy(f => f.Element.Rect.Top)
            .FirstOrDefault();

    /// <summary>Whether a text box takes text through its accessibility value.</summary>
    /// <summary>
    /// The boxes a web page wants typed into (homework answer boxes): editable, visible, inside the page itself (not Brave's
    /// address bar), in reading order, top to bottom then left to right. Names don't matter: answer boxes often have none.
    /// </summary>
    public IReadOnlyList<(ScreenRect Rect, IUIAutomationElement Native)> PageBoxes(IntPtr window, ScreenRect within)
    {
        if (_automation.ElementFromHandle(window, out var root) != 0 || root is null) return [];
        if (root.FindAll(TreeScopeDescendants, _all, out var array) != 0 || array is null) return [];
        array.get_Length(out var count);
        var pages = new List<ScreenRect>();
        var edits = new List<(ScreenRect Rect, IUIAutomationElement Native)>();
        var deadline = DateTime.UtcNow.AddSeconds(4);
        for (var i = 0; i < count && i < 6000 && DateTime.UtcNow < deadline; i++)
        {
            if (array.GetElement(i, out var e) != 0 || e is null) continue;
            try
            {
                if (e.get_CurrentControlType(out var type) != 0 || type is not (50030 or 50004)) continue; // document, edit
                if (e.get_CurrentIsOffscreen(out var off) == 0 && off != 0) continue;
                e.get_CurrentBoundingRectangle(out var r);
                var rect = new ScreenRect(r.left, r.top, r.right, r.bottom);
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                if (type == 50030) { pages.Add(rect); continue; }
                if (e.get_CurrentIsEnabled(out var enabled) == 0 && enabled == 0) continue;
                if (e.get_CurrentIsPassword(out var secret) == 0 && secret != 0) continue; // never a password box
                if (Pattern<IUIAutomationValuePattern>(e, ValuePattern) is not { } value || value.get_CurrentIsReadOnly(out var ro) == 0 && ro != 0) continue;
                if (rect.Width < 16 || rect.Height < 10 || rect.Height > 200) continue; // a text area for an essay isn't an answer box
                edits.Add((rect, e));
            }
            catch (COMException)
            {
            }
        }
        bool Inside(ScreenRect r, ScreenRect o) => r.Left >= o.Left - 2 && r.Top >= o.Top - 2 && r.Right <= o.Right + 2 && r.Bottom <= o.Bottom + 2;
        // No page area reported means no way to tell a page's box from Brave's own address bar: nothing, rather than the address bar.
        if (pages.Count == 0) return [];
        // The page area that starts highest is the tab itself; frames inside it (Canvas showing WeBWorK) sit within it.
        var top = pages.Min(p => p.Top);
        return edits
            .Where(b => Inside(b.Rect, within) && b.Rect.Top >= top && pages.Any(p => Inside(b.Rect, p)))
            .GroupBy(b => b.Rect).Select(g => g.First())
            .OrderBy(b => b.Rect.Top / 12).ThenBy(b => b.Rect.Left) // the same line (within a few pixels) reads left to right
            .ToList();
    }

    /// <summary>Puts the keyboard focus in a box (no mouse). False if it won't take it.</summary>
    public static bool Focus(IUIAutomationElement e)
    {
        try
        {
            return e.SetFocus() == 0;
        }
        catch (COMException)
        {
            return false;
        }
    }

    public static bool TakesText(Found found)
    {
        try
        {
            return found.Native is { } e && Pattern<IUIAutomationValuePattern>(e, ValuePattern) is { } v
                   && !(v.get_CurrentIsReadOnly(out var ro) == 0 && ro != 0);
        }
        catch (COMException)
        {
            return false;
        }
    }

    public static bool IsSelected(Found found)
    {
        try
        {
            return found.Native is { } native && Pattern<IUIAutomationSelectionItemPattern>(native, SelectionItemPattern) is { } p
                   && p.get_CurrentIsSelected(out var selected) == 0 && selected != 0;
        }
        catch (COMException)
        {
            return false;
        }
    }

    /// <summary>Whether a checkbox is ticked (its toggle state); null when Windows doesn't say (a page's box, a half-ticked one).</summary>
    public static bool? IsOn(Found found)
    {
        try
        {
            return found.Native is { } native && Pattern<IUIAutomationTogglePattern>(native, TogglePattern) is { } p
                   && p.get_CurrentToggleState(out var state) == 0 && state is 0 or 1 ? state == 1 : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static bool HasAction(IUIAutomationElement e) =>
        new[] { InvokePattern, SelectionItemPattern, TogglePattern, ExpandCollapsePattern }.Any(p => e.GetCurrentPattern(p, out var o) == 0 && o is not null);

    private static T? Pattern<T>(IUIAutomationElement e, int id) where T : class =>
        e.GetCurrentPattern(id, out var o) == 0 ? o as T : null;

    private static void Check(int hr)
    {
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
    }

    // ---- COM declarations (UIAutomationClient.h). Placeholder methods keep the vtable order. ----

    [StructLayout(LayoutKind.Sequential)]
    public struct UiaRect { public int left, top, right, bottom; }

    [ComImport, Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E")]
    private class CUIAutomation;

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void _CompareElements(); void _CompareRuntimeIds(); void _GetRootElement();
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        void _ElementFromPoint();
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement element);
        void _GetRootElementBuildCache(); void _ElementFromHandleBuildCache();
        void _ElementFromPointBuildCache(); void _GetFocusedElementBuildCache(); void _CreateTreeWalker(); void _ControlViewWalker();
        void _ContentViewWalker(); void _RawViewWalker(); void _RawViewCondition(); void _ControlViewCondition(); void _ContentViewCondition();
        void _CreateCacheRequest();
        [PreserveSig] int CreateTrueCondition(out IUIAutomationCondition condition);
    }

    [ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationCondition;

    [ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationElementArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement element);
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        void _GetRuntimeId(); void _FindFirst();
        [PreserveSig] int FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray found);
        void _FindFirstBuildCache(); void _FindAllBuildCache(); void _BuildUpdatedCache(); void _GetCurrentPropertyValue();
        void _GetCurrentPropertyValueEx(); void _GetCachedPropertyValue(); void _GetCachedPropertyValueEx(); void _GetCurrentPatternAs();
        void _GetCachedPatternAs();
        [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? pattern);
        void _GetCachedPattern(); void _GetCachedParent(); void _GetCachedChildren(); void _CurrentProcessId();
        [PreserveSig] int get_CurrentControlType(out int type);
        void _CurrentLocalizedControlType();
        [PreserveSig] int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string name);
        void _CurrentAcceleratorKey(); void _CurrentAccessKey(); void _CurrentHasKeyboardFocus(); void _CurrentIsKeyboardFocusable();
        [PreserveSig] int get_CurrentIsEnabled(out int enabled);
        void _CurrentAutomationId(); void _CurrentClassName(); void _CurrentHelpText(); void _CurrentCulture(); void _CurrentIsControlElement();
        void _CurrentIsContentElement();
        [PreserveSig] int get_CurrentIsPassword(out int password);
        void _CurrentNativeWindowHandle(); void _CurrentItemType();
        [PreserveSig] int get_CurrentIsOffscreen(out int offscreen);
        void _CurrentOrientation(); void _CurrentFrameworkId(); void _CurrentIsRequiredForForm(); void _CurrentItemStatus();
        [PreserveSig] int get_CurrentBoundingRectangle(out UiaRect rect);
    }

    [ComImport, Guid("FB377FBE-8EA6-46D5-9C73-6499642D3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationInvokePattern
    {
        [PreserveSig] int Invoke();
    }

    [ComImport, Guid("A8EFA66A-0FDA-421A-9194-38021F3578EA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationSelectionItemPattern
    {
        [PreserveSig] int Select();
        void _AddToSelection();
        void _RemoveFromSelection();
        [PreserveSig] int get_CurrentIsSelected(out int selected);
    }

    [ComImport, Guid("94CF8058-9B8D-4AB9-8BFD-4CD0A33C8C70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTogglePattern
    {
        [PreserveSig] int Toggle();
        [PreserveSig] int get_CurrentToggleState(out int state);
    }

    [ComImport, Guid("A94CD8B1-0844-4CD6-9D2D-640537AB39E9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        [PreserveSig] int SetValue([MarshalAs(UnmanagedType.BStr)] string value);
        [PreserveSig] int get_CurrentValue([MarshalAs(UnmanagedType.BStr)] out string value);
        [PreserveSig] int get_CurrentIsReadOnly(out int readOnly);
    }

    [ComImport, Guid("88F4D42A-E881-459D-A77C-73BBBB7E02DC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationScrollPattern
    {
        [PreserveSig] int Scroll(int horizontalAmount, int verticalAmount);
        [PreserveSig] int SetScrollPercent(double horizontalPercent, double verticalPercent);
        [PreserveSig] int get_CurrentHorizontalScrollPercent(out double percent);
        [PreserveSig] int get_CurrentVerticalScrollPercent(out double percent);
        [PreserveSig] int get_CurrentHorizontalViewSize(out double size);
        [PreserveSig] int get_CurrentVerticalViewSize(out double size);
        [PreserveSig] int get_CurrentHorizontallyScrollable(out int scrollable);
        [PreserveSig] int get_CurrentVerticallyScrollable(out int scrollable);
    }

    [ComImport, Guid("619BE086-1F4E-4EE4-BAFA-210128738730"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationExpandCollapsePattern
    {
        [PreserveSig] int Expand();
    }
}
