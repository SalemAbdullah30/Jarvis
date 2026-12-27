using System.Text.Json.Nodes;
using Jarvis.Core.Server;
using Jarvis.Core.Tools;

namespace Jarvis.Server;

/// <summary>The model's tools on the server: the Ubuntu desktop, and the Docker containers (read only). No commands: a model never gets a shell.</summary>
internal static class DesktopTools
{
    public static JsonArray Specs()
    {
        static JsonObject Tool(string name, string description, JsonObject properties, params string[] required) => new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = Jarvis.Core.Config.Owner.Fill(description),
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object", ["properties"] = properties,
                    ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
                },
            },
        };
        static JsonObject Prop(string type, string description, IEnumerable<string>? choices = null)
        {
            var p = new JsonObject { ["type"] = type, ["description"] = description };
            if (choices is not null) p["enum"] = new JsonArray(choices.Select(c => (JsonNode)c).ToArray());
            return p;
        }
        return
        [
            Tool("desktop", "Do one thing on the Ubuntu desktop shown on the TV: open, close or switch to an app, change a window " +
                "(fullscreen, exit_fullscreen, minimize, maximize, restore), control what's playing (play, pause, play_pause, next, previous), " +
                "the volume (volume_up, volume_down, volume_set with value 0-100, mute, unmute), type text or press keys into the window in front, " +
                "scroll, list_windows, or take a screenshot. place moves a window (value: left, right, top, bottom, top left, middle); side_by_side puts two next to each other; " +
                "put_everything_back undoes all moves; click presses a button by its label; browser takes value new_tab, close_tab, next_tab, back or reload. Call it once per step; for several steps call it several times.",
                new JsonObject
                {
                    ["action"] = Prop("string", "What to do.", DesktopToolActions.Names.Keys),
                    ["target"] = Prop("string", "The app or window, by name or title (\"firefox\", \"jellyfin\"), or \"this\" for the window in front. Empty when not needed."),
                    ["value"] = Prop("string", "For volume_set the level 0-100; for type the exact text; for press the keys, like \"ctrl+t\" or \"f11\"."),
                }, "action"),
            Tool("containers", "List the Docker containers on this server with their status (read only). Use it for questions about services, " +
                "WCS, KuwaitGates, Resumes Flow, Jellyfin, Ollama and the rest.", new JsonObject()),
        ];
    }

    /// <summary>What he registered in his house: only what a driver can do, and only one thing at a time. The switches he turned off in the app hold here too.</summary>
    public static JsonObject House() => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = "house", ["description"] = "Switch one of his smart lights, plugs or speakers, or ask how it is. Use the exact name of a device or a room from the list you were given.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "object", ["required"] = new JsonArray("device", "action"),
                ["properties"] = new JsonObject
                {
                    ["device"] = new JsonObject { ["type"] = "string", ["description"] = "The name of the device or the room." },
                    ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. HomeDevices.Actions.Select(a => (JsonNode)a)]) },
                    ["value"] = new JsonObject { ["type"] = "string", ["description"] = "For level and volume 0-100; for color its name, like blue or warm white." },
                },
            },
        },
    };

    /// <summary>Runs a desktop or containers call and says what happened, for the model.</summary>
    public static async Task<string> RunAsync(string name, ToolArgs args, DesktopLink desktop, DesktopDialog dialog, string request, CancellationToken ct)
    {
        switch (name)
        {
            case "desktop":
                if (DesktopToolActions.Command(args.Text("action"), args.Text("target"), args.Text("value")) is not { } command)
                    return $"\"{args.Text("action")}\" isn't a desktop action. Use one of: {string.Join(", ", DesktopToolActions.Names.Keys)}.";
                if (command.Kind == DesktopKind.ListWindows) return await desktop.WindowsTextAsync(ct).ConfigureAwait(false);
                var done = await dialog.ToolAsync(command, request, DateTime.Now, ct).ConfigureAwait(false);
                return done.Say.EndsWith('?') ? $"Not done yet. Ask him: {done.Say}" : done.Ok ? $"Done: {done.Say}" : $"Failed: {done.Say}";
            case "containers":
                var run = await desktop.RunAsync("docker ps -a --format '{{.Names}}: {{.Status}}'", ct).ConfigureAwait(false);
                return run is not { } r ? desktop.Away : r.Exit == 0 ? (r.Output.Length > 0 ? r.Output : "No containers.") : $"docker failed: {r.Output}";
            default:
                return $"There's no tool called {name}.";
        }
    }
}
