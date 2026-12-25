using System.Text.RegularExpressions;

namespace Jarvis.Core.Server;

/// <summary>
/// Orders in Arabic (standard and Gulf), put into the plain English the order grammar reads: "افتح المتصفح وحطه على اليسار" →
/// "open browser and put it on the left". Then everything else (it, both, undo, checking) works the same. Null when a word isn't known: the model reads those.
/// </summary>
public static partial class ArabicOrders
{
    // {0} is what it's done to.
    private static readonly Dictionary<string, string> Verbs = Rows(
        ("open {0}", "افتح شغل بطل فتح"), ("close {0}", "اغلق سكر اقفل قفل سد طف"), ("minimize {0}", "نزل اخف خش صغر_نافذه"), ("make {0} smaller", "صغر قلل"), ("maximize {0}", "كبر"),
        ("bring {0} back", "رجع ارجع استرجع طلع"), ("put {0}", "حط ضع خل"), ("move {0}", "انقل حرك ود"), ("show {0}", "اعرض ورن اظهر وريني"), ("switch to {0}", "روح انتقل"),
        ("arrange {0}", "رتب نظم"), ("click {0}", "اضغط انقر"), ("undo", "تراجع"), ("scroll {0}", "مرر"), ("mute", "اكتم"), ("pause", "وقف"), ("save {0}", "احفظ"), ("prepare {0}", "جهز حضر"));

    private static readonly Dictionary<string, string> Words = Rows(
        ("browser", "متصفح"), ("firefox", "فايرفوكس فيرفوكس"), ("chrome", "كروم"), ("files", "ملفات"), ("terminal", "طرفيه ترمنال تيرمنال"), ("calculator", "حاسبه اله_حاسبه"), ("settings", "اعدادات ضبط"),
        ("text editor", "محرر محرر_النصوص محرر_نصوص"), ("youtube", "يوتيوب"), ("vs code", "في_اس_كود"), ("window", "نافذه"), ("both", "كلاهما الاثنين اثنين ثنينهم كلهم"), ("them", "هم"),
        ("everything", "كل_شي كل_شيء"), ("windows", "نوافذ"), ("it", "ها ه هذا هذي هذه"), ("left", "يسار شمال"), ("right", "يمين"), ("top", "فوق اعلي"), ("bottom", "تحت اسفل"), ("middle", "وسط نص"), ("half", "نصف"),
        ("on the", "علي ع في ب"), ("to the", "الي ل"), ("with", "مع"), ("side by side", "جنب_بعض جنب_بعضهم بجانب_بعض جنبا_الي_جنب"), ("next to", "جنب بجانب يم"), ("the way it was", "مثل_ما_كان كما_كان زي_ما_كان مثل_ما_كانوا"),
        ("volume", "صوت"), ("up", "ارفع"), ("tab", "تبويب"), ("new", "جديد جديده"), ("my", "مال"), ("workspace", "مساحه بيئه"), ("programming", "برمجه عمل_البرمجه"), ("work", "عمل شغل_ي"), ("full screen", "ملء_الشاشه شاشه_كامله"),
        ("screen", "شاشه"), ("down", ""), ("a bit", "شوي قليلا"));

    private static readonly (string Say, string Pattern)[] Whole =
    [
        ("put everything back the way it was", @"^(?:رجع|ارجع|خل|حط) كل (?:شي|شيء)(?: (?:مثل|زي|كما) ?(?:ما)? ?كان(?:وا|ت)?(?: قبل)?)?$"), ("what's on my screen", @"^(?:شنو|شو|ايش|ماذا|ما|وش)(?: يوجد| الي| اللي| هو)? (?:في |علي |ب)?ال?شاشه$|^اقرا الشاشه$"),
        ("what's open", @"^(?:شنو|شو|ايش|ما|وش)(?: الي| اللي)? (?:ال)?مفتوح(?:ه)?$"), ("volume up", @"^(?:ارفع|عل|زيد|زد) الصوت$"), ("volume down", @"^(?:اخفض|نزل|وط|قصر|خفض) الصوت$"), ("mute", @"^اكتم(?: الصوت)?$"),
        ("take a screenshot", @"^(?:صور|خذ صوره ل|التقط) ?(?:ال)?(?:شاشه)$"), ("stop", @"^(?:وقف|توقف|قف|بس)(?: كل شي)?$"), ("undo that", @"^(?:تراجع|الغ ذلك|الغ التغيير)(?: عن ذلك)?$"), ("open a new tab", @"^(?:افتح )?تبويب(?:ه)? جديد(?:ه)?$"),
        ("yes", @"^(?:نعم|اي|ايوه|ايه|تمام|اكيد|موافق|اوك|اوكي)$"), ("no", @"^(?:لا|لا شكرا|الغ|خلاص لا)$"),
    ];

    private static Dictionary<string, string> Rows(params (string To, string From)[] rows) =>
        rows.SelectMany(r => r.From.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => (w.Replace('_', ' '), r.To))).DistinctBy(x => x.Item1).ToDictionary(x => x.Item1, x => x.To);

    /// <summary>An app or a thing by its Arabic name ("المتصفح" → "browser"), or null.</summary>
    public static string? App(string word) => Word(Normal(word))?.Replace("and ", "").Replace("on the ", "").Replace("to the ", "");

    public static bool IsArabic(string text) => Letters().IsMatch(text);

    public static string? ToEnglish(string request)
    {
        if (!IsArabic(request)) return null;
        var t = Normal(request);
        foreach (var (say, pattern) in Whole) if (Regex.IsMatch(t, pattern)) return say;
        // "وحطه", "ثم كبره": a new order starts at a verb joined with "and".
        var orders = new List<string>();
        var clause = new List<string>();
        foreach (var word in t.Split(' '))
        {
            if (word is "ثم" or "بعدين" or "وبعدين" && clause.Count > 0) { orders.Add(string.Join(' ', clause)); clause = []; continue; }
            if (clause.Count > 0 && word.Length > 2 && word[0] == 'و' && Verb(word[1..]) is not null) { orders.Add(string.Join(' ', clause)); clause = [word[1..]]; continue; }
            clause.Add(word);
        }
        if (clause.Count > 0) orders.Add(string.Join(' ', clause));
        var said = orders.Select(Clause).ToList();
        return said.Count == 0 || said.Any(s => s is null) ? null : string.Join(" and ", said);
    }

    /// <summary>The verb, and whether "it" hangs on its end: "صغره" is "make it smaller".</summary>
    private static (string Say, string Object)? Verb(string word)
    {
        if (Verbs.TryGetValue(word, out var plain)) return (plain, "");
        foreach (var (end, means) in new[] { ("هم", "them"), ("ها", "it"), ("يه", "it"), ("ه", "it"), ("ي", "") })
            if (word.EndsWith(end, StringComparison.Ordinal) && Verbs.TryGetValue(word[..^end.Length], out var v)) return (v, means);
        return null;
    }

    private static string? Clause(string clause)
    {
        var words = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 0 && words[0] is "ممكن" or "لو" or "ابي" or "ابيك" or "اريد" or "اريدك" or "جارفس" or "يا") words = words.SkipWhile(w => w is "ممكن" or "لو" or "سمحت" or "ابي" or "ابيك" or "اريد" or "اريدك" or "ان" or "يا" or "جارفس").ToList();
        words.RemoveAll(w => w is "فضلك" or "من" or "لوسمحت" or "الحين" or "الان" or "جهه" or "جانب" or "ناحيه");
        if (words.Count == 0 || Verb(words[0]) is not { } verb) return null;
        if (Rest(words.Skip(1).ToList()) is not { } rest) return null;
        var what = $"{verb.Object} {rest}".Trim();
        // Where it goes comes after what goes there, and "smaller", "back" stand between them.
        var place = Regex.Match(what, @"\s*\b(?:on the|to the|side by side|next to|the way it was)\b.*$");
        var thing = place.Success ? what[..place.Index].Trim() : what;
        if (thing.Length == 0 && verb.Say.Contains("{0}") && place.Success) thing = "it";
        var say = string.Format(System.Globalization.CultureInfo.InvariantCulture, verb.Say, thing) + (place.Success ? " " + place.Value.Trim() : "");
        return Regex.Replace(say, @"\s+", " ").Trim();
    }

    private static string? Rest(List<string> words)
    {
        var said = new List<string>();
        for (var i = 0; i < words.Count;)
        {
            var taken = 0;
            for (var n = Math.Min(3, words.Count - i); n > 0 && taken == 0; n--)
                if (Word(string.Join(' ', words.Skip(i).Take(n))) is { } w) { said.Add(w); taken = n; }
            if (taken == 0)
            {
                // A name in Latin letters ("افتح Firefox") or a number stays as it is; an unknown Arabic word: not ours.
                if (IsArabic(words[i])) return null;
                said.Add(words[i]);
                taken = 1;
            }
            i += taken;
        }
        return string.Join(' ', said);
    }

    private static string? Word(string w)
    {
        if (Words.TryGetValue(w, out var plain)) return plain;
        if (w.StartsWith("وال", StringComparison.Ordinal) && Words.TryGetValue(w[3..], out var and)) return "and " + and;
        if (w.StartsWith("ال", StringComparison.Ordinal) && Words.TryGetValue(w[2..], out var the)) return the;
        if (w.StartsWith("لل", StringComparison.Ordinal) && Words.TryGetValue(w[2..], out var to)) return "to the " + to;
        if (w.StartsWith("بال", StringComparison.Ordinal) && Words.TryGetValue(w[3..], out var at)) return "on the " + at;
        return w.Length > 3 && w[0] == 'و' && Words.TryGetValue(w[1..], out var with) ? "and " + with : null;
    }

    /// <summary>One spelling: no vowel marks, the alefs and the ends of words alike, no punctuation.</summary>
    private static string Normal(string text)
    {
        var t = Marks().Replace(text, "");
        t = t.Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي').Replace('ئ', 'ي').Replace('ؤ', 'و').ToLowerInvariant();
        return Regex.Replace(Regex.Replace(t, @"[^\p{L}\p{N}\s]", " "), @"\s+", " ").Trim();
    }

    [GeneratedRegex(@"[\u0621-\u064A]")]
    private static partial Regex Letters();
    [GeneratedRegex(@"[\u064B-\u0652\u0640]")]
    private static partial Regex Marks();
}
