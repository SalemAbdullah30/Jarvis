using System.Runtime.InteropServices;
using Jarvis.Core.Everyday;
using Jarvis.Core.Tools;

namespace Jarvis.App;

/// <summary>
/// Tier 3 of the everyday list: offline unit conversions, and a random wallpaper from Salem's pictures.
/// Draw on the screen is in JarvisApp.Markup.cs (it shares the markup window).
/// </summary>
internal sealed partial class JarvisApp
{
    private const uint SpiSetDeskWallpaper = 0x0014, SpifUpdateIniFile = 0x01, SpifSendChange = 0x02;
    private static readonly string[] WallpaperTypes = [".jpg", ".jpeg", ".png", ".bmp"];
    private string? _lastWallpaper;

    private void RegisterTier3Tools(ToolRegistry r)
    {
        r.Add(new ToolSpec("convert_units",
            "Convert between units, offline: lengths, weights, volumes, speeds and temperatures (5 miles to kilometres, 100 F in C). Plain arithmetic, no lookups.",
            [
                new ToolParam("value", "number", "The amount, e.g. 5."),
                new ToolParam("from", "string", "The unit it's in, e.g. miles, kg, F."),
                new ToolParam("to", "string", "The unit to convert to, e.g. km, pounds, C."),
            ], Risk.Read,
            (a, _) =>
            {
                var conversion = Units.Convert(a.Number("value") ?? 0, a.Text("from") ?? "", a.Text("to") ?? "");
                return Task.FromResult(conversion.Ok ? ToolResult.Done(conversion.Text, conversion.Text) : ToolResult.Fail(conversion.Text));
            }, QuickAction: true));

        r.Add(new ToolSpec("change_wallpaper",
            "Change the desktop wallpaper to a random picture from Salem's Pictures folder (not the one it just was). Nothing is deleted or moved.",
            [], Risk.Change,
            async (_, ct) => await Task.Run(ChangeWallpaper, ct).ConfigureAwait(false), QuickAction: true));
    }

    private ToolResult ChangeWallpaper()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        List<string> pictures;
        try
        {
            pictures = Directory.Exists(root)
                ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(f => WallpaperTypes.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .Take(3000).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Fail($"I couldn't read your Pictures folder ({ex.Message}).");
        }
        if (pictures.Count == 0) return ToolResult.Fail("I didn't find any pictures in your Pictures folder.");

        var choices = pictures.Where(p => p != _lastWallpaper).ToList();
        if (choices.Count == 0) choices = pictures;
        var pick = choices[Random.Shared.Next(choices.Count)];
        if (!SystemParametersInfoW(SpiSetDeskWallpaper, 0, pick, SpifUpdateIniFile | SpifSendChange))
            return ToolResult.Fail("Windows didn't let me change the wallpaper just now.");
        _lastWallpaper = pick;
        _log.Write($"Wallpaper: {Path.GetFileName(pick)}.");
        return ToolResult.Done($"Wallpaper is now {Path.GetFileName(pick)}.", "Done. New wallpaper.");
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoW(uint action, uint param, string path, uint flags);
}
