using System.Globalization;

namespace Jarvis.Core.Desktop;

/// <summary>Sizes as people say them: 1.4 GB, 820 MB.</summary>
public static class Sizes
{
    public static string Human(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} bytes" : value.ToString(value >= 100 ? "0" : value >= 10 ? "0.#" : "0.##", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>Everything (es.exe) arguments for the biggest files, optionally inside one folder.</summary>
    public static IReadOnlyList<string> BiggestFilesArguments(string? folder, int count)
    {
        var args = new List<string> { "-n", Math.Clamp(count, 1, 25).ToString(CultureInfo.InvariantCulture), "-sort", "size", "-sort-descending", "file:" };
        if (!string.IsNullOrWhiteSpace(folder)) { args.Add("-path"); args.Add(folder); }
        return args;
    }
}
