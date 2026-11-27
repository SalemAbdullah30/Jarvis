using Jarvis.Core.Everyday;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>Quick launch: pinned apps by number or name, saved in the data folder. Launching uses the same finder as "open X".</summary>
internal sealed partial class JarvisApp
{
    private QuickLaunchList? _quickLaunch;

    private QuickLaunchList QuickLaunch => _quickLaunch ??= QuickLaunchList.FromJson(ReadQuickLaunchFile());

    private string QuickLaunchPath => Path.Combine(_paths.Data, "quick-launch.json");

    private string? ReadQuickLaunchFile()
    {
        try { return File.Exists(QuickLaunchPath) ? File.ReadAllText(QuickLaunchPath) : null; }
        catch (IOException) { return null; }
    }

    private void SaveQuickLaunch()
    {
        try
        {
            Directory.CreateDirectory(_paths.Data);
            File.WriteAllText(QuickLaunchPath, QuickLaunch.Json());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write($"Quick launch: couldn't save ({ex.Message}).");
        }
    }

    private void RegisterQuickLaunchTools(ToolRegistry r)
    {
        r.Add(new ToolSpec("quick_launch_pin", "Pin an app to the quick launch list, so he can launch it by number or name.",
            [new ToolParam("name", "string", "The app's name as he says it, e.g. \"Spotify\".")], Risk.Change,
            (a, _) =>
            {
                var name = a.Text("name") ?? "";
                var result = QuickLaunch.Pin(name);
                if (result == QuickLaunchList.PinResult.Added) SaveQuickLaunch();
                var at = QuickLaunch.Names.ToList().FindIndex(n => n.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) + 1;
                return Task.FromResult(result switch
                {
                    QuickLaunchList.PinResult.Added => ToolResult.Done($"Pinned {name.Trim()} as number {at}.", $"Pinned {name.Trim()}."),
                    QuickLaunchList.PinResult.AlreadyPinned => ToolResult.Done($"{name.Trim()} is already pinned.", $"{name.Trim()} is already on your quick launch."),
                    QuickLaunchList.PinResult.Full => ToolResult.Fail($"Quick launch is full ({QuickLaunchList.Max}). Unpin one first."),
                    _ => ToolResult.Fail("Which app should I pin?"),
                });
            }));

        r.Add(new ToolSpec("quick_launch_unpin", "Take an app off the quick launch list.",
            [new ToolParam("name", "string", "The pinned app's name, or part of it.")], Risk.Change,
            (a, _) =>
            {
                var name = a.Text("name") ?? "";
                if (!QuickLaunch.Unpin(name)) return Task.FromResult(ToolResult.Fail($"{name.Trim()} isn't on your quick launch."));
                SaveQuickLaunch();
                return Task.FromResult(ToolResult.Done($"Unpinned {name.Trim()}.", $"Taken {name.Trim()} off your quick launch."));
            }));

        r.Add(new ToolSpec("quick_launch_list", "The apps on the quick launch list, numbered.", [], Risk.Read,
            (_, _) =>
            {
                var lines = QuickLaunch.Lines();
                if (lines.Count == 0) return Task.FromResult(ToolResult.Done("Nothing pinned yet.", "Nothing is pinned yet. Say pin Spotify to my quick launch."));
                return Task.FromResult(ToolResult.Done(string.Join("\n", lines), $"You have {lines.Count} pinned: {string.Join(", ", QuickLaunch.Names)}."));
            }));

        r.Add(new ToolSpec("quick_launch_open", "Launch an app from the quick launch list, by number (\"two\") or name.",
            [new ToolParam("item", "string", "A number, a position like \"second\", or the pinned name.")], Risk.Change,
            (a, _) =>
            {
                var item = a.Text("item") ?? "";
                var name = QuickLaunch.Find(item);
                if (name is null) return Task.FromResult(ToolResult.Fail($"I don't have \"{item.Trim()}\" pinned. Say what's in my quick launch."));
                var (ok, message, say) = _pc!.OpenAppOrGame(name);
                return Task.FromResult(ok ? ToolResult.Done(message, say ?? $"Opening {name}.") : ToolResult.Fail(message));
            }, QuickAction: true));
    }
}
