using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Assistant;

/// <param name="Kind">news, encyclopedia, paper, or headline (only its title could be read).</param>
public sealed record Source(string Title, string Publisher, string Url, DateTime? At, string Text, string Kind, bool Known);
public sealed record Research(string Topic, DateTime At, IReadOnlyList<Source> Sources);
/// <param name="By">Who says it: two or more, independently, is what counts as confirmed.</param>
public sealed record Claim(string Text, IReadOnlyList<Source> By, bool Unsure);

/// <summary>
/// "Research solid state batteries": n8n's research workflow fetches the sources, and this compares them. Every sentence is the source's own, with who
/// said it: nothing is written by the model, so nothing can be made up. Said by several is kept apart from said by one, and from what's only expected.
/// </summary>
/// <param name="fetch">The approved workflow: its answer, or null when it didn't work.</param>
public sealed partial class ResearchTalk(string? file, Func<string, bool, CancellationToken, Task<JsonObject?>> fetch)
{
    private const int Keep = 20;
    private readonly List<Research> _all = Stored.Read<List<Research>>(file) ?? [];
    private readonly Lock _lock = new();
    private bool _current;
    private HashSet<string> _said = [];

    public IReadOnlyList<Research> All { get { lock (_lock) return _all.ToList(); } }
    public void Elsewhere() => _current = false;
    /// <summary>The checks after an update: answered and followed up like his own, but not kept as something he looked into.</summary>
    public bool Trial { get; set; }
    private Research? _trial;
    private Research? Last(DateTime now) { lock (_lock) return (Trial ? _trial : _all.LastOrDefault()) is { } r && now - r.At < TimeSpan.FromMinutes(30) ? r : null; }

    public static string? Topic(string request)
    {
        if (Ask().Match(Words.Same(request)) is not { Success: true } m) return null;
        var t = m.Groups["x"].Value.Trim(' ', '"', '\'');
        return t.Length is < 3 or > 160 || Regex.IsMatch(t, @"^(?:it|this|that|them|him|her|my|the (?:problem|issue|error|server|incident))\b", RegexOptions.IgnoreCase) ? null : t;
    }

    /// <summary>Orders that are plainly about research. Free questions about it go to <see cref="FollowUpAsync"/>, once nothing else has taken them.</summary>
    public async Task<AgendaReply?> HandleAsync(string request, bool his, bool arabic, DateTime now, CancellationToken ct)
    {
        var t = Words.Plain(request);
        if (Topic(request) is { } topic) return await AboutAsync(topic, arabic, now, ct).ConfigureAwait(false);
        if (Before().Match(t) is { Success: true } b)
        {
            if (!his) return null;
            var x = b.Groups["x"].Value.Trim();
            if (x.Length == 0) return new(All.Count == 0 ? "You haven't had me research anything yet." : $"Lately: {string.Join("; ", All.TakeLast(6).Reverse().Select(r => $"{r.Topic}, {Watch.Telling.When(r.At, now)}"))}.");
            if (All.LastOrDefault(r => Key(x).Any(w => Key(r.Topic).Contains(w))) is { } old) { lock (_lock) { _all.Remove(old); _all.Add(old with { At = now }); } _current = true; return new($"From {Watch.Telling.When(old.At, now).Replace("at ", "")}. {Report(old, now)}"); }
            return null;
        }
        if (Last(now) is not { } r || !_current && !Regex.IsMatch(t, @"\b(?:sources?|links?|research)\b")) return null;
        if (Links().IsMatch(t)) return new(ListSources(r, now));
        if (Compare().IsMatch(t)) return new(Compared(r));
        if (Sure().IsMatch(t)) return new(HowSure(r));
        if (Says().Match(t) is { Success: true } s && r.Sources.FirstOrDefault(x => x.Publisher.Contains(s.Groups["x"].Value, StringComparison.OrdinalIgnoreCase)) is { } one)
            return new(Sentences(one, r.Topic).Take(3).ToList() is { Count: > 0 } said ? $"{one.Publisher}{Date(one.At, now)}: {string.Join(" ", said)}" : $"I could only read {one.Publisher}'s headline: {one.Title}.");
        if (More().IsMatch(t))
        {
            var rest = Claims(r).Where(c => !_said.Contains(c.Text)).Take(3).ToList();
            foreach (var c in rest) _said.Add(c.Text);
            return new(rest.Count == 0 ? "That's all my sources say. Ask for the links to read them yourself." : string.Join(" ", rest.Select(c => Quote(c, now))));
        }
        return null;
    }

    /// <summary>"What about the price?", "who makes them?" after a research: from what was read, or a new look when that doesn't say.</summary>
    public async Task<AgendaReply?> FollowUpAsync(string request, bool arabic, DateTime now, CancellationToken ct)
    {
        if (Last(now) is not { } r) return null;
        var t = Words.Plain(request);
        var about = Key(r.Topic);
        var asked = Key(t).Except(about).ToList();
        var leans = Regex.IsMatch(request.Trim(), @"^(?:and|what about|how about|but)\b|\b(?:it|they|them|this|that|these|those|its|their)\b", RegexOptions.IgnoreCase);
        if (!Regex.IsMatch(t, @"^(?:and|but|what|how|why|when|who|where|which|is|are|does|do|did|will|can|has|have)\b") || !(Key(t).Any(about.Contains) || _current && leans)) return null;
        var found = r.Sources.SelectMany(s => Sentences(s, r.Topic, any: true).Select(x => (s, x, n: Key(x).Count(w => asked.Any(a => Alike(a, w)))))).Where(x => asked.Count > 0 && x.n * 2 >= asked.Count && x.n > 0).OrderByDescending(x => x.n).ThenByDescending(x => x.s.Known).DistinctBy(x => x.s.Publisher).Take(2).ToList();
        if (found.Count > 0) { _current = true; return new(string.Join(" ", found.Select(f => $"{f.s.Publisher}{Date(f.s.At, now)}: {f.x}"))); }
        if (asked.Count == 0) return null;
        return await AboutAsync($"{r.Topic} {string.Join(' ', asked.Take(4))}", arabic, now, ct).ConfigureAwait(false);
    }

    private async Task<AgendaReply> AboutAsync(string topic, bool arabic, DateTime now, CancellationToken ct)
    {
        if (await fetch(topic, arabic, ct).ConfigureAwait(false) is not { } body) return new("I couldn't reach my research workflow just now.", false);
        var sources = Read(body);
        if (sources.Count == 0) return new($"I found no source I could read about {topic}.", false);
        var r = new Research(topic, now, sources);
        if (Trial) _trial = r;
        else lock (_lock)
        {
            _all.RemoveAll(x => x.Topic.Equals(topic, StringComparison.OrdinalIgnoreCase));
            _all.Add(r);
            if (_all.Count > Keep) _all.RemoveRange(0, _all.Count - Keep);
            try { Stored.Write(file, _all); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        (_current, _said) = (true, []);
        return new(Report(r, now));
    }

    public static IReadOnlyList<Source> Read(JsonObject body) => (body["sources"] as JsonArray ?? []).OfType<JsonObject>().Select(s =>
    {
        string S(string n) => Regex.Replace(s[n]?.ToString() ?? "", @"[\p{C}\s]+", " ").Trim();
        return new Source(S("title"), S("publisher"), S("url"), DateTimeOffset.TryParse(S("published"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.LocalDateTime : null, S("text"), S("kind"), s["known"]?.ToString() == "true");
    }).Where(s => s.Title.Length > 0 && s.Publisher.Length > 0 && Regex.IsMatch(s.Url, "^https?://")).Take(12).ToList();

    private string Report(Research r, DateTime now)
    {
        var claims = Claims(r);
        var agreed = claims.Where(c => !c.Unsure && c.By.Count > 1).Take(2).ToList();
        var single = claims.Where(c => !c.Unsure && c.By.Count == 1).DistinctBy(c => c.By[0].Publisher).Take(agreed.Count > 0 ? 2 : 3).ToList();
        var unsure = claims.Where(c => c.Unsure).Take(1).ToList();
        foreach (var c in agreed.Concat(single).Concat(unsure)) _said.Add(c.Text);
        var read = r.Sources.Where(s => s.Text.Length > 0).ToList();
        var dates = read.Where(s => s.At is not null && s.Kind == "news").Select(s => s.At!.Value).Order().ToList();
        var say = new List<string> { $"On {(Regex.IsMatch(r.Topic, "^(?:is|are|was|were|does|do|did|can|will|has|have|should|how|why|what|who|when|where|which)\\b", RegexOptions.IgnoreCase) ? $"\"{r.Topic}\"" : r.Topic)}, I read {read.Count} source{(read.Count == 1 ? "" : "s")}{(dates.Count > 0 ? dates[0].Date == dates[^1].Date ? $", the news from {Day(dates[0], now)}" : $", the news from {Day(dates[0], now)} to {Day(dates[^1], now)}" : "")}." };
        if (agreed.Count > 0) say.Add($"Confirmed by more than one: {string.Join(" ", agreed.Select(c => Quote(c, now)))}");
        if (single.Count > 0) say.Add($"{(agreed.Count > 0 ? "From one source each" : "No two sources confirm each other in what I read. Each on its own")}: {string.Join(" ", single.Select(c => Quote(c, now)))}");
        if (unsure.Count > 0) say.Add($"Expected or claimed, not established: {Quote(unsure[0], now)}");
        if (claims.Count == 0) say.Add($"I could only read headlines: {string.Join("; ", r.Sources.Take(3).Select(s => $"{s.Title} ({s.Publisher})"))}.");
        return string.Join(" ", say) + "\n\n" + ListSources(r, now);
    }

    /// <summary>Without the links, for the voice.</summary>
    public static string Spoken(string reply) => reply.IndexOf("\n\n", StringComparison.Ordinal) is > 0 and var i ? reply[..i] + " The links are on your phone." : reply;

    private static string ListSources(Research r, DateTime now) => "Sources:\n" + string.Join("\n", r.Sources.Take(8).Select((s, i) => $"{i + 1}. {s.Title}. {s.Publisher}{(s.At is { } at ? $", {Day(at, now)}" : ", no date given")}{(s.Kind == "headline" ? ", headline only" : "")}. {s.Url}"));
    private static string Quote(Claim c, DateTime now) => $"{c.Text.TrimEnd('.', ' ')} ({(c.By.Count > 1 ? string.Join(" and ", c.By.Take(3).Select(s => s.Publisher)) : c.By[0].Publisher + Date(c.By[0].At, now))}).";
    private static string Date(DateTime? at, DateTime now) => at is { } d ? $", {Day(d, now)}" : "";
    private static string Day(DateTime d, DateTime now) => d.Date == now.Date ? "today" : d.ToString(d.Year == now.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);

    private static string Compared(Research r)
    {
        var by = r.Sources.Where(s => s.Text.Length > 0).Select(s => (s, x: Sentences(s, r.Topic).FirstOrDefault())).Where(x => x.x is not null).DistinctBy(x => x.s.Publisher).Take(4).ToList();
        if (by.Count < 2) return "I read too few sources to compare.";
        var agreed = Claims(r).Count(c => c.By.Count > 1);
        return $"{string.Join(" ", by.Select(x => $"{x.s.Publisher}: {x.x}"))} {(agreed > 0 ? $"They agree on {agreed} point{(agreed == 1 ? "" : "s")}." : "I found no point that two of them make in the same way, so take each for itself.")}";
    }

    private static string HowSure(Research r)
    {
        var claims = Claims(r);
        var both = claims.Where(c => c.By.Count > 1 && !c.Unsure).ToList();
        return $"{(both.Count == 0 ? "Nothing in it is confirmed by a second source." : $"{both.Count} point{(both.Count == 1 ? " is" : "s are")} confirmed by at least two publishers.")} Said by one source only: {claims.Count(c => c.By.Count == 1 && !c.Unsure)}. Expectations or claims: {claims.Count(c => c.Unsure)}. I compare the sources' own words; I can't check the facts behind them.";
    }

    /// <summary>What the sources say, the best supported first.</summary>
    public static IReadOnlyList<Claim> Claims(Research r)
    {
        var all = r.Sources.SelectMany(s => Sentences(s, r.Topic).Take(10).Select((x, i) => (Source: s, Text: x, Words: Key(x), Place: i))).ToList();
        var about = Key(r.Topic);
        var claims = new List<(Claim Claim, double Score)>();
        var used = new HashSet<string>();
        foreach (var a in all)
        {
            if (used.Contains(a.Text)) continue;
            var same = all.Where(b => b.Source.Publisher != a.Source.Publisher && Supports(a.Words, b.Words, about, a.Text, b.Text)).ToList();
            var by = same.Select(b => b.Source).Prepend(a.Source).DistinctBy(s => s.Publisher).ToList();
            foreach (var b in all.Where(b => b.Text != a.Text && Overlap(a.Words, b.Words) > 0.6).Concat(same)) used.Add(b.Text);
            used.Add(a.Text);
            claims.Add((new(a.Text, by, Hedged().IsMatch(a.Text)), 3 * (by.Count - 1) + (a.Source.Known ? 1 : 0) + a.Words.Count(w => about.Any(x => Alike(x, w))) - 0.25 * a.Place + (a.Source.Kind == "encyclopedia" ? 0.5 : 0) - (Leaning().IsMatch(a.Text) ? 2 : 0)));
        }
        return claims.OrderByDescending(c => c.Score).Select(c => c.Claim).ToList();
    }

    private static double Overlap(HashSet<string> a, HashSet<string> b) => a.Count == 0 || b.Count == 0 ? 0 : (double)a.Count(x => b.Any(y => Alike(x, y))) / Math.Min(a.Count, b.Count);

    /// <summary>Another publisher says the same: enough of the words that aren't the topic itself, the same numbers, and not one denying it.</summary>
    private static bool Supports(HashSet<string> a, HashSet<string> b, HashSet<string> about, string x, string y)
    {
        HashSet<string> own(HashSet<string> w) => w.Where(q => !about.Any(p => Alike(p, q))).ToHashSet();
        var (p, q) = (own(a), own(b));
        // Word for word the same is one text printed twice, not a second source.
        if (a.Count > 5 && b.Count > 5 && a.Intersect(b).Count() >= 0.85 * Math.Max(a.Count, b.Count)) return false;
        static HashSet<string> N(string s) => Regex.Matches(s, @"\d+(?:[.,]\d+)*").Select(m => m.Value.Replace(",", "")).ToHashSet();
        var (n, m) = (N(x), N(y));
        // Four words the same, or three when the numbers are too.
        if (p.Count(w => q.Any(v => Alike(w, v))) is var hits && hits < (n.Intersect(m).Count() >= 2 ? 3 : 4) || Overlap(p, q) < 0.5) return false;
        if (n.Count > 0 && m.Count > 0 && !n.Overlaps(m)) return false;
        return Regex.IsMatch(x, @"\b(?:not|no|never|denie[sd]|without)\b|n't\b", RegexOptions.IgnoreCase) == Regex.IsMatch(y, @"\b(?:not|no|never|denie[sd]|without)\b|n't\b", RegexOptions.IgnoreCase);
    }

    private static bool Alike(string a, string b) => a == b || a.Length > 4 && b.Length > 4 && a[..5] == b[..5] && Math.Abs(a.Length - b.Length) <= 3;

    /// <summary>The sentences of a source that are about the topic, in its own words and order.</summary>
    private static IEnumerable<string> Sentences(Source s, string topic, bool any = false)
    {
        var about = Key(topic);
        var need = Math.Max(1, about.Count / 2);
        // An article about the topic by its headline: its first sentences count even when they don't repeat the words.
        var whole = Key(s.Title).Count(w => about.Any(a => Alike(a, w))) >= need;
        // The headline says it in one line, also when nothing else could be read; one that asks, or lures, says nothing.
        var head = !any && s.Kind is "news" or "headline" && s.Title.Length is >= 30 and <= 200 && whole && !Regex.IsMatch(s.Title, @"[?؟]|\b(?:how to|what (?:to|you)|everything|here's|what|this is|why|best bets|odds|livestream|watch)\b", RegexOptions.IgnoreCase) ? new[] { s.Title.TrimEnd('.', ' ') + "." } : [];
        return head.Concat(Split().Split(s.Text).Select(x => x.Trim()).Where((x, i) => x.Length is >= 45 and <= 340 && char.IsLetterOrDigit(x[0]) && !x.EndsWith("...", StringComparison.Ordinal) && Regex.IsMatch(x, @"[.!?؟""”]$") && !Noise().IsMatch(x) && (any || Key(x).Count(w => about.Any(a => Alike(a, w))) >= need || whole && i < 3))).Distinct();
    }

    private static HashSet<string> Key(string s) => Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).Where(w => !Common.Contains(w)).ToHashSet();
    private static readonly HashSet<string> Common = [.. "the and for are was were that this with from have has had but not you your what when where which who how why its their they them there these those been being will would could should can may might about into over after before than then also more most some any all one two new said says say other such only just our out his her him she did does doing latest news tell find information between while during under very many much".Split(' ')];

    [GeneratedRegex(@"^(?:please )?(?:research|investigate|do (?:some |a bit of )?research (?:on|about|into)|look into|dig into|find out (?:about|more about)|gather information (?:on|about)|what do (?:the )?(?:different )?sources say about|what(?:'s| is) known about|compare (?:what )?(?:the )?sources (?:say )?(?:on|about)|fact[- ]check|check (?:whether|if) it(?:'s| is) true that|is it true that)\s+(?<x>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Ask();
    [GeneratedRegex(@"^what (?:did|have) you (?:find|found|learn|learned|read)(?: out)?(?: about| on)? ?(?<x>.*)$|^what (?:have|did) (?:you|we|i) research(?:ed)?(?: lately)?$|^(?:show me |list )?(?:my |your )?(?:past |recent |old )?research(?:es)?(?: on (?<x>.+))?$")]
    private static partial Regex Before();
    [GeneratedRegex(@"^(?:(?:give|send|show|tell|read) me |what are |what were |list |where did you (?:get|read|find) )?(?:the |your |its )?(?:sources?|links?|references?|that)(?: (?:for (?:that|this|it)|please))?$|^(?:where|who) (?:is|does) (?:that|this|it) (?:come )?from$")]
    private static partial Regex Links();
    [GeneratedRegex(@"^(?:compare (?:them|the sources|these|those)|(?:do|how do) (?:they|the sources) (?:agree|differ|compare|disagree)|what do they disagree (?:on|about))$")]
    private static partial Regex Compare();
    [GeneratedRegex(@"^(?:how (?:sure|certain|reliable|confident) (?:is|are) (?:that|this|it|you|they|the sources)(?: (?:about|of) (?:that|this|it))?|(?:is|are) (?:that|this|it|they|the sources) (?:true|verified|confirmed|reliable|certain|a fact|sure)|what(?:'s| is) (?:verified|confirmed|certain))$")]
    private static partial Regex Sure();
    [GeneratedRegex(@"^what (?:does|did|do) (?:the )?(?<x>.+?) (?:say|write|report|think)(?: about (?:it|that|this))?$")]
    private static partial Regex Says();
    [GeneratedRegex(@"^(?:tell me more|more|go on|continue|anything else|what else|more details?)(?: about (?:it|that|this))?$")]
    private static partial Regex More();
    [GeneratedRegex(@"\b(?:may|might|could|reportedly|allegedly|expected to|expects?|likely|unlikely|possibly|perhaps|rumou?r\w*|claims?|claimed|believes?|predict\w*|forecasts?|analysts?|hopes? to|plans? to|aims? to|suggests?|appears? to|seems?|potentially|some say|would)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Hedged();
    [GeneratedRegex(@"\b(?:cookies?|subscribe|subscription|newsletter|sign up|sign in|log in|click here|advertis\w+|copyright|all rights reserved|read more|terms of (?:use|service)|privacy policy|javascript|your browser|follow us|affiliate|commission|business ?wire|(?:globe|pr) ?newswire)\b|©|^(?:image|photo|credit|by)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();
    /// <summary>Can't be understood without the sentence before it.</summary>
    [GeneratedRegex(@"^(?:it|this|that|these|those|they|he|she|its|their|his|her|but|and|so|however|also|the (?:company|firm|project|study|team|game|report|move|findings?|researchers?))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Leaning();
    [GeneratedRegex(@"(?<=[.!?؟][""”’)]?)(?<!\b(?:Mr|Mrs|Ms|Dr|St|vs|No|Inc|Ltd|Corp|U\.S|U\.K|e\.g|i\.e|Prof|Gen|Sen|Jan|Feb|Aug|Sept|Oct|Nov|Dec)\.)\s+(?=[\p{Lu}\p{Lo}\d""“‘(])")]
    private static partial Regex Split();
}
