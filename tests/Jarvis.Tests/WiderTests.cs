using Jarvis.Core.Files;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>Places, layouts, buttons, the browser, Arabic, files and steps written by the model, over whole conversations.</summary>
internal static class WiderTests
{
    private static ContextTests.Talk Desk(params string[] open) => new(true, null, null, null, open);
    private static readonly Box Work = ContextTests.PretendDesktop.Work;

    private static string Order(string said) => string.Join(" + ", ContextOrders.ParseAll(said).Select(o =>
        o.Verb != OrderVerb.Act ? o.Verb.ToString() : $"{o.Kind}({(o.Target.Kind == RefKind.Named || o.Target.Kind == RefKind.Several ? o.Target.Name : o.Target.Kind == RefKind.None ? "" : o.Target.Kind.ToString().ToLowerInvariant())}{(o.Value.Length > 0 ? "; " + o.Value : "")})"));

    public static void Add(TestRunner t)
    {
        t.Test("places: his own example, from open to put everything back", () =>
        {
            var c = Desk("files");
            c.Say("put it in the middle");
            var files = c.Desk.Of("Files")!.Frame;
            c.Now = c.Now.AddHours(1);
            c.Say("open firefox");
            t.Equal("Firefox is on the left.", c.Say("Move it to the left"));
            t.Equal(new Box(66, 32, 927, 1048), c.Desk.Of("Firefox")!.Frame);
            t.Equal("Text Editor is open. Text Editor is on the right.", c.Say("Open the text editor and put it on the right"));
            t.Equal(new Box(993, 32, 927, 1048), c.Desk.Of("Text Editor")!.Frame);
            t.Equal("Firefox is smaller now.", c.Say("Make the browser smaller"));
            t.True(c.Desk.Of("Firefox")!.Frame is { X: 66, Width: < 760 }, "it shrinks towards its own edge");
            c.Say("Minimize both");
            t.True(c.Desk.Of("Firefox")!.Minimized && c.Desk.Of("Text Editor")!.Minimized && !c.Desk.Of("Files")!.Minimized);
            c.Say("Bring them back");
            t.False(c.Desk.Of("Firefox")!.Minimized || c.Desk.Of("Text Editor")!.Minimized);
            c.Say("move files to the top right corner");
            var back = c.Say("Put everything back the way it was");
            t.Equal(files, c.Desk.Of("Files")!.Frame);
            t.Contains("weren't open before. Shall I close them?", back);
            c.Say("yes");
            t.Equal("Files", string.Join(",", c.Desk.Windows.Select(w => w.App)));
        });

        t.Test("places: what he says, and what it comes to", () =>
        {
            foreach (var (said, order) in new[]
                     {
                         ("Move it to the left", "Place(it; to the left)"), ("put Firefox on the right half of the screen", "Place(firefox; on the right half of the screen)"),
                         ("Snap the text editor to the top left corner", "Place(text editor; to the top left corner)"), ("move it to the right a bit", "Place(it; ~right)"),
                         ("make it 30 percent smaller", "Place(it; ~smaller 30)"), ("make the calculator a bit wider", "Place(calculator; ~wider 10)"), ("center it", ""),
                         ("Put Firefox and Files side by side", "Arrange(firefox|files; columns)"), ("firefox and the terminal side by side, 70/30", "Arrange(firefox|terminal; columns:70,30)"),
                         ("Split the screen between Firefox and Files seventy thirty", "Arrange(firefox|files; columns:70,30)"), ("put them side by side", "Arrange(both; columns)"),
                         ("Exit full screen", "ExitFullscreen()"), ("put files on the left", "Place(files; on the left)"), ("get the calculator out of my way", "Minimize(calculator)"), ("I need files and the text editor next to each other", "Arrange(files|text editor; columns)"), ("arrange firefox, files and the calculator", "Arrange(firefox|files|calculator; grid)"), ("arrange my windows", "Arrange(all; grid)"),
                         ("put the terminal next to firefox", "Arrange(terminal|firefox; columns)"), ("put firefox and files on top of each other", "Arrange(firefox|files; rows)"),
                         ("put firefox on the left and files on the right", "Place(firefox; on the left) + Place(files; on the right)"),
                         ("open Firefox on the left and Files on the right", "Open(firefox) + Place(it; on the left) + Place(files; on the right)"),
                         ("Open Firefox, maximize it and then open the calculator", "Open(firefox) + Maximize(it) + Open(calculator)"),
                         ("open firefox and files and put them side by side", "Open(firefox) + Same + Arrange(both; columns)"),
                         ("save this layout as programming", "SaveLayout(; programming)"), ("Save this as my work workspace", "SaveLayout(; work)"), ("Prepare my programming workspace", "RestoreLayout(; programming)"),
                         ("restore my layout", "RestoreLayout()"), ("put everything back the way it was", "AllBack()"), ("restore the previous window positions", "AllBack()"),
                         ("go to workspace 2", "Workspace(; 2)"), ("move firefox to the next workspace", "ToWorkspace(firefox; next)"), ("switch to the second workspace", "Workspace(; 2)"),
                         ("move it to the right screen", "MoveTo(it; right)"), ("move firefox to the second monitor", "MoveTo(firefox; second)"),
                         ("click the Save button", "Click(save button)"), ("double click on report", "DoubleClick(report)"), ("right-click it", "RightClick()"), ("press the cancel button", "Click(cancel button)"), ("press enter", "Press(; enter)"),
                         ("drag report to archive", "Drag(report; archive)"), ("what's on my screen?", "ReadScreen()"),
                         ("open a new tab", "Browser(; new_tab)"), ("close this tab", "Browser(; close_tab)"), ("switch to the youtube tab", "Browser(; tab:youtube)"), ("go to github.com/SalemX", "Browser(; url:https://github.com/SalemX)"),
                         ("search for red cars on youtube", "Browser(; url:https://www.youtube.com/results?search_query=red%20cars)"),
                         ("copy that", "Press(; copy)"), ("what's on my clipboard", "ReadClipboard()"), ("Copy Hello World to the clipboard", "SetClipboard(; Hello World)"),
                         ("type put it on the left", "Type(; put it on the left)"), ("volume up", "VolumeUp()"),
                         // Talk that only sounds like it.
                         ("I left it on the right side of the desk", ""), ("what's the best layout for a kitchen?", ""), ("put milk on the list", ""), ("how do I split the screen?", ""), ("the page you sent me is broken", ""), ("we should go to the left bank", ""),
                     })
                t.Equal(order, Order(said), said);
        });

        t.Test("places: spots, shares and shapes meet exactly", () =>
        {
            t.Equal(new Part(0, 0, 0.7, 1), Placement.Spot("on the left 70 percent"));
            t.Equal(new Part(0.5, 0.5, 0.5, 0.5), Placement.Spot("in the bottom right corner"));
            t.Null(Placement.Spot("the left screen"));
            t.Null(Placement.Spot("left of the garden"));
            foreach (var (how, n) in new[] { ("columns:70,30", 2), ("columns", 3), ("grid", 3), ("grid", 4), ("grid", 5), ("rows", 2) })
            {
                var boxes = Placement.Several(how, n).Select(p => p.On(Work)).ToList();
                t.Equal(n, boxes.Count);
                t.Equal(Work.Width * Work.Height, boxes.Sum(b => b.Width * b.Height), $"{how} {n} fills the screen");
                t.True(boxes.All(b => b.X >= Work.X && b.Y >= Work.Y && b.Right <= Work.Right && b.Bottom <= Work.Bottom), how);
                t.False(boxes.SelectMany((a, i) => boxes.Skip(i + 1).Select(b => (a, b))).Any(x => x.a.X < x.b.Right && x.b.X < x.a.Right && x.a.Y < x.b.Bottom && x.b.Y < x.a.Bottom), $"{how} {n} overlaps");
            }
        });

        t.Test("places: side by side opens what isn't open, gives way to a least size, and undo takes it all back", () =>
        {
            var c = Desk("firefox");
            var was = c.Desk.Of("Firefox")!.Frame;
            c.Desk.Least["Files"] = (1100, 300);
            t.Equal("Firefox is on the left and Files on the right.", c.Say("Put Firefox and Files side by side 70/30"));
            var (a, b) = (c.Desk.Of("Firefox")!.Frame!, c.Desk.Of("Files")!.Frame!);
            t.Equal(1100, b.Width);
            t.Equal(Work.Right, b.Right);
            t.Equal(b.X, a.Right, "no gap and no overlap");
            c.Desk.Orders.Clear();
            c.Say("undo that");
            t.Equal(was, c.Desk.Of("Firefox")!.Frame);
        });

        t.Test("places: nothing is claimed that didn't happen", () =>
        {
            var c = Desk("firefox");
            c.Desk.Stuck = true;
            t.Equal("I tried, but Firefox didn't go where I put it.", c.Say("put it on the left"));
            t.Contains("log out of Ubuntu", new ContextTests.Talk(open: "firefox").Say("put it on the left"));
            c = Desk("firefox");
            c.Desk.Least["Firefox"] = (1200, 400);
            t.Equal("Firefox is on the left, 30 percent of the screen. It won't go any smaller than that.", c.Say("put it on the left 30 percent"));
            t.Contains("can't find an app called photoshop", c.Say("put photoshop and firefox side by side"));
        });

        t.Test("layouts: saved, kept over a restart, and a closed app is opened again in its place", () =>
        {
            var folder = Directory.CreateTempSubdirectory("jarvis-layout").FullName;
            try
            {
                var file = Path.Combine(folder, "layouts.json");
                var c = new ContextTests.Talk(true, new LayoutBook(file), null, null, "firefox", "files");
                c.Say("put firefox on the left 70 percent and files on the right 30 percent");
                t.Equal("Saved as your programming layout: Files and Firefox.", c.Say("Save this layout as programming"));
                var (left, right) = (c.Desk.Of("Firefox")!.Frame, c.Desk.Of("Files")!.Frame);
                c = new ContextTests.Talk(true, new LayoutBook(file), null, null, "firefox");
                c.Say("maximize it");
                t.Equal("Your programming layout is ready: Files and Firefox.", c.Say("Jarvis, prepare my programming workspace"));
                t.Equal(left, c.Desk.Of("Firefox")!.Frame);
                t.Equal(right, c.Desk.Of("Files")!.Frame);
                t.False(File.ReadAllText(file).Contains("Title", StringComparison.Ordinal), "no window titles on disk");
                t.Contains("I have programming", c.Say("restore my gaming layout"));
                c.Say("forget my programming layout");
                t.Equal(0, new LayoutBook(file).Named.Count);
            }
            finally { Directory.Delete(folder, true); }
        });

        t.Test("workspaces: there and back, and never one that isn't there", () =>
        {
            var c = Desk("firefox");
            t.Equal("There's only one workspace.", c.Say("go to workspace 2"));
            c.Desk.Workspaces = 3;
            t.Equal("Firefox is on workspace 2.", c.Say("move it to workspace 2"));
            t.Equal("You're on workspace 2.", c.Say("next workspace"));
            c.Say("undo that");
            t.Equal(0, c.Desk.Workspace);
        });

        t.Test("buttons: found by name, risky ones asked first, and an unchanged window is said so", () =>
        {
            var c = Desk("text editor");
            c.Desk.Reading = new("Text Editor", "Draft", [new("0/1", "button", "Save", new(10, 10, 50, 20), true), new("0/2", "label", "Save your work often", new(10, 40, 90, 20)), new("0/3", "button", "Delete All", new(70, 10, 50, 20), true)]);
            c.Desk.Pressed = _ => c.Desk.Reading = c.Desk.Reading with { Things = [.. c.Desk.Reading.Things, new("0/4", "label", "Saved")] };
            t.Equal("Clicked Save.", c.Say("click save"));
            t.Equal("0/1", c.Desk.Orders.Last(o => o.Kind == DesktopKind.Click).AppId);
            c.Desk.Pressed = null;
            t.Equal("Clicked Save. I can't tell from here what it did, though.", c.Say("press the save button"));
            t.Equal("=", UiMatch.Find("=", [new("1", "button", "Equals"), new("2", "button", "=")])[0].Name);
            t.Equal("I don't see publish in Text Editor.", c.Say("click publish"));
            var clicks = c.Desk.Orders.Count(o => o.Kind == DesktopKind.Click);
            t.Equal("Shall I click \"Delete All\" in Text Editor?", c.Say("double click delete all"));
            c.Say("no");
            t.Equal("Shall I click \"Delete All\" in Text Editor?", c.Say("click delete all"));
            t.Equal(clicks, c.Desk.Orders.Count(o => o.Kind == DesktopKind.Click));
            c.Say("no");
            t.Equal(clicks, c.Desk.Orders.Count(o => o.Kind == DesktopKind.Click));
            c.Say("click delete all");
            c.Say("yes");
            t.Equal(clicks + 1, c.Desk.Orders.Count(o => o.Kind == DesktopKind.Click));
            var told = c.Dialog.HandleAsync("what's on my screen", c.Now, default).Result!;
            t.True(told.Private, "what's on his screen stays out of the logs");
            t.Contains("Buttons: Save, Delete All.", told.Say);
        });

        t.Test("browser: tabs are checked, addresses are only web addresses, and the clipboard is his", () =>
        {
            var c = Desk("firefox");
            c.Desk.Pressed = o => c.Desk.Windows = c.Desk.Windows.Select(w => w with { Title = o.Kind == DesktopKind.OpenUrl ? "GitHub" : "New Tab" }).ToList();
            t.Equal("New tab.", c.Say("open a new tab"));
            t.Equal("Firefox has opened github.com.", c.Say("go to github.com"));
            t.Equal("Firefox has opened youtube.com.", new Func<string>(() => { c.Desk.Pressed = _ => c.Desk.Windows = c.Desk.Windows.Select(w => w with { Title = "YouTube" }).ToList(); return c.Say("open youtube"); })());
            c.Desk.Pressed = null;
            t.Contains("looks the same as before", c.Say("next tab"));
            t.Null(ComputerOrders.Address("file:///etc/passwd"));
            t.Null(ComputerOrders.Address("javascript:alert(1)"));
            t.Null(ComputerOrders.Address("https://user:pass@example.com"));
            c.Say("copy Hello World to the clipboard");
            t.Equal("Hello World", c.Desk.Clipboard);
            t.Equal("It says: Hello World", c.Say("what's on my clipboard"));
        });

        t.Test("Arabic: the same orders, the same checks", () =>
        {
            foreach (var (said, english) in new[]
                     {
                         ("افتح المتصفح", "open browser"), ("سكره", "close it"), ("صغّر المتصفح", "make browser smaller"), ("كبره", "maximize it"), ("نزله", "minimize it"), ("رجعه", "bring it back"),
                         ("افتح المتصفح وحطه على اليسار", "open browser and put it on the left"), ("حط الملفات على اليمين", "put files on the right"), ("رجّع كل شي مثل ما كان", "put everything back the way it was"),
                         ("حط المتصفح والملفات جنب بعض", "put browser and files side by side"), ("شنو على الشاشة؟", "what's on my screen"), ("افتح Firefox", "open firefox"), ("تراجع", "undo that"), ("ارفع الصوت", "volume up"), ("نعم", "yes"),
                     })
                t.Equal(english, ArabicOrders.ToEnglish(said) ?? "(none)", said);
            t.Null(ArabicOrders.ToEnglish("كيف حالك اليوم؟"));
            t.Null(ArabicOrders.ToEnglish("open firefox"));
            var c = Desk();
            t.Equal("Firefox is open. Firefox is on the left.", c.Say(ArabicOrders.ToEnglish("افتح المتصفح وحطه على اليسار")!));
        });

        t.Test("steps from the model: only apps he named, checked like his own orders, and closing is asked", () =>
        {
            string answer = "";
            var c = new ContextTests.Talk(true, null, null, (_, _, _, _) => Task.FromResult<string?>(answer), "firefox");
            string Plan(string said) { c.Now = c.Now.AddSeconds(5); return c.Dialog.PlanAsync(said, c.Now, default).Result?.Say ?? ""; }
            answer = """{"steps":[{"action":"open","app":"Calculator","place":"none"},{"action":"place","app":"it","place":"right"}]}""";
            t.Equal("Calculator is open. Calculator is on the right.", Plan("I could really use the calculator over there on the right hand side"));
            answer = """{"steps":[{"action":"close","app":"Firefox","place":"none"},{"action":"open","app":"Files","place":"none"}]}""";
            t.Equal("Shall I close Firefox?", Plan("get rid of firefox and give me files"));
            t.NotNull(c.Desk.Of("Firefox"));
            answer = """{"steps":[{"action":"open","app":"Text Editor","place":"none"}]}""";
            t.Equal("", Plan("get rid of firefox"), "an app he never named isn't opened");
            answer = """{"steps":[{"action":"not_an_order","app":"none","place":"none"}]}""";
            t.Equal("", Plan("firefox is a good browser"));
            answer = """{"steps":[{"action":"show","app":"Firefox","place":"none"}]}""";
            t.Equal("", Plan("firefox is a great app"), "a remark, whatever the model makes of it");
            t.Null(c.Dialog.InterpretAsync("the calculator is a great app", c.Now, default).Result);
            answer = """{"steps":[{"action":"maximize","app":"Files","place":"none"}]}""";
            t.Equal("Files: maximized.", Plan("let files fill the whole display"));
            answer = "nonsense";
            t.Equal("", Plan("do something with firefox"));
            t.False(DesktopToolActions.Names.Values.Contains(DesktopKind.ReadScreen));
            t.Contains("isn't something", c.Dialog.ToolAsync(new(DesktopKind.Browser, "", "url:https://evil.example"), "x", c.Now, default).Result.Say);
        });

        t.Test("files: found, moved, renamed, put in the trash after a yes, and all of it taken back", () =>
        {
            var home = Directory.CreateTempSubdirectory("jarvis-home").FullName;
            var bin = Directory.CreateTempSubdirectory("jarvis-bin").FullName;
            try
            {
                foreach (var d in new[] { "Desktop", "Documents/Taxes", "Downloads", ".ssh" }) Directory.CreateDirectory(Path.Combine(home, d));
                foreach (var f in new[] { "Downloads/Budget 2026.pdf", "Documents/notes.txt", ".ssh/id_rsa", "Documents/passwords.kdbx" }) File.WriteAllText(Path.Combine(home, f), "x");
                File.CreateSymbolicLink(Path.Combine(home, "Documents", "out"), "/etc");
                bool Has(string p) => Path.Exists(Path.Combine(home, p));
                var files = new HomeFiles(home, p => { File.Move(p, Path.Combine(bin, Path.GetFileName(p))); return Task.FromResult(true); }, p => { File.Move(Path.Combine(bin, Path.GetFileName(p)), p); return Task.FromResult(true); });
                var memory = new ActionMemory();
                var talk = new FileTalk(new Local(files), memory);
                var dialog = new DesktopDialog(new ContextTests.PretendDesktop(), memory) { UndoFile = talk.UndoAsync };
                var now = new DateTime(2026, 12, 25, 21, 0, 0);
                string Say(string said) { now = now.AddSeconds(5); return (talk.HandleAsync(said, now, default).Result ?? dialog.HandleAsync(said, now, default).Result)?.Say ?? ""; }
                t.Equal("Budget 2026.pdf is in Downloads.", Say("find the file budget"));
                t.Equal("Budget 2026.pdf is in Documents/Taxes now.", Say("move the file budget 2026 to the taxes folder"));
                t.True(Has("Documents/Taxes/Budget 2026.pdf") && !Has("Downloads/Budget 2026.pdf"));
                Say("undo that");
                t.True(Has("Downloads/Budget 2026.pdf"));
                t.Equal("notes.txt is called ideas.txt now.", Say("rename notes.txt to ideas"));
                t.Equal("Shall I move ideas.txt to the trash?", Say("delete ideas.txt"));
                t.True(Has("Documents/ideas.txt"), "not before a yes");
                t.Equal("ideas.txt is in the trash.", Say("yes"));
                t.False(Has("Documents/ideas.txt"));
                t.Contains("is back in Documents", Say("undo that"));
                t.True(Has("Documents/ideas.txt"));
                t.Equal("Made the folder Trips in Desktop.", Say("create a folder called Trips on the desktop"));
                t.Contains("already something called", Say("create a folder called Trips on the desktop"));
                // What it never touches.
                foreach (var said in new[] { "delete the file passwords", "move the file id_rsa to desktop", "delete the folder out", "delete the folder documents", "rename ideas.txt to ../../x" })
                {
                    var reply = Say(said);
                    if (reply.EndsWith('?')) reply = Say("yes");
                    t.True(reply.Contains("left it alone") || reply.Contains("can't find") || reply.Contains("isn't a name"), $"{said} => {reply}");
                }
                t.True(Has("Documents/passwords.kdbx") && Has(".ssh/id_rsa") && Has("Documents/ideas.txt") && Directory.Exists("/etc"));
                t.Null(FileOrders.Parse("move firefox to the left"));
                t.Null(FileOrders.Parse("put files on the left"));
                t.Null(FileOrders.Parse("open firefox"));
                t.Null(FileOrders.Parse("delete my programming layout"));
            }
            finally { Directory.Delete(home, true); Directory.Delete(bin, true); }
        });

        t.Test("screen: tesseract's table comes out as lines with their place", () =>
        {
            var page = new ScreenReading("Firefox", "News", [new("0/1", "button", "Reload", null, true), new("0/2", "document web", "News"), new("0/2/1", "paragraph", "Second.", new(0, 90, 9, 9)), new("0/2/0", "heading", "First", new(0, 10, 9, 9))]);
            t.Equal("Firefox: News\nFirst\nSecond.", ScreenSpeech.Text(page, 999));
            const string tsv = "level\tpage\tblock\tpar\tline\tword\tleft\ttop\twidth\theight\tconf\ttext\n5\t1\t1\t1\t1\t1\t100\t50\t40\t20\t96.1\tSign\n5\t1\t1\t1\t1\t2\t150\t50\t20\t22\t91\tin\n5\t1\t1\t1\t2\t1\t10\t90\t9\t9\t12\t@#\n";
            var lines = OcrLines.Read(tsv);
            t.Equal(1, lines.Count);
            t.Equal("Sign in", lines[0].Name);
            t.Equal(new Box(100, 50, 70, 22), lines[0].At);
        });
    }

    private sealed class Local(HomeFiles files) : IFiles
    {
        public Task<FileOutcome> FileAsync(FileOrder order, bool back, CancellationToken ct) => back ? Task.FromResult(files.MoveBack(order.Name, order.To)) : files.DoAsync(order, ct);
    }
}
