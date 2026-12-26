using System.Security.Cryptography;

namespace Jarvis.Core.Vision;

/// <param name="Id">Can't be guessed. It opens nothing by itself: whoever asks must be paired as well.</param>
/// <param name="Source">"user", "desk" (CameraRole) or "screen".</param>
/// <param name="Caption">"Logitech camera, 21:04:33".</param>
public sealed record KeptPicture(string Id, string Source, string Caption, byte[] Jpeg, DateTime At);

/// <summary>
/// The pictures he asked to be shown, in memory only and not for long: a few, for a quarter of an hour, so that his phone can fetch them and "show me that
/// again" works. Nothing here is written to disk; a restart empties it.
/// </summary>
public sealed class PictureShelf(int most = 12, int mostBytes = 24 * 1024 * 1024)
{
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(15);
    private readonly List<KeptPicture> _kept = [];
    private int _lastCount;

    /// <summary>Pictures taken together stay together: "send them to my phone" means all of them.</summary>
    public IReadOnlyList<KeptPicture> Add(IEnumerable<(string Source, string Caption, byte[] Jpeg)> pictures, DateTime now)
    {
        var added = pictures.Select(p => new KeptPicture(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), p.Source, p.Caption, p.Jpeg, now)).ToList();
        lock (_kept)
        {
            Tidy(now);
            _kept.AddRange(added);
            if (added.Count > 0) _lastCount = added.Count;
            while (_kept.Count > most || _kept.Count > added.Count && _kept.Sum(p => (long)p.Jpeg.Length) > mostBytes) _kept.RemoveAt(0);
        }
        return added;
    }

    public KeptPicture? Find(string id, DateTime now) { lock (_kept) { Tidy(now); return _kept.Find(p => p.Id == id); } }

    /// <summary>The ones taken last, together.</summary>
    public IReadOnlyList<KeptPicture> Last(DateTime now) { lock (_kept) { Tidy(now); return [.. _kept.TakeLast(_lastCount)]; } }

    public void Clear() { lock (_kept) { _kept.Clear(); _lastCount = 0; } }

    /// <summary>Called now and then as well, so that a picture leaves memory on time and not at the next request.</summary>
    public void Tidy(DateTime now) { lock (_kept) _kept.RemoveAll(p => now - p.At >= Keep || p.At > now + TimeSpan.FromMinutes(1)); }
}
