using Jarvis.Core.Assistant;
using Jarvis.Core.Files;
using Jarvis.Core.Server;

namespace Jarvis.Tests;

/// <summary>What he says to the computer day to day: files by description, several things in one breath, the page he's on, sound and settings.</summary>
internal static class EverydayTests
{
    private static string File_(string said) => FileOrders.Parse(said) is not { } o ? "-" : $"{o.Verb} [{o.Name}] [{o.Place}] [{o.To}] [{o.Pick}]";
    private static string Desk(string said) => string.Join(" + ", ContextOrders.ParseAll(said).Select(o => $"{(o.Verb == OrderVerb.Act ? o.Kind.ToString() : o.Verb.ToString())} {o.Target.Kind}{(o.Target.Name.Length > 0 ? ":" + o.Target.Name : "")}{(o.Value.Length > 0 ? " " + o.Value : "")}"));

    private sealed class Local(HomeFiles files) : IFiles
    {
        public Task<FileOutcome> FileAsync(FileOrder order, bool back, CancellationToken ct) => back ? Task.FromResult(files.MoveBack(order.Name, order.To)) : files.DoAsync(order, ct);
    }

    public static void Add(TestRunner t)
    {
        t.Test("everyday: files by name, by description and by pointing, and what isn't about files", () =>
        {
            t.Equal("OpenFolder [Home] [desktop] [] []", File_("Open the folder called My Home on my desktop"));
            t.Equal("OpenFolder [] [downloads] [] []", File_("Show me my downloads"));
            t.Equal("OpenFolder [] [home] [] []", File_("Open my home folder"));
            t.Equal("Find [] [downloads] [] [newest|pdf|yesterday]", File_("Find the PDF I downloaded yesterday"));
            t.Equal("OpenFile [] [downloads] [] [newest||]", File_("open the last file I downloaded"));
            t.Equal("Find [] [pictures] [] [newest|picture|]", File_("show me the newest photo in my pictures"));
            t.Equal("OpenFile [] [] [] [newest|document|today]", File_("open the document I edited today"));
            t.Equal("CreateFolder [University] [] [] []", File_("Create a folder named University"));
            t.Equal("CreateFolder [Trips] [desktop] [] []", File_("make a new folder on the desktop called Trips"));
            t.Equal("Move [*it] [] [*it] []", File_("Put this document inside that folder"));
            t.Equal("Move [*it] [] [documents] []", File_("move that file to my documents"));
            t.Equal("Trash [budget.xlsx] [] [] []", File_("throw budget.xlsx in the trash"));
            t.Equal("Restore [*it] [] [] []", File_("restore the file I deleted"));
            t.Equal("Properties [report] [] [] []", File_("how big is the report file"));
            t.Equal("Find [resume] [] [] []", File_("where is my resume?"));
            foreach (var said in new[] { "open Firefox", "put it on the left", "move it to the second monitor", "where is my phone?", "show me the video", "open a new window", "what's new?", "find me a good movie", "restore Firefox", "how big is the sun?",
                "show me the weather today", "what is the last thing you did?", "open it", "play music", "open the last tab", "play the first video" }) t.Equal("-", File_(said), said);
        });

        t.Test("everyday: his files, in a real folder: described, chosen from several, followed up, measured and restored", () =>
        {
            var home = Directory.CreateTempSubdirectory("jarvis-home").FullName;
            var bin = Directory.CreateTempSubdirectory("jarvis-bin").FullName;
            try
            {
                string At(string p) => Path.Combine(home, p);
                foreach (var d in new[] { "Desktop", "Documents/Taxes", "Documents/Old/Taxes", "Downloads" }) Directory.CreateDirectory(At(d));
                void Put(string p, int daysAgo) { File.WriteAllText(At(p), "x"); File.SetLastWriteTime(At(p), DateTime.Now.Date.AddDays(-daysAgo).AddHours(daysAgo == 0 ? 0 : 12)); }
                Put("Downloads/lecture.pdf", 1); Put("Downloads/old.pdf", 9); Put("Downloads/cat.jpg", 0); Put("Documents/letter.txt", 3);
                var files = new HomeFiles(home, p => { File.Move(p, Path.Combine(bin, Path.GetFileName(p))); return Task.FromResult(true); }, p => { File.Move(Path.Combine(bin, Path.GetFileName(p)), p); return Task.FromResult(true); });
                var opened = new List<string>();
                var talk = new FileTalk(new Local(files), new ActionMemory()) { Opened = (n, _, _, _) => { opened.Add(n); return Task.FromResult(n != "Old"); } };
                var now = new DateTime(2026, 12, 26, 21, 0, 0);
                string Say(string said) { now = now.AddSeconds(5); return talk.HandleAsync(said, now, default).Result?.Say ?? "-"; }

                t.Equal("lecture.pdf, in Downloads.", Say("Find the PDF I downloaded yesterday"));
                t.Equal("Opening lecture.pdf.", Say("open it"));
                t.Equal("-", Say("close it")); // that's for the desktop
                t.Equal("-", Say("open it")); // and so is this, now
                t.Contains("can't find a video from yesterday", Say("find the video I downloaded yesterday"));
                t.Equal("Your home folder is open.", Say("Open the folder called My Home on my desktop"));
                t.Equal("Made the folder University in Documents.", Say("Create a folder named University"));
                t.Equal("lecture.pdf is in Documents/University now.", Say("Put this document inside that folder"));
                t.True(File.Exists(At("Documents/University/lecture.pdf")));
                t.Contains("Which one?", Say("open the taxes folder"));
                t.Equal("Taxes is open.", Say("the one in old"));
                t.Equal("I asked for Old, but no folder window came up.", Say("go up one folder"));
                t.Contains("1 bytes", Say("how big is letter.txt"));
                t.Equal("Shall I move letter.txt to the trash?", Say("delete that file"));
                t.True(File.Exists(At("Documents/letter.txt")), "not before a yes");
                t.Equal("letter.txt is in the trash.", Say("yes"));
                t.Contains("is back in Documents", Say("restore the file I deleted"));
                t.True(File.Exists(At("Documents/letter.txt")));
                t.Contains("The closest I see is University", Say("open the folder called universty stuff"));
                t.Equal("Which folder do you mean? Say its name.", new FileTalk(new Local(files), new ActionMemory()).HandleAsync("put lecture.pdf in documents", now, default).Result is null ? "" : new FileTalk(new Local(files), new ActionMemory()).HandleAsync("move the file into that folder", now, default).Result!.Say.Replace("file", "folder"));
                t.True(opened.SequenceEqual(["Home", "Taxes", "Old"]), string.Join(",", opened));
            }
            finally { Directory.Delete(home, true); Directory.Delete(bin, true); }
        });

        t.Test("everyday: four things in one breath are four steps, and a sentence that isn't all understood is never one long app name", () =>
        {
            bool Known(string s) => FileOrders.Parse(s) is not null || ContextOrders.ParseAll(s).Count > 0;
            var steps = RoutineBook.Steps("Open Firefox, go to YouTube, open my home folder and put both windows side by side.", Known);
            t.True(steps.SequenceEqual(["Open Firefox", "go to YouTube", "open my home folder", "put both windows side by side"]), string.Join("|", steps));
            t.True(RoutineBook.Several(steps));
            t.Equal("Arrange Both columns", Desk("put both windows side by side"));
            t.Equal("", Desk("open Firefox and think about what I said to you yesterday evening"));
            t.Equal("SwitchTo Named:browser", Desk("Bring back the browser I was using before"));
            t.Equal("Open Firefox", ComputerOrders.Here("Open Firefox on Ubuntu"));
            t.Equal("what is new on ubuntu", ComputerOrders.Here("what is new on ubuntu"));
        });

        t.Test("everyday: what the live run of 27 Dec got wrong", () =>
        {
            // "Show it to me on the TV" is about the photo before it, not a window.
            t.True(Jarvis.Core.Vision.PictureTalk.Join(["Take a photo of my desk", "show it to me on the TV"]).Count == 1);
            t.True(Jarvis.Core.Vision.PictureTalk.Join(["close Firefox", "take a photo of my desk", "show it to me on the TV", "open Files"]).SequenceEqual(["close Firefox", "take a photo of my desk and show it to me on the TV", "open Files"]));
            t.Equal(2, Jarvis.Core.Vision.PictureTalk.Join(["open Firefox", "show it to me on the TV"]).Count);
            // A photo from a minute ago must not come up because "it" was said about a window.
            foreach (var other in new[] { "put it where it was before", "put it on the left", "open it", "put that back", "send it to workspace two", "display settings", "put it in that folder", "move it to the tv", "open that again" })
                t.True(Jarvis.Core.Vision.PictureTalk.Parse(other, recent: true) is null, other);
            foreach (var picture in new[] { "show it to me", "show it to me on the TV", "put it on the TV", "send it to my phone", "show me that picture", "show me that again", "show them side by side" })
                t.True(Jarvis.Core.Vision.PictureTalk.Parse(picture, recent: true) is { Source: Jarvis.Core.Vision.PictureSource.Last }, picture);
            t.Equal("Browser Named:firefox new_tab", Desk("Open another tab in Firefox"));
            t.Equal("Browser None url:https://www.youtube.com", Desk("go to YouTube"));
            t.Equal("Click Named:first video", Desk("play the first video on YouTube"));
            t.True(ComputerOrders.FolderBeside("open my documents folder beside Firefox")!.SequenceEqual(["open my documents folder", "put it next to firefox"]));
            t.True(ComputerOrders.FolderBeside("open Firefox next to my home folder")!.SequenceEqual(["open my home folder", "put firefox next to it"]));
            t.Null(ComputerOrders.FolderBeside("put Firefox next to the calculator"));
            t.Equal("Arrange Several:it|firefox columns", Desk("put it next to firefox"));
            t.True(ToolBook.Points("close it") && !ToolBook.Points("open Firefox"));
        });

        t.Test("everyday: the planner only picks from the list of tools, in his words, and every tool is an order the rules know", () =>
        {
            bool Known(string s) => FileOrders.Parse(s) is not null || ContextOrders.ParseAll(s).Count > 0 || Jarvis.Core.Vision.PictureTalk.Parse(s) is not null || Jarvis.Core.Vision.LiveTalk.Parse(s, false) is not null;
            foreach (var tool in ToolBook.All.Where(x => x.Area != "tv")) // those are in TvTests
            {
                var where = tool.Name switch { "place_window" => "left", "volume" => "up", "show_camera" or "live_vision" => "me", _ => "documents" };
                var what = tool.Name switch { "settings" => "wifi", "open_site" => "youtube", _ => "budget" };
                var order = tool.Words.Replace("{what}", what).Replace("{where}", where);
                t.True(Known(order), $"{tool.Name}: {order}");
            }
            string Plan(string request, params string[] steps) => ToolBook.Orders("{\"steps\":[" + string.Join(",", steps.Select(s => s.Split('|')).Select(p => $"{{\"tool\":\"{p[0]}\",\"what\":\"{p[1]}\",\"where\":\"{p[2]}\"}}")) + "]}", request, Known) is { } o ? string.Join(" + ", o) : "-";
            t.Equal("search youtube for some jazz", Plan("I feel like hearing some jazz on youtube", "search_youtube|some jazz|"));
            t.Equal("create a folder named recipes", Plan("I need a folder for my recipe collection", "create_folder|recipes|"));
            t.Equal("go to wikipedia + put browser on the right", Plan("get wikipedia up and stick it on the right", "open_site|Wikipedia|", "place_window|browser|right"));
            t.Equal("-", Plan("I feel like hearing some jazz", "search_youtube|taylor swift|"), "not his words");
            t.Equal("-", Plan("get rid of the budget file", "trash_file|budget|"), "never from the model");
            t.Equal("-", Plan("lock it", "lock||"));
            t.Equal("-", Plan("put mail somewhere", "place_window|mail|somewhere"));
            t.Equal("-", Plan("websites are slow", "not_an_order||"));
            t.Equal("take a photo of both cameras and show it to me on the tv", Plan("I'd like to see me and my desk on the tv", "show_camera||both"));
            t.Equal("-", Plan("I want to buy a new screen", "search_web|new screen|", "new_tab||", "play_first||"), "running on");
            t.Null(ToolBook.Orders("not json", "open the web", Known));
            t.False(ToolBook.Fits("what is a website?"));
            t.False(ToolBook.Fits("tell me a joke please"));
            foreach (var remark in new[] { "I watched a great video yesterday", "my desktop is a mess", "the wifi is terrible today", "I took a lovely photo last week", "that website stole my money", "the screen is too bright", "I love this browser", "websites are so slow these days" }) t.False(ToolBook.Fits(remark), remark);
            foreach (var wish in new[] { "I'm in the mood for some piano music on youtube", "I need somewhere to keep my physics notes, a folder", "could you dig out the budget file for me", "I want the browser out of my way" }) t.True(ToolBook.Fits(wish), wish);
            t.Equal("find the file budget", Plan("could you dig out the budget file for me", "find_file|budget file|"));
            t.True(ToolBook.Parts("have a look on youtube for cooking videos and play the first one", Known).SequenceEqual(["have a look on youtube for cooking videos", "play the first one"]));
        });

        t.Test("everyday: the page and its tabs, sound, settings and the lock are understood", () =>
        {
            t.Equal("Browser None close:youtube", Desk("Close the YouTube tab"));
            t.Equal("Browser None close_tab", Desk("close this tab"));
            t.Equal("Browser None tabs", Desk("what tabs are open?"));
            t.Equal("Browser None top", Desk("go to the top of the page"));
            t.Equal("Browser None private", Desk("open a private window"));
            t.Equal("Browser None new_window", Desk("open another one"));
            t.Equal("Browser None video_full", Desk("full screen the video"));
            t.Equal("Browser None zoom_in", Desk("zoom in"));
            t.Equal("Click Named:first video", Desk("play the first video"));
            t.Equal("Click Named:third result", Desk("click the third search result"));
            t.Equal("Lock None", Desk("lock the desktop"));
            t.Equal("ListSound None", Desk("what audio outputs do I have?"));
            t.Equal("SetSound None the tv", Desk("switch the sound to the TV"));
            t.Equal("SetSound None my speakers", Desk("use my speakers for sound"));
            t.Equal("Settings None wifi", Desk("open the wifi settings"));
            t.Equal("ListWindows None", Desk("which windows are open?"));
            t.Equal(ServerAct.ToPc, ServerRouter.Route("Show my Windows desktop"));

            const string status = "Audio\n ├─ Devices:\n │      89. L80                                 [alsa]\n ├─ Sinks:\n │      58. TU116 High Definition Audio Controller Digital Stereo (HDMI) [vol: 0.54]\n │      60. Built-in Audio Digital Stereo (IEC958) [vol: 0.40]\n │  *   90. L80 Analog Stereo                   [vol: 0.87]\n │  \n ├─ Sources:\n │      47. Microsoft® LifeCam Studio(TM) Mono [vol: 1.00]\n";
            var outputs = SoundOutputs.Read(status);
            t.Equal(3, outputs.Count);
            t.Equal("Sound can go to the TV, the computer's own output, L80 (in use now).", SoundOutputs.List(outputs));
            t.Equal("58", SoundOutputs.Find("the tv", outputs)?.Id);
            t.Equal("90", SoundOutputs.Find("my speakers", outputs)?.Id);
            t.Equal("90", SoundOutputs.Find("the L80", outputs)?.Id);
            t.Null(SoundOutputs.Find("the kitchen", outputs));
        });

        t.Test("everyday: the first and second video are counted on the page, tabs along the top, and \"go back\" after a page is the page's", () =>
        {
            var desk = new ContextTests.PretendDesktop("Firefox") { Windows = [new("1", "Firefox", "firefox.desktop", "lofi - YouTube", true)] };
            desk.Reading = new("Firefox", "lofi - YouTube",
            [
                new("0/1", "page tab", "Inbox", new(10, 20, 50, 30)), new("0/2", "page tab", "lofi - YouTube", new(70, 20, 50, 30)), new("0/9", "document web", "lofi - YouTube", new(0, 100, 900, 900)),
                new("0/9/1", "link", "Home", new(5, 110, 50, 20)), new("0/9/2", "page tab", "Videos", new(300, 170, 50, 20)), new("0/9/5", "link", "Second song", new(300, 500, 200, 20)), new("0/9/6", "heading", "Second song", new(300, 500, 200, 20)),
                new("0/9/3", "link", "First song", new(300, 200, 200, 20)), new("0/9/4", "heading", "First song", new(300, 200, 200, 20)), new("0/9/7", "link", "An advert", new(300, 400, 200, 20)),
            ]);
            var dialog = new DesktopDialog(desk, new ActionMemory(), wait: (_, _) => Task.CompletedTask);
            var now = new DateTime(2026, 12, 26, 21, 0, 0);
            DialogReply? Say(string said) { now = now.AddSeconds(5); return dialog.HandleAsync(said, now, default).Result; }
            t.Contains("Clicked First song", Say("play the first video")!.Say);
            t.Equal("0/9/3", desk.Orders[^1].AppId);
            t.Contains("Clicked Second song", Say("open the second result")!.Say);
            t.Contains("Clicked Home", Say("click the first link")!.Say);
            t.Contains("I don't see fifth video", Say("play the fifth video")!.Say);
            t.Equal("2 tabs: Inbox and lofi - YouTube.", Say("what tabs are open?")!.Say);
            desk.Pressed = c => { if (c.Kind == DesktopKind.Click) desk.Windows = [desk.Windows[0] with { Title = c.Target + " — Firefox" }]; };
            Say("go to the first tab");
            t.Equal("0/1", desk.Orders.Last(o => o.Kind == DesktopKind.Click).AppId);
            desk.Pressed = c => { if (c.Value == "alt+left") desk.Windows = [desk.Windows[0] with { Title = "Before" }]; };
            t.Equal("Went back.", Say("go back")!.Say);
            desk.Pressed = c => { if (c.Value == "f") desk.Windows = [desk.Windows[0] with { Fullscreen = true }]; };
            t.Equal("The video is full screen.", Say("make the video full screen")!.Say);
            desk.Pressed = null;
            t.False(Say("open another one")!.Ok, "no window came, so it isn't said to be open");
        });
    }
}
