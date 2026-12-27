namespace Jarvis.Core.Vision;

public static class H264
{
    /// <summary>A picture that stands on its own (it holds an IDR slice), so a decoder can begin with it. In "Annex B": each part after 00 00 01.</summary>
    public static bool Whole(ReadOnlySpan<byte> unit)
    {
        for (var i = 0; i + 3 < unit.Length; i++)
        {
            if (unit[i] != 0 || unit[i + 1] != 0 || unit[i + 2] != 1) continue;
            var kind = unit[i + 3] & 31;
            if (kind == 5) return true;
            if (kind == 1) return false;
            i += 3;
        }
        return false;
    }
}
