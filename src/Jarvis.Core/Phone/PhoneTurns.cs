namespace Jarvis.Core.Phone;

/// <summary>
/// Which answer belongs to which request, for each phone on its own. The app takes the first answer numbered above the one it was
/// given when it asked; one count for everybody let a slow earlier request, the room or a notice pass for the answer to a newer one.
/// </summary>
public sealed class PhoneTurns
{
    public sealed record Answer(int Turn, string Heard, string Reply, string? Problem, DateTime At, IReadOnlyList<Vision.KeptPicture>? Pictures = null, IReadOnlyList<Server.StepDone>? Steps = null);

    private sealed class Line { public int Asked; public Answer? Last; public readonly Dictionary<int, string> Waiting = []; public CancellationTokenSource Newest = new(); }

    private readonly Dictionary<string, Line> _lines = [];

    /// <summary>A new request's number, and whether to do it. The same words while the first are still being worked on (the phone lost the
    /// connection and he asked again) wait for that one answer, so an order isn't carried out twice.</summary>
    public (int Turn, bool Fresh) Ask(string phone, string text)
    {
        lock (_lines)
        {
            if (!_lines.TryGetValue(phone, out var line)) _lines[phone] = line = new();
            foreach (var (turn, words) in line.Waiting)
                if (turn == line.Asked && words.Equals(text, StringComparison.OrdinalIgnoreCase)) return (turn, false);
            line.Newest.Cancel();
            line.Newest = new();
            line.Waiting[++line.Asked] = text;
            return (line.Asked, true);
        }
    }

    /// <summary>Cancelled when this phone asks something newer: he isn't waiting for this one any more. For thinking only, never for doing.</summary>
    public CancellationToken Superseded(string phone, int turn)
    {
        lock (_lines) return _lines.TryGetValue(phone, out var line) && line.Asked == turn ? line.Newest.Token : new CancellationToken(true);
    }

    public void Done(string phone, Answer answer)
    {
        lock (_lines)
        {
            if (!_lines.TryGetValue(phone, out var line)) return;
            line.Waiting.Remove(answer.Turn);
            if (line.Last is null || line.Last.Turn < answer.Turn) line.Last = answer; // an older one finishing late never replaces a newer one
        }
    }

    public Answer? Last(string phone) { lock (_lines) return _lines.GetValueOrDefault(phone)?.Last; }
    public bool Waiting(string phone) { lock (_lines) return _lines.GetValueOrDefault(phone)?.Waiting.Count > 0; }
}
