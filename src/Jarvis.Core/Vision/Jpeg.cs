namespace Jarvis.Core.Vision;

/// <summary>
/// What can be told about a camera's JPEG without decoding all of it: its size, how bright it is and how much it varies. A covered lens or a dark
/// room is noticed here, before a model is asked to describe a picture with nothing in it. Baseline JPEG only, which is what webcams send.
/// </summary>
public sealed record JpegPicture(int Width, int Height, double Brightness, double Contrast)
{
    /// <summary>Nothing to see: a covered lens, a closed shutter or no light at all.</summary>
    public bool Blank => Brightness < 24 && Contrast < 10;

    // The Huffman tables of the JPEG standard (annex K). Many webcams leave them out of every frame.
    private static readonly byte[] Standard = Convert.FromHexString(
        "FFC401A2" +
        "0000010501010101010100000000000000" + "000102030405060708090A0B" +
        "100002010303020403050504040000017D" + "01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA" +
        "0100030101010101010101010000000000" + "000102030405060708090A0B" +
        "1100020102040403040705040400010277" + "000102031104052131061241510761711322328108144291A1B1C109233352F0156272D10A162434E125F11718191A262728292A35363738393A434445464748494A535455565758595A636465666768696A737475767778797A82838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE2E3E4E5E6E7E8E9EAF2F3F4F5F6F7F8F9FA");

    /// <summary>A frame as any program can read it: from start to end marker, with its Huffman tables. Null when it isn't a whole JPEG.</summary>
    public static byte[]? Complete(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4 || frame[0] != 0xFF || frame[1] != 0xD8) return null;
        var end = frame.LastIndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]);
        if (end < 0) return null;
        frame = frame[..(end + 2)];
        var at = 2;
        var tables = false;
        while (at + 4 <= frame.Length && frame[at] == 0xFF)
        {
            var marker = frame[at + 1];
            if (marker == 0xFF) { at++; continue; }
            if (marker == 0xC4) tables = true;
            if (marker == 0xDA) return tables ? frame.ToArray() : [.. frame[..at], .. Standard, .. frame[at..]];
            at += 2 + (frame[at + 2] << 8 | frame[at + 3]);
        }
        return null;
    }

    private sealed class Codes
    {
        public readonly int[] Max = new int[17];
        public readonly int[] First = new int[17];
        public readonly int[] Index = new int[17];
        public byte[] Values = [];
    }

    private sealed class Part { public int Id, H, V, Quant, Dc, Ac, Last; }

    /// <summary>Null when it isn't a whole baseline JPEG.</summary>
    public static JpegPicture? Read(ReadOnlySpan<byte> d)
    {
        try { return Decode(d, null); }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>How bright each part of the picture is, row by row; to tell whether anything moved. Null when it isn't a whole baseline JPEG.</summary>
    public static byte[]? Map(ReadOnlySpan<byte> d, int columns, int rows)
    {
        var map = new Cells(columns, rows);
        try { return Decode(d, map) is null ? null : [.. map.Sum.Select((sum, i) => (byte)Math.Round(map.Count[i] == 0 ? 0 : sum / map.Count[i]))]; }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
    }

    private sealed class Cells(int columns, int rows)
    {
        public readonly int Columns = columns, Rows = rows;
        public readonly double[] Sum = new double[columns * rows];
        public readonly int[] Count = new int[columns * rows];
    }

    private static JpegPicture? Decode(ReadOnlySpan<byte> d, Cells? map)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return null;
        var quant = new int[4];
        Codes?[] dc = new Codes?[4], ac = new Codes?[4];
        List<Part> parts = [], scan = [];
        int width = 0, height = 0, restart = 0, at = 2;
        while (true)
        {
            if (d[at] != 0xFF) return null;
            var marker = d[at + 1];
            if (marker == 0xFF) { at++; continue; }
            var length = d[at + 2] << 8 | d[at + 3];
            var s = d.Slice(at + 4, length - 2);
            at += 2 + length;
            switch (marker)
            {
                case 0xDB:
                    for (var i = 0; i < s.Length;)
                    {
                        var wide = s[i] >> 4 != 0;
                        quant[s[i] & 3] = wide ? s[i + 1] << 8 | s[i + 2] : s[i + 1];
                        i += wide ? 129 : 65;
                    }
                    break;
                case 0xC4:
                    for (var i = 0; i < s.Length;)
                    {
                        var c = new Codes();
                        int code = 0, n = 0;
                        for (var bits = 1; bits <= 16; bits++)
                        {
                            c.First[bits] = code;
                            c.Index[bits] = n;
                            code += s[i + bits];
                            n += s[i + bits];
                            c.Max[bits] = code;
                            code <<= 1;
                        }
                        c.Values = s.Slice(i + 17, n).ToArray();
                        (s[i] >> 4 == 0 ? dc : ac)[s[i] & 3] = c;
                        i += 17 + n;
                    }
                    break;
                case 0xC0 or 0xC1:
                    height = s[1] << 8 | s[2];
                    width = s[3] << 8 | s[4];
                    for (var i = 0; i < s[5]; i++) parts.Add(new Part { Id = s[6 + i * 3], H = s[7 + i * 3] >> 4, V = s[7 + i * 3] & 15, Quant = s[8 + i * 3] & 3 });
                    break;
                case 0xC2: return null; // progressive: no webcam sends it
                case 0xDD: restart = s[0] << 8 | s[1]; break;
            }
            if (marker != 0xDA) continue;
            for (var i = 0; i < s[0]; i++)
            {
                var id = s[1 + i * 2];
                if (parts.Find(p => p.Id == id) is not { } part) return null;
                (part.Dc, part.Ac) = (s[2 + i * 2] >> 4 & 3, s[2 + i * 2] & 3);
                scan.Add(part);
            }
            break;
        }
        if (width == 0 || height == 0 || scan.Count != parts.Count || scan.Any(p => p.H == 0 || p.V == 0 || dc[p.Dc] is null || ac[p.Ac] is null)) return null;
        int maxH = parts.Max(p => p.H), maxV = parts.Max(p => p.V);
        int across = (width + 8 * maxH - 1) / (8 * maxH), down = (height + 8 * maxV - 1) / (8 * maxV);
        var units = across * down;
        double sum = 0, squares = 0;
        long blocks = 0;
        var bitsLeft = 0;
        var held = 0;
        for (var unit = 0; unit < units; unit++)
        {
            if (restart > 0 && unit > 0 && unit % restart == 0)
            {
                bitsLeft = 0;
                while (!(d[at] == 0xFF && d[at + 1] is >= 0xD0 and <= 0xD7)) at++;
                at += 2;
                foreach (var p in scan) p.Last = 0;
            }
            foreach (var p in scan)
                for (var b = 0; b < p.H * p.V; b++)
                {
                    p.Last += Number(Value(d, dc[p.Dc]!, ref at, ref held, ref bitsLeft), d, ref at, ref held, ref bitsLeft);
                    for (var k = 1; k < 64; k++)
                    {
                        var v = Value(d, ac[p.Ac]!, ref at, ref held, ref bitsLeft);
                        if ((v & 15) == 0) { if (v >> 4 != 15) break; k += 15; continue; }
                        k += v >> 4;
                        Number(v & 15, d, ref at, ref held, ref bitsLeft);
                    }
                    if (!ReferenceEquals(p, scan[0])) continue;
                    var light = Math.Clamp(p.Last * quant[p.Quant] / 8.0 + 128, 0, 255);
                    sum += light;
                    squares += light * light;
                    blocks++;
                    if (map is null) continue;
                    var cell = (unit / across * p.V + b / p.H) * map.Rows / (down * p.V) * map.Columns + (unit % across * p.H + b % p.H) * map.Columns / (across * p.H);
                    map.Sum[cell] += light;
                    map.Count[cell]++;
                }
        }
        var mean = sum / blocks;
        return new JpegPicture(width, height, mean, Math.Sqrt(Math.Max(0, squares / blocks - mean * mean)));
    }

    private static int Bit(ReadOnlySpan<byte> d, ref int at, ref int held, ref int left)
    {
        if (left == 0)
        {
            held = d[at++];
            if (held == 0xFF)
            {
                if (d[at] != 0) throw new IndexOutOfRangeException(); // a marker in the middle of the picture: cut short
                at++;
            }
            left = 8;
        }
        return held >> --left & 1;
    }

    private static int Value(ReadOnlySpan<byte> d, Codes c, ref int at, ref int held, ref int left)
    {
        var code = 0;
        for (var bits = 1; bits <= 16; bits++)
        {
            code = code << 1 | Bit(d, ref at, ref held, ref left);
            if (code < c.Max[bits]) return c.Values[c.Index[bits] + code - c.First[bits]];
        }
        throw new IndexOutOfRangeException();
    }

    private static int Number(int bits, ReadOnlySpan<byte> d, ref int at, ref int held, ref int left)
    {
        if (bits == 0) return 0;
        var v = 0;
        for (var i = 0; i < bits; i++) v = v << 1 | Bit(d, ref at, ref held, ref left);
        return v < 1 << (bits - 1) ? v - (1 << bits) + 1 : v;
    }
}
