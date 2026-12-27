using System.Text.Json;
using Jarvis.Core.Home;
using Jarvis.Core.Server;

namespace Jarvis.Core.Devices;

/// <summary>What he set for a device in the app, whichever kind it is. By the app's own id: "computer:server1", "tv:android", "camera:here:user", "home:desk-lamp".</summary>
public sealed record DeviceCard
{
    public string Icon { get; init; } = "";
    public string Room { get; init; } = "";
    /// <summary>His name for something that has no place of its own for one (a camera on a cable).</summary>
    public string Name { get; init; } = "";
    /// <summary>What JARVIS may not do with it.</summary>
    public IReadOnlyList<string> Denied { get; init; } = [];
}

/// <summary>data/registry.json. The answer to "may this be done here?" comes from here for his voice, the app, routines and the model alike.</summary>
public sealed class DeviceCards(string? file)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DeviceCard> _all = Read(file) ?? [];
    /// <summary>The file can't be read: what he forbade isn't known, so he should hear of it.</summary>
    public bool Unreadable { get; } = Read(file) is null;

    private static Dictionary<string, DeviceCard>? Read(string? file)
    {
        try { return file is not null && File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, DeviceCard>>(File.ReadAllText(file), Options) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public DeviceCard Of(string id) { lock (_lock) return _all.GetValueOrDefault(id, new()); }
    public bool Allowed(string id, string permission) => !Of(id).Denied.Contains(permission);
    public IReadOnlyList<string> Rooms { get { lock (_lock) return [.. _all.Values.Select(c => c.Room).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)]; } }

    public void Set(string id, Func<DeviceCard, DeviceCard> change)
    {
        lock (_lock)
        {
            _all[id] = change(_all.GetValueOrDefault(id, new()));
            Save();
        }
    }

    public void Forget(string id) { lock (_lock) if (_all.Remove(id)) Save(); }
    /// <summary>A machine is known under another id now; what he forbade there still holds.</summary>
    public void Move(string from, string to) { lock (_lock) if (from != to && _all.Remove(from, out var c)) { _all[to] = c; Save(); } }

    private void Save()
    {
        if (file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_all, Options));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}

/// <summary>What one order to a computer's agent needs, and what that's called in the app.</summary>
public static class AgentRights
{
    public const string Update = "update", Asks = "ask_first";

    public static readonly IReadOnlyList<(string Id, string Name, string Detail)> All =
    [
        (AgentAbility.Windows, "Apps and windows", "Open, switch to and close them"), (AgentAbility.Place, "Place windows", "Move and resize them"), (AgentAbility.Workspaces, "Workspaces", ""), (AgentAbility.Input, "Mouse and keyboard", "Click, scroll, type and press keys, also by your touch in the app"),
        (AgentAbility.Live, "See its screen", "Pictures of the screen and the live view"), (AgentAbility.ReadScreen, "Read what's on the screen", "Buttons and text, to press the right one"), (AgentAbility.Clipboard, "Clipboard", ""), (AgentAbility.Sound, "Volume and sound output", ""), (AgentAbility.Media, "Play and pause", ""),
        (AgentAbility.Files, "Files and folders", "Find, open, move and make them"), (AgentAbility.Web, "Browser", "Open pages, search, tabs"), (AgentAbility.Commands, "Run commands", "Each one asks first"), (AgentAbility.Power, "Restart, sleep and shut down", "Each time asks first"), (AgentAbility.Cameras, "Its cameras", "Only if they were allowed when the agent was installed"), (AgentAbility.Health, "Measure its health", "Processor, memory, disks"), (Update, "Update the agent", "After your yes, from Server 2"),
    ];

    /// <summary>Null: always allowed (how it is, his emergency stop, a notice).</summary>
    public static string? Of(string path, string kind = "", string source = "") => path switch
    {
        "/desktop/state" or "/desktop/windows" => AgentAbility.Windows, "/desktop/read" => AgentAbility.ReadScreen, "/desktop/capture" => AgentAbility.Live, "/desktop/input" => AgentAbility.Input, "/desktop/files" or "/desktop/folder" => AgentAbility.Files,
        "/desktop/run" => AgentAbility.Commands, "/desktop/power" => AgentAbility.Power, "/desktop/health" => AgentAbility.Health, "/desktop/update" => Update,
        "/desktop/watch" or "/desktop/stream" => source.StartsWith("camera", StringComparison.Ordinal) ? AgentAbility.Cameras : AgentAbility.Live,
        "/desktop/do" => !Enum.TryParse<DesktopKind>(kind, true, out var k) ? AgentAbility.Windows : k switch
        {
            DesktopKind.PlayPause or DesktopKind.Play or DesktopKind.Pause or DesktopKind.Next or DesktopKind.Previous => AgentAbility.Media,
            DesktopKind.VolumeUp or DesktopKind.VolumeDown or DesktopKind.VolumeSet or DesktopKind.Mute or DesktopKind.Unmute or DesktopKind.ListSound or DesktopKind.SetSound => AgentAbility.Sound,
            DesktopKind.Type or DesktopKind.Press or DesktopKind.ScrollUp or DesktopKind.ScrollDown or DesktopKind.ScrollLeft or DesktopKind.ScrollRight or DesktopKind.Click or DesktopKind.DoubleClick or DesktopKind.RightClick or DesktopKind.Drag => AgentAbility.Input,
            DesktopKind.Screenshot => AgentAbility.Live, DesktopKind.ReadScreen => AgentAbility.ReadScreen, DesktopKind.ReadClipboard or DesktopKind.SetClipboard => AgentAbility.Clipboard,
            DesktopKind.Place or DesktopKind.Arrange or DesktopKind.MoveTo or DesktopKind.SaveLayout or DesktopKind.RestoreLayout or DesktopKind.ForgetLayout or DesktopKind.ListLayouts or DesktopKind.AllBack => AgentAbility.Place,
            DesktopKind.ToWorkspace or DesktopKind.Workspace => AgentAbility.Workspaces, DesktopKind.Browser or DesktopKind.OpenUrl => AgentAbility.Web, _ => AgentAbility.Windows,
        },
        _ => null,
    };

    public static string NameOf(string id) => All.FirstOrDefault(a => a.Id == id).Name ?? id;
    /// <summary>What he hears when he forbade it himself.</summary>
    public static string No(string computer, string id) => $"You turned off \"{NameOf(id)}\" for {computer} in the app, so I leave that alone.";
}
