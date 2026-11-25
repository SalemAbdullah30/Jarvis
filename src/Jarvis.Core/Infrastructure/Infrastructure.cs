using System.Buffers.Binary;
using System.Globalization;

namespace Jarvis.Core.Infrastructure;

/// <summary>Finds the JARVIS folder (the one holding config/jarvis.json) from wherever the exe runs.</summary>
public sealed record AppPaths(string Root)
{
    public string ConfigFile => Path.Combine(Root, "config", "jarvis.json");
    public string UserSettingsFile => Path.Combine(Root, "config", "user-settings.json");
    public string HudFolder => Path.Combine(Root, "hud");
    public string Logs => Path.Combine(Root, "logs");
    public string Data => Path.Combine(Root, "data");
    public string Recordings => Path.Combine(Data, "recordings");
    public string PersonaFile => Path.Combine(Root, "config", "persona.md");

    /// <summary>A config path: absolute as given, otherwise relative to the Jarvis folder.</summary>
    public string Resolve(string path)
    {
        var normalized = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(path) || (path.Length > 2 && path[1] == ':') ? path : Path.Combine(Root, normalized);
    }

    public static AppPaths Find(string startDirectory)
    {
        var dir = new DirectoryInfo(startDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "config", "jarvis.json"))) return new AppPaths(dir.FullName);
        }
        return new AppPaths(startDirectory);
    }
}

/// <summary>One plain-text log file per day in logs/. Safe to call from any thread.</summary>
public sealed class EventLog(string folder)
{
    private readonly Lock _lock = new();

    public string FileFor(DateTime day) => Path.Combine(folder, $"jarvis-{day:yyyy-MM-dd}.log");

    public void Write(string message)
    {
        var now = DateTime.Now;
        var line = $"{now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  {message}{Environment.NewLine}";
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(FileFor(now), line);
            }
            catch (IOException)
            {
                // Logging must never take JARVIS down.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

public enum OrbState { Ready, Listening, Thinking, Paused, Gaming }

/// <summary>
/// Draws the tray orb as an icon resource (BITMAPINFOHEADER + 32-bit BGRA pixels + AND mask),
/// the format CreateIconFromResourceEx accepts. No image files to ship.
/// </summary>
public static class OrbIcon
{
    public static byte[] Build(int size, OrbState state)
    {
        size = Math.Clamp(size, 16, 256);
        var (r, g, b) = state switch
        {
            OrbState.Listening => (255, 96, 48),
            OrbState.Thinking => (255, 200, 60),
            OrbState.Paused => (140, 140, 150),
            OrbState.Gaming => (120, 110, 255),
            _ => (40, 200, 255),
        };
        var maskRow = (size + 31) / 32 * 4;
        var pixels = size * size * 4;
        var bytes = new byte[40 + pixels + maskRow * size];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, 40);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], size);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], size * 2); // colour + mask
        BinaryPrimitives.WriteInt16LittleEndian(span[12..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[14..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(span[20..], pixels + maskRow * size);

        var c = (size - 1) / 2.0;
        var ringOuter = size * 0.47;
        var ringInner = size * 0.36;
        var core = size * 0.22;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var d = Math.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                var ring = Coverage(d, ringInner, ringOuter);
                var glow = Math.Clamp(1 - d / (core * 1.6), 0, 1);
                var alpha = Math.Max(ring, glow);
                var bright = d < core ? 1.0 : 0.85;
                var at = 40 + ((size - 1 - y) * size + x) * 4; // rows are stored bottom-up
                bytes[at] = (byte)(b * bright);
                bytes[at + 1] = (byte)(g * bright);
                bytes[at + 2] = (byte)(r * bright);
                bytes[at + 3] = (byte)(alpha * 255);
            }
        }
        return bytes;
    }

    private static double Coverage(double d, double inner, double outer)
    {
        var edgeIn = Math.Clamp(d - inner + 0.5, 0, 1);
        var edgeOut = Math.Clamp(outer - d + 0.5, 0, 1);
        return Math.Min(edgeIn, edgeOut);
    }
}

/// <summary>Audit trail: every tool JARVIS runs, with its arguments and real outcome, in logs/actions-*.jsonl.</summary>
public sealed class ActionLog(string folder)
{
    private readonly Lock _lock = new();

    public string FileFor(DateTime day) => Path.Combine(folder, $"actions-{day:yyyy-MM-dd}.jsonl");

    public void Write(string tool, System.Text.Json.Nodes.JsonObject arguments, bool ok, string message)
    {
        var now = DateTime.Now;
        var entry = new System.Text.Json.Nodes.JsonObject
        {
            ["time"] = now.ToString("O", CultureInfo.InvariantCulture),
            ["tool"] = tool,
            ["args"] = arguments.DeepClone(),
            ["ok"] = ok,
            ["result"] = message.Length > 2000 ? message[..2000] : message,
        };
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(FileFor(now), entry.ToJsonString() + Environment.NewLine);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
