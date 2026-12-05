using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jarvis.Core.Desktop;

namespace Jarvis.Core.Screen;

/// <summary>A minimal PNG writer (RGB, no dependencies) for screenshots sent to the local vision model.</summary>
public static class Png
{
    private static readonly uint[] Crc = BuildCrc();

    /// <summary>bgra: 32-bit top-down rows. Downscales so the longer side is at most maxSide.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int maxSide = 1280)
    {
        var scale = Math.Min(1.0, maxSide / (double)Math.Max(width, height));
        var w = Math.Max(1, (int)(width * scale));
        var h = Math.Max(1, (int)(height * scale));
        var raw = new byte[h * (1 + w * 3)];
        for (var y = 0; y < h; y++)
        {
            var row = y * (1 + w * 3);
            raw[row] = 0; // filter: none
            var sy = Math.Min(height - 1, (int)(y / scale));
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Min(width - 1, (int)(x / scale));
                var s = (sy * width + sx) * 4;
                var d = row + 1 + x * 3;
                raw[d] = bgra[s + 2];
                raw[d + 1] = bgra[s + 1];
                raw[d + 2] = bgra[s];
            }
        }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) z.Write(raw);

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // colour type: RGB
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes) crc = Crc[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data) crc = Crc[(crc ^ b) & 0xFF] ^ (crc >> 8);
        Span<byte> c = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(c, crc ^ 0xFFFFFFFFu);
        s.Write(c);
    }

    private static uint[] BuildCrc()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}

/// <summary>Something on screen JARVIS can point at (from Windows UI Automation).</summary>
public sealed record UiElement(int Number, string Name, string Kind, ScreenRect Rect, bool CanDo);

public static partial class UiElements
{
    private static readonly Dictionary<int, string> Kinds = new()
    {
        [50000] = "button", [50002] = "checkbox", [50003] = "dropdown", [50004] = "text box", [50005] = "link",
        [50007] = "list item", [50011] = "menu item", [50013] = "option", [50019] = "tab", [50024] = "tree item",
        [50031] = "split button", [50015] = "slider", [50010] = "menu bar item",
    };

    public static string? Kind(int controlType) => Kinds.GetValueOrDefault(controlType);

    /// <summary>The kind, counting plain text too (50020) when looking for a named thing to point at, e.g. a game in Steam's list.</summary>
    public static string? Kind(int controlType, bool withText) =>
        withText && controlType == 50020 ? "text" : Kind(controlType);

    /// <summary>Visible, named, sensible-size elements; duplicates removed; numbered top-left to bottom-right.</summary>
    public static IReadOnlyList<UiElement> Tidy(IEnumerable<(string Name, int ControlType, ScreenRect Rect, bool CanDo)> raw, ScreenRect within, int max = 80, bool withText = false)
    {
        return raw
            .Where(e => Kind(e.ControlType, withText) is not null && !string.IsNullOrWhiteSpace(e.Name))
            .Where(e => e.Rect.Width >= 4 && e.Rect.Height >= 4 && e.Rect.Width < 4000)
            .Where(e => e.Rect.Left < within.Right && e.Rect.Right > within.Left && e.Rect.Top < within.Bottom && e.Rect.Bottom > within.Top)
            .GroupBy(e => (e.Name.Trim(), e.Rect))
            .Select(g => g.First())
            .OrderBy(e => e.Rect.Top / 12).ThenBy(e => e.Rect.Left)
            .Take(max)
            .Select((e, i) => new UiElement(i + 1, Short(e.Name.Trim()), Kind(e.ControlType, withText)!, e.Rect, e.CanDo))
            .ToList();
    }

    public static string Describe(IReadOnlyList<UiElement> elements, string window) =>
        elements.Count == 0
            ? $"No clickable controls were reported in \"{window}\"."
            : $"Controls in \"{window}\" (number, kind, name):\n" + string.Join("\n", elements.Select(e => $"{e.Number}. {e.Kind}: {e.Name}"));

    /// <summary>
    /// A name the way it's compared: lower case, letters and digits only, ™/® dropped, Roman numerals as digits
    /// ("Black Ops II" → "blackops2"), "World War" as "WW" (so "World War II" matches "WWII").
    /// </summary>
    public static string NameKey(string name)
    {
        var t = name.ToLowerInvariant().Replace("™", "").Replace("®", "").Replace("©", "");
        t = Regex.Replace(t, @"\b(viii|vii|vi|iv|ix|iii|ii)\b", m => m.Value switch
        {
            "ii" => "2", "iii" => "3", "iv" => "4", "vi" => "6", "vii" => "7", "viii" => "8", _ => "9",
        });
        t = Regex.Replace(t, @"\bworld\s+war\b", "ww");
        t = Regex.Replace(t, @"\bww(i{1,3})\b", m => "ww " + m.Groups[1].Value.Length); // "WWII" → "ww 2"
        return AppNames.Normalize(t);
    }

    /// <summary>The numbers in a name key, in order ("callofdutyblackops2zombies" → "2").</summary>
    private static string Digits(string key) => new(key.Where(char.IsAsciiDigit).ToArray());

    /// <summary>How well a spoken name fits an element's name (0 = not at all). Different numbers never match: Black Ops 2 isn't Black Ops 6.</summary>
    public static int NameScore(string spokenKey, string elementName)
    {
        var n = NameKey(elementName);
        if (spokenKey.Length == 0 || n.Length == 0) return 0;
        var sd = Digits(spokenKey);
        if (sd.Length > 0 && !Digits(n).Contains(sd, StringComparison.Ordinal)) return 0;
        if (n == spokenKey) return 100;
        // He said more than the name ("the game chained together" for "Chained Together")
        if (n.Length >= 6 && spokenKey.Contains(n, StringComparison.Ordinal)) return 85;
        if (spokenKey.Length >= 3 && n.StartsWith(spokenKey, StringComparison.Ordinal)) return 90;
        if (spokenKey.Length >= 4 && n.Contains(spokenKey, StringComparison.Ordinal)) return 75;
        var distance = AppNames.Levenshtein(spokenKey, n);
        if (spokenKey.Length >= 4 && distance <= 1) return 80;
        if (spokenKey.Length >= 7 && distance <= 2) return 72;
        return 0;
    }

    /// <summary>
    /// An element by its number or its name as said ("don't save", "the save button"). minScore 90 asks for the
    /// whole name (or its start): a stand-in word like "Account" must not match "Add Account".
    /// </summary>
    public static UiElement? Find(IReadOnlyList<UiElement> elements, string spoken, int minScore = 70)
    {
        var s = spoken.Trim().TrimEnd('.');
        if (int.TryParse(s, out var n)) return elements.FirstOrDefault(e => e.Number == n);
        if (NearMatch(elements, s, minScore) is { } near) return near.Element;
        var key = NameKey(Regex.Replace(s, @"\b(the|button|link|tab|menu|item|option)\b", "", RegexOptions.IgnoreCase));
        return elements
            .Select(e => (e, Score: NameScore(key, e.Name)))
            .Where(x => x.Score >= minScore).OrderByDescending(x => x.Score)
            .ThenBy(x => MenuFor().IsMatch(x.e.Name)) // "More options for Jarvis Steam profile bugs" is the menu, not the chat
            .ThenByDescending(x => x.e.CanDo).ThenByDescending(x => x.e.Kind == "button")
            .ThenBy(x => x.e.Kind == "text")
            .Select(x => x.e).FirstOrDefault();
    }

    /// <summary>
    /// "The checkbox near W10", "the box next to Final Exam", "the button for Quiz 3": an element of that kind tied to the
    /// named thing. First one whose own name holds the thing (a checkbox named "Assignment W10 Thursday | Quiz…"), else
    /// the one of that kind closest to it, the same row first.
    /// </summary>
    private static (UiElement Element, int Score)? NearMatch(IReadOnlyList<UiElement> elements, string s, int minScore)
    {
        var m = NearWords().Match(s);
        if (!m.Success) return null;
        var word = m.Groups["kind"].Value.ToLowerInvariant().Replace(" ", "");
        string[] kinds = word switch
        {
            "checkbox" or "tickbox" or "toggle" or "switch" => ["checkbox"],
            "box" => ["checkbox", "text box"],
            "field" or "textbox" or "input" => ["text box"],
            "radio" or "radiobutton" => ["option", "checkbox"],
            "dropdown" => ["dropdown"],
            "link" => ["link"],
            _ => ["button", "split button"],
        };
        var thing = m.Groups["thing"].Value.Trim();
        var ofKind = elements.Where(e => kinds.Contains(e.Kind)).ToList();
        if (ofKind.Count == 0 || thing.Length == 0) return null;
        // its own name holds the thing: "W10" in "Assignment W10 Thursday | Quiz is not marked as done."
        var asWords = new Regex(@"(?<![\w])" + Regex.Escape(thing).Replace("\\ ", "\\s+").Replace("-", "-?") + @"(?![\w])", RegexOptions.IgnoreCase);
        var thingKey = NameKey(thing);
        var own = ofKind.FirstOrDefault(e => asWords.IsMatch(e.Name.Replace("-", "")) || asWords.IsMatch(e.Name))
                  ?? ofKind.Select(e => (e, Score: NameScore(thingKey, e.Name))).Where(x => x.Score >= minScore).OrderByDescending(x => x.Score).Select(x => x.e).FirstOrDefault();
        if (own is not null) return (own, 100);
        // else the thing itself, and the element of that kind nearest it (the same row counts most)
        var others = elements.Where(e => !kinds.Contains(e.Kind)).ToList();
        var anchor = others.FirstOrDefault(e => asWords.IsMatch(e.Name))
                     ?? Find(others, thing, minScore);
        if (anchor is null) return null;
        int Gap(int a0, int a1, int b0, int b1) => Math.Max(0, Math.Max(a0 - b1, b0 - a1));
        var best = ofKind.Where(e => e != anchor)
            .Select(e => (e, Cost: Gap(e.Rect.Left, e.Rect.Right, anchor.Rect.Left, anchor.Rect.Right)
                                + 3 * Math.Abs(e.Rect.Top + e.Rect.Height / 2 - (anchor.Rect.Top + anchor.Rect.Height / 2))))
            .OrderBy(x => x.Cost).FirstOrDefault();
        return best.e is not null && best.Cost <= 900 ? (best.e, 80) : null;
    }

    [GeneratedRegex(@"^(?:more options|options|actions|more actions|menu|settings) for\b", RegexOptions.IgnoreCase)]
    private static partial Regex MenuFor();

    [GeneratedRegex(@"^(?:the\s+)?(?<kind>check ?box|tick ?box|box|button|link|field|text ?box|input|drop ?down|toggle|switch|radio(?: ?button)?)\s+(?:that'?s\s+|that is\s+)?(?:near|next to|beside|by|for|close to|right of|left of|on the (?:left|right) of|to the (?:left|right) of)\s+(?:the\s+)?(?<thing>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex NearWords();

    private static string Short(string name) => name.Length > 80 ? name[..80] + "…" : name.Replace('\n', ' ');
}

/// <summary>Reads the vision model's answer to "where is X?": {"x": 0-1000, "y": 0-1000} on the image.</summary>
public static partial class VisionPoint
{
    public static (int X, int Y)? Parse(string reply, ScreenRect area)
    {
        var m = Json().Match(reply);
        if (!m.Success) return null;
        try
        {
            var o = JsonNode.Parse(m.Value) as JsonObject;
            if (o?["x"] is not JsonValue xv || o["y"] is not JsonValue yv) return null;
            var x = xv.TryGetValue<double>(out var xd) ? xd : double.Parse(xv.ToString(), System.Globalization.CultureInfo.InvariantCulture);
            var y = yv.TryGetValue<double>(out var yd) ? yd : double.Parse(yv.ToString(), System.Globalization.CultureInfo.InvariantCulture);
            if (x is < 0 or > 1000 || y is < 0 or > 1000) return null;
            return (area.Left + (int)(x / 1000 * area.Width), area.Top + (int)(y / 1000 * area.Height));
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Json();
}
