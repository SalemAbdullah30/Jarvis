using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Chat;

/// <summary>The everyday moments JARVIS answers without the model.</summary>
public enum Moment { Wake, Thanks, StandBy, Done, HereItIs, Undo, Cleared, Scrolled, NotUnderstood }

/// <summary>
/// JARVIS's personality for the lines he says without the model: dry British wit, loyal, a little cheeky.
/// Level 0 is plain (the old fixed lines), 1 is a little wit now and then, 2 is sassy. He reads the room:
/// no jokes while the owner is frustrated ("still not working", "come on"), and a failure is never a punchline.
/// He notices the moment too: the small hours, a third "thank you", a thanks for something that didn't work,
/// the same command again and again. Never the same line twice in a row.
/// </summary>
public sealed partial class Personality
{
    private readonly Func<double> _random;
    private readonly Dictionary<Moment, string> _lastLine = [];
    private readonly List<DateTime> _thanks = [];
    private DateTime _frustratedUntil = DateTime.MinValue;
    private DateTime _lateNightSaid = DateTime.MinValue;
    private DateTime _morningSaid = DateTime.MinValue;
    private string _lastRequest = "";
    private int _sameCount;
    private DateTime _lastRequestAt = DateTime.MinValue;
    private bool _lastFailed;

    public Personality(Func<double>? random = null) => _random = random ?? Random.Shared.NextDouble;

    /// <summary>0 plain, 1 light, 2 sassy.</summary>
    public int Level { get; set; } = 2;

    /// <summary>True while he's keeping it straight because the owner sounded fed up.</summary>
    public bool Serious(DateTime now) => now < _frustratedUntil;

    /// <summary>The level to use right now: plain while the owner is frustrated.</summary>
    public int LevelNow(DateTime now) => Serious(now) ? 0 : Level;

    /// <summary>Every request, before it's handled: notices frustration and repeats.</summary>
    public void Heard(string request, DateTime now)
    {
        var t = Key(request);
        if (Frustrated().IsMatch(t)) _frustratedUntil = now.AddMinutes(5);
        if (t.Length > 0 && t == _lastRequest && now - _lastRequestAt < TimeSpan.FromMinutes(2) && !Repeatable().IsMatch(t)) _sameCount++;
        else _sameCount = 1;
        _lastRequest = t;
        _lastRequestAt = now;
    }

    /// <summary>After every turn: whether it worked (a thanks for a failure gets noticed).</summary>
    public void NoteResult(bool ok) => _lastFailed = !ok;

    /// <summary>How many times in a row he has just heard the same request (1 = first time).</summary>
    public int SameCount => _sameCount;

    /// <summary>The plain line a tool said, as a moment he can say with character; null for anything informative.</summary>
    public static Moment? Generic(string said) => said.Trim() switch
    {
        "Done." or "Consider it done." => Moment.Done,
        "Here it is." => Moment.HereItIs,
        "Put back." => Moment.Undo,
        "Cleared it." => Moment.Cleared,
        "Scrolled down." or "Scrolled up." => Moment.Scrolled,
        _ => null,
    };

    /// <summary>What to say for a moment. <paramref name="now"/> is local time.</summary>
    public string Line(Moment moment, DateTime now, string plainFallback = "")
    {
        var level = LevelNow(now);
        var plain = Plain(moment, plainFallback);
        if (level == 0) return Remember(moment, plain);

        // The moment itself, when it's worth remarking on (at most once in a while).
        if (Situational(moment, now) is { } special) return Remember(moment, special);

        var chance = level >= 2 ? 0.6 : 0.3;
        if (_random() >= chance) return Remember(moment, plain);
        var pool = Lines(moment, level, plainFallback);
        var choices = pool.Where(l => l != _lastLine.GetValueOrDefault(moment)).ToList();
        if (choices.Count == 0) return Remember(moment, plain);
        return Remember(moment, choices[(int)(_random() * choices.Count) % choices.Count]);
    }

    /// <summary>
    /// The quick path's reply with character: a plain "Done." becomes a line of his own, and the same command
    /// for the third time gets a raised eyebrow first. Failures and informative replies are left exactly as they are.
    /// </summary>
    public string Decorate(string said, bool failed, DateTime now)
    {
        if (failed || said.Length == 0) return said;
        var level = LevelNow(now);
        if (level > 0 && _sameCount == 3) return Remember(Moment.Done, Pick(["Again? Very well. ", "Third time's the charm. ", "Once more, with feeling. "]) + said);
        if (level > 0 && _sameCount >= 5 && _sameCount % 2 == 1) return Pick(["We could just leave it like that, you know. ", "I'm starting to think you enjoy this. "]) + said;
        return Generic(said) is { } moment ? Line(moment, now, said) : said;
    }

    private string? Situational(Moment moment, DateTime now)
    {
        var late = now.Hour is >= 0 and < 5;
        switch (moment)
        {
            case Moment.Thanks:
            {
                _thanks.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
                _thanks.Add(now);
                if (_lastFailed) return Pick(["For what, exactly? That one didn't work. But you're welcome.", "Generous of you, given that didn't work.", "You're welcome, though I'd hold the applause on that one."]);
                if (_thanks.Count == 3) return Pick(["That's three thanks in a row, sir. I'll start sending invoices.", "Third thank you. Careful, I might get used to it."]);
                return null;
            }
            case Moment.Wake when late && now - _lateNightSaid > TimeSpan.FromHours(2):
                _lateNightSaid = now;
                return Pick([$"It's {Clock(now)}, sir. Shouldn't you be asleep?", "Burning the midnight oil again, sir?", $"{Clock(now)} and still going. Yes?"]);
            case Moment.Wake when now.Hour is >= 5 and < 11 && _morningSaid.Date != now.Date:
                _morningSaid = now;
                return Pick(["Morning, sir. Coffee first, or straight to work?", "Good morning, sir. What's first?"]);
            case Moment.StandBy when late && now - _lateNightSaid > TimeSpan.FromMinutes(30):
                _lateNightSaid = now;
                return Pick(["Standing by. Do get some sleep, sir.", "Standing by. The bed is that way, sir."]);
            default:
                return null;
        }
    }

    private static string Plain(Moment moment, string fallback) => moment switch
    {
        Moment.Wake => "Yes, sir?",
        Moment.Thanks => "You're welcome.",
        Moment.StandBy => "Standing by.",
        Moment.Done => "Done.",
        Moment.HereItIs => "Here it is.",
        Moment.Undo => "Put back.",
        Moment.Cleared => "Cleared it.",
        Moment.NotUnderstood => "Sorry, I didn't catch that. Say it another way?",
        _ => fallback.Length > 0 ? fallback : "Done.",
    };

    private static IReadOnlyList<string> Lines(Moment moment, int level, string plain)
    {
        var sassy = level >= 2;
        return moment switch
        {
            Moment.Wake => sassy
                ? ["Yes, sir?", "At your service.", "You rang?", "Go on then.", "I'm all ears. Figuratively.", "What are we breaking today?", "Listening. Make it interesting.", "Back again, sir?"]
                : ["Yes, sir?", "At your service.", "Sir?", "Yes?", "Ready when you are."],
            Moment.Thanks => sassy
                ? ["Anytime.", "My pleasure, as always.", "Naturally.", "Don't mention it. Really, it's my job.", "I live to serve. Quite literally.", "Happy to help. Try not to miss me."]
                : ["You're welcome.", "Anytime.", "My pleasure.", "Happy to help."],
            Moment.StandBy => sassy
                ? ["Standing by. Call if you need rescuing.", "I'll be here. Obviously.", "Going quiet. Try not to break anything.", "Standing by. Wake me if it's interesting."]
                : ["Standing by.", "I'll be here.", "Standing by, sir."],
            Moment.Done => sassy
                ? ["Done.", "Done. That was the easy part.", "Consider it done.", "Sorted.", "Done, effortlessly."]
                : ["Done.", "Consider it done.", "Sorted."],
            Moment.HereItIs => sassy
                ? ["Here it is.", "Right there.", "There it is, hiding in plain sight.", "Found it. It wasn't even hiding."]
                : ["Here it is.", "Right there.", "There it is."],
            Moment.Undo => sassy
                ? ["Put back.", "Undone. As if it never happened.", "Back the way it was. We'll say no more about it."]
                : ["Put back.", "Undone."],
            Moment.Cleared => sassy
                ? ["Cleared it.", "Gone. Clean slate.", "Erased. I didn't read it, I promise."]
                : ["Cleared it.", "Gone."],
            Moment.Scrolled => plain.Contains("up", StringComparison.Ordinal)
                ? (sassy ? [plain, "Up we go.", "Back up."] : [plain, "Up we go."])
                : (sassy ? [plain, "Down we go.", "Further down the rabbit hole."] : [plain, "Down we go."]),
            Moment.NotUnderstood => sassy
                ? ["That one went straight over my head, sir. Say it another way?", "I'm afraid I lost you there. Once more?", "Not my finest moment. What did you need?"]
                : ["Sorry, I didn't catch that. Say it another way?", "I lost you there. Once more?"],
            _ => [plain],
        };
    }

    private string Remember(Moment moment, string line)
    {
        _lastLine[moment] = line;
        return line;
    }

    private string Pick(IReadOnlyList<string> lines) => lines[(int)(_random() * lines.Count) % lines.Count];

    /// <summary>The time as the voice reads it well: "3:42", or "3 am" on the hour.</summary>
    private static string Clock(DateTime now) => now.ToString(now.Minute == 0 ? "h tt" : "h:mm", CultureInfo.InvariantCulture).ToLowerInvariant();

    private static string Key(string text) => Regex.Replace(Regex.Replace(text.ToLowerInvariant(), @"[^\w\s]", " "), @"\s+", " ").Trim()
        is var t ? Regex.Replace(t, @"^(?:(?:jarvis|okay|ok|now|please|and|so)\s+)+", "") : "";

    /// <summary>Things said again and again on purpose (scrolling, volume, next song): never "again?".</summary>
    [GeneratedRegex(@"\b(scroll|volume|louder|quieter|turn it|next|previous|skip|forward|back|rewind|up|down|pause|play|resume|mute)\b")]
    private static partial Regex Repeatable();

    [GeneratedRegex(@"\b(still not|still doesn't|still isn't|not working|doesn't work|didn't work|wrong|come on|stupid|useless|what the|seriously|again and again|stop it|annoying|that's not what i)\b")]
    private static partial Regex Frustrated();
}
