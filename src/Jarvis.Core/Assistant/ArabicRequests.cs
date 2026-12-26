using System.Text.RegularExpressions;
using Jarvis.Core.Server;

namespace Jarvis.Core.Assistant;

/// <summary>
/// Arabic (standard and Gulf) for everything but window orders (ArabicOrders): reminders, timers, briefings, weather, news, prayer times, money,
/// servers, memory. Put into the English the rules read; what the reminder is about, a city or a topic stays in his own words. Null: not one of these.
/// </summary>
public static partial class ArabicRequests
{
    /// <summary>Letters people write in more than one way match each other: ا for أ إ آ, ه for ة, ي for ى.</summary>
    private static string Loose(string p) => Regex.Replace(p, "[اهي]", m => m.Value switch { "ا" => "[اأإآ]", "ه" => "[هة]", _ => "[يى]" });
    private static Regex R(string p) => new(Loose(p), RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private const string Num = @"(?:\d+|واحده?|ثنتين|اثنين|ثلاثه?|اربعه?|خمسه?|سته?|سبعه?|ثمانيه?|تسعه?|عشره?|عشر|احدي? عشر|اثنا عشر|اثنعش|حدعش|ربع|نص|نصف|عشرين|ثلاثين|اربعين|خمسين)";
    private static readonly (string Say, Regex Pattern)[] Numbers =
    [
        ("11", R("^(?:احدي? عشر|حدعش|الحاديه عشره?)$")), ("12", R("^(?:اثنا عشر|اثنعش|الثانيه عشره?)$")), ("1", R("^(?:واحده?|الواحده|وحده)$")), ("2", R("^(?:ثنتين|اثنين|الثانيه)$")), ("3", R("^(?:ثلاثه?|الثالثه)$")),
        ("4", R("^(?:اربعه?|الرابعه)$")), ("5", R("^(?:خمسه?|الخامسه)$")), ("6", R("^(?:سته?|السادسه)$")), ("7", R("^(?:سبعه?|السابعه)$")), ("8", R("^(?:ثمانيه?|الثامنه)$")), ("9", R("^(?:تسعه?|التاسعه)$")),
        ("10", R("^(?:عشره?|عشر|العاشره)$")), ("20", R("^عشرين$")), ("30", R("^(?:ثلاثين|نص|نصف)$")), ("40", R("^اربعين$")), ("50", R("^خمسين$")), ("15", R("^ربع$")),
    ];
    private static string Digit(string w) => Numbers.FirstOrDefault(n => n.Pattern.IsMatch(w)).Say ?? w;

    private static readonly (Regex Pattern, Func<Match, string> Say)[] Times =
    [
        (R(@"(?<!\p{L})(?:بعد|خلال|كمان)\s+(?:نص|نصف)\s+ساعه(?!\p{L})"), _ => "in half an hour"),
        (R(@"(?<!\p{L})(?:بعد|خلال|كمان)\s+ربع\s+ساعه(?!\p{L})"), _ => "in 15 minutes"),
        (R(@"(?<!\p{L})(?:بعد|خلال|كمان)\s+(?<n>" + Num + @")\s*(?<u>دقيقه|دقايق|دقائق|ساعه|ساعات|يوم|ايام|ثانيه|ثواني)(?!\p{L})"), m => $"in {Digit(m.Groups["n"].Value)} {Unit(m.Groups["u"].Value)}"),
        (R(@"(?<!\p{L})(?:بعد|خلال|كمان)\s+(?<u>دقيقتين|ساعتين|يومين|دقيقه|ساعه|يوم|اسبوع)(?!\p{L})"), m => Regex.IsMatch(m.Groups["u"].Value, "ين$") ? $"in 2 {Unit(m.Groups["u"].Value)}" : $"in 1 {Unit(m.Groups["u"].Value)}"),
        (R(@"(?<!\p{L})كل\s+(?:يوم\s+)?(?:صباح|الصبح)(?!\p{L})"), _ => "every morning"), (R(@"(?<!\p{L})كل\s+(?:يوم\s+)?(?:مساء|ليله)(?!\p{L})"), _ => "every evening"),
        (R(@"(?<!\p{L})كل\s+(?<n>" + Num + @")\s*(?<u>دقيقه|دقايق|دقائق|ساعات|ايام)(?!\p{L})"), m => $"every {Digit(m.Groups["n"].Value)} {Unit(m.Groups["u"].Value)}"),
        (R(@"(?<!\p{L})كل\s+ساعه(?!\p{L})"), _ => "every hour"), (R(@"(?<!\p{L})كل\s+اسبوع(?!\p{L})"), _ => "every week"), (R(@"(?<!\p{L})كل\s+شهر(?!\p{L})"), _ => "every month"),
        (R(@"(?<!\p{L})كل\s+(?:يوم\s+)?(?<d>الاحد|احد|الاثنين|اثنين|الثلاثاء|ثلاثاء|الاربعاء|اربعاء|الخميس|خميس|الجمعه|جمعه|السبت|سبت)(?!\p{L})"), m => $"every {Day(m.Groups["d"].Value)}"),
        (R(@"(?<!\p{L})(?:كل\s+يوم|يوميا)(?!\p{L})"), _ => "every day"),
        (R(@"(?<!\p{L})بعد\s+(?:بكره|باجر|غدا?|بكرا)(?!\p{L})"), _ => "the day after tomorrow"), (R(@"(?<!\p{L})(?:بكره|بكرا|باجر|باكر|غدا|غد)(?!\p{L})"), _ => "tomorrow"),
        (R(@"(?<!\p{L})(?:الليله|هالليله)(?!\p{L})"), _ => "tonight"), (R(@"(?<!\p{L})اليوم(?!\p{L})"), _ => "today"),
        (R(@"(?<!\p{L})يوم\s+(?<d>الاحد|الاثنين|الثلاثاء|الاربعاء|الخميس|الجمعه|السبت)(?!\p{L})"), m => $"on {Day(m.Groups["d"].Value)}"),
        (R(@"(?<!\p{L})(?:علي\s+|ع\s*)?الساعه\s+(?<h>\d{1,2})[:.](?<m>\d{2})(?!\d)"), m => $"at {m.Groups["h"].Value}:{m.Groups["m"].Value}"),
        (R(@"(?<!\p{L})(?:علي\s+|ع\s*)?الساعه\s+(?<h>الحاديه عشره?|الثانيه عشره?|الواحده|الثانيه|الثالثه|الرابعه|الخامسه|السادسه|السابعه|الثامنه|التاسعه|العاشره|" + Num + @")(?:\s+(?<less>الا)\s+(?<x>ربع|خمسه?|عشره?)|\s+و\s*(?<x>نص|نصف|ربع|ثلث|خمسه?|عشره?))?(?!\p{L})"), Clock),
        (R(@"(?<!\p{L})(?:في\s+)?(?:الصبح|صباحا|الصباح|الفجر)(?!\p{L})"), _ => "in the morning"), (R(@"(?<!\p{L})(?:الظهر|ظهرا|العصر|عصرا)(?!\p{L})"), _ => "in the afternoon"),
        (R(@"(?<!\p{L})(?:في\s+)?(?:المسا|المساء|مساء|مساءا|المغرب)(?!\p{L})"), _ => "in the evening"), (R(@"(?<!\p{L})(?:بالليل|ليلا|في الليل|الليل)(?!\p{L})"), _ => "at night"),
    ];

    private static string Clock(Match m)
    {
        var h = int.Parse(Digit(m.Groups["h"].Value) is var d && int.TryParse(d, out _) ? d : "0");
        if (h == 0) return m.Value;
        var x = m.Groups["x"].Success ? Regex.IsMatch(m.Groups["x"].Value, "^ثلث$") ? 20 : int.Parse(Digit(m.Groups["x"].Value)) : 0;
        if (m.Groups["less"].Success) (h, x) = (h == 1 ? 12 : h - 1, 60 - x);
        return x == 0 ? $"at {h}" : $"at {h}:{x:00}";
    }

    private static string Unit(string u) => Loosely(u, "^(?:دقي?قه|دقايق|دقائق|دقيقتين)$") ? "minutes" : Loosely(u, "^ساع") ? "hours" : Loosely(u, "^(?:ثاني|ثواني)") ? "seconds" : Loosely(u, "^اسبوع") ? "weeks" : "days";
    private static string Day(string d) => Loosely(d, "احد$") ? "Sunday" : Loosely(d, "اثنين$") ? "Monday" : Loosely(d, "ثلاثاء$") ? "Tuesday" : Loosely(d, "اربعاء$") ? "Wednesday" : Loosely(d, "خميس$") ? "Thursday" : Loosely(d, "جمعه$") ? "Friday" : "Saturday";
    private static bool Loosely(string s, string p) => Regex.IsMatch(s, Loose(p));

    private static readonly Regex Opening_ = R(@"^(?:(?:يا\s+)?(?:جارفس|جارفيس)|لو سمحت|من فضلك|رجاء|ممكن|اذا سمحت|ابيك|ابي|اريدك|اريد|ابغاك|ابغي)[\s،,]+(?:ان\s+)?");
    private static readonly Regex Reminder = R(@"^(?:ذكرني|فكرني|تذكرني|نبهني|لا تخليني انسي)(?!\p{L})\s*");
    private static readonly Regex Join = R(@"^(?:باني|بان|اني|ان|انه|عشان|علشان|لازم|ب(?=\p{L}{3,})|ل(?=\p{L}{3,}))\s*");

    private static readonly (Regex Pattern, Func<Match, string> Say)[] Whole =
    [
        (R(@"^صباح الخير$|^(?:عطني |اعطني |ابدا )?(?:ال)?(?:موجز|ملخص|تقرير) (?:ال)?(?:صباح|صباحي)$"), _ => "morning briefing"),
        (R(@"^(?:مساء الخير|تصبح علي خير)$|^(?:عطني |اعطني )?(?:ال)?(?:موجز|ملخص|تقرير) (?:ال)?(?:مساء|مسائي)$"), _ => "evening briefing"),
        (R(@"^(?:عطني |اعطني )?(?:ال)?(?:موجز|ملخص)(?: (?:ال)?(?:يوم|يومي))?$"), _ => "brief me"),
        (R(@"^(?:شنو|شو|وش|ايش|ما|ماهي|ما هي|عطني|اعطني|اعرض|اقرا)?\s*(?:تذكيراتي|التذكيرات|مواعيدي|المواعيد|جدولي|اجندتي)$"), _ => "what's on my agenda"),
        (R(@"^(?:شنو|شو|وش|ايش|ماذا)\s+(?:عندي|لدي)\s*(?<d>اليوم|بكره|باجر|غدا)?$"), m => "what's on my agenda" + (m.Groups["d"].Success ? Loosely(m.Groups["d"].Value, "اليوم") ? " today" : " tomorrow" : "")),
        (R(@"^(?:الغ|الغي|احذف|امسح|شيل)\s+(?:كل|جميع)\s+(?:التذكيرات|تذكيراتي|المواعيد|مواعيدي)$"), _ => "cancel all my reminders"),
        (R(@"^(?:الغ|الغي|احذف|امسح|شيل)\s+(?:ال)?(?:تذكير|تذكيري)$"), _ => "cancel the reminder"), (R(@"^(?:الغ|الغي|احذف|امسح|شيل)\s+(?:ال)?تذكير\s+(?:ب|عن\s+)?(?<x>.+)$"), m => $"cancel the reminder about {m.Groups["x"].Value}"),
        (R(@"^(?:الغ|الغي|وقف)\s+(?:ال)?موقت$"), _ => "cancel the timer"), (R(@"^(?:الغ|الغي|وقف)\s+(?:ال)?منبه$"), _ => "cancel the alarm"), (R(@"^(?:ذكرني بعدين|اجل|اجلها|غفوه)$"), _ => "snooze"),
        (R(@"^(?:الاخبار|اخبار|(?:شنو|شو|وش|ايش|ما|عطني|اعطني|اقرا)\s+(?:(?:هي\s+)?(?:اخر\s+)?)(?:الاخبار|اخبار))(?:\s+اليوم)?$"), _ => "what's the news"),
        (R(@"^(?:(?:شنو|شو|وش|ايش|ما|عطني|اعطني|اقرا)\s+)?(?:اخر\s+)?اخبار\s+(?:عن\s+)?(?<x>.+)$"), m => $"news about {m.Groups["x"].Value}"),
        (R(@"^(?:مواقيت|اوقات|مواعيد)\s+الصلاه(?:\s+(?:في|ب)\s*(?<x>.+))?$"), m => "prayer times" + (m.Groups["x"].Success ? $" in {m.Groups["x"].Value}" : "")), (R(@"^(?:متي|شنو|كم باقي علي)\s+(?:الصلاه|الاذان)(?:\s+(?:الجايه|القادمه))?$"), _ => "when is the next prayer"),
        (R(@"^متي\s+(?:صلاه|اذان|يوذن)?\s*(?:ال)?(?<x>فجر|شروق|ظهر|عصر|مغرب|عشاء|عشا)$"), m => $"when is {Prayer(m.Groups["x"].Value)}"),
        (R(@"^(?:كم\s+)?(?:يساوي\s+)?(?:تساوي\s+)?(?<n>[\d.,]+)\s+(?<a>\p{L}+(?: \p{L}+)?)\s+(?:كم\s+)?(?:بال|ب|الي|لل|في ال)\s*(?<b>\p{L}+(?: \p{L}+)?)$"), m => $"convert {m.Groups["n"].Value} {m.Groups["a"].Value} to {m.Groups["b"].Value}"),
        (R(@"^(?:(?:شلون|كيف|شنو|شو|وش|ايش|ما|ماهو|ما هو|كم)\s+)?(?:حاله\s+)?(?:الجو|الطقس|طقس|درجه الحراره|الحراره)(?:\s+(?!بكره|باجر)(?:في|ب)\s*(?<x>(?!اليوم|بكره|باجر|غدا).+?))?(?:\s+(?<d>اليوم|بكره|باجر|غدا))?$"),
            m => "what's the weather" + (m.Groups["x"].Success ? $" in {m.Groups["x"].Value}" : "") + (m.Groups["d"].Success && !Loosely(m.Groups["d"].Value, "اليوم") ? " tomorrow" : "")),
        (R(@"^(?:هل\s+)?(?:راح\s+|بت|ب)?ت?يمطر\p{L}*(?:\s+(?<d>اليوم|بكره|باجر|غدا))?$|^(?:في|فيه)\s+مطر(?:\s+(?<d>اليوم|بكره|باجر|غدا))?$"), m => "what's the weather" + (m.Groups["d"].Success && !Loosely(m.Groups["d"].Value, "اليوم") ? " tomorrow" : "")),
        (R(@"^كم\s+الساعه\s+(?:في|ب)\s*(?<x>.+)$"), m => $"what time is it in {m.Groups["x"].Value}"),
        // The cameras (Vision.VisionTalk).
        (R(@"^(?:شنو|شو|وش|ايش|ماذا|ما)\s+(?:اللي\s+)?(?:ماسك|شايل|احمل|في ايدي|بايدي|في يدي|بيدي)$"), _ => "what am i holding"),
        (R(@"^(?:شنو|شو|وش|ايش|ماذا|ما)\s+(?:اللي\s+)?(?:علي|فوق)\s+(?:مكتبي|طاولتي|المكتب|الطاوله)$|^(?:شوف|طالع|انظر الي)\s+(?:مكتبي|طاولتي|المكتب)$"), _ => "what is on my desk"),
        (R(@"^(?:هل\s+)?(?:قاعد\s+)?(?:تشوفني|تراني|شايفني)$|^(?:طالعني|شوفني|انظر الي)$"), _ => "can you see me"),
        (R(@"^(?:تقدر\s+)?(?:تقرا|اقرا)\s+(?:لي\s+)?(?:هذا|هذي|هذه)$"), _ => "read this"),
        (R(@"^(?:بدل|غير)\s+(?:ال)?(?:كاميرا|كاميرات|كاميره)$"), _ => "switch cameras"),
        // Tasks, automations, research. A task keeps his own words; its day is read like a reminder's.
        (R(@"^(?:ضيف|اضف|سجل|حط)\s+(?:لي\s+)?مهمه\s*(?::|اني|ان|عن|ل(?=\p{L}{3,}))?\s*(?<x>.+)$"), m => { var (when, what) = Split(m.Groups["x"].Value); return $"add a task: {Regex.Replace(what, @"\s+(?:قبل|يوم)$", "")}{(when.Length > 0 ? $" {when}" : "")}"; }),
        (R(@"^(?:(?:شنو|شو|وش|ايش|ما|ما هي|ماهي|عطني|اعطني|اعرض)\s+)?(?:هي\s+)?(?:مهامي|المهام)(?:\s+(?<d>اليوم|بكره|باجر|غدا|المتاخره))?$"), m => m.Groups["d"].Success ? Loosely(m.Groups["d"].Value, "المتاخره") ? "what's overdue" : Loosely(m.Groups["d"].Value, "اليوم") ? "what are my tasks for today" : "what are my tasks for tomorrow" : "what are my tasks"),
        (R(@"^(?:خلصت|انهيت|سويت)\s+(?:من\s+)?(?:مهمه\s+)?(?<x>.+)$"), m => $"i finished {m.Groups["x"].Value}"), (R(@"^(?:احذف|امسح|شيل)\s+مهمه\s+(?<x>.+)$"), m => $"delete the task {m.Groups["x"].Value}"),
        (R(@"^(?:(?:شنو|شو|وش|ايش|ما|عطني|اعطني|اعرض)\s+)?(?:هي\s+)?(?:الاتمته|الاتمتات|اتمتاتي)(?:\s+(?:الشغاله|المفعله|النشطه))?$"), _ => "show me my automations"),
        (R(@"^(?:وقف|لا ترسل|لا تطرش)\s+(?:لي\s+)?(?:هذا\s+|هال)(?:ال)?(?:تنبيه|اشعار)$"), _ => "stop sending that notification"),
        (R(@"^(?:نبهني|خبرني|علمني|بلغني)\s+(?:اذا|لو|لما)\s+(?:ال)?(?<m>رام|ذاكره|معالج|حراره|قرص|تخزين)\s+(?:\p{L}+\s+)*(?<n>\d{1,3})\s*(?:%|٪|بالميه|درجه)?$"), m => $"notify me if the {(Loosely(m.Groups["m"].Value, "رام|ذاكره") ? "ram" : Loosely(m.Groups["m"].Value, "معالج") ? "cpu" : Loosely(m.Groups["m"].Value, "حراره") ? "temperature" : "disk")} goes above {m.Groups["n"].Value}"),
        (R(@"^(?:(?:سو|اعمل)\s+(?:لي\s+)?بحث\s+عن|ابحث\s+لي\s+عن|بحث\s+عن)\s+(?<x>.+)$"), m => $"research {m.Groups["x"].Value}"), (R(@"^(?:عطني|اعطني)?\s*(?:ال)?(?:موجز|ملخص)\s+(?:ال)?(?:اسبوع|اسبوعي)$"), _ => "weekly briefing"),
        (R(@"^(?:منو|من)\s+(?:هو|هي|هم)\s+(?<x>.+)$|^(?:ابحث عن|دور علي)\s+(?<x>.+)$"), m => $"look up {m.Groups["x"].Value}"),
        (R(@"^ترجم\s+(?<x>.+?)\s+(?:الي|لل|ل)\s*(?:ال)?(?<l>انجليزي|انجليزيه|عربي|عربيه)$"), m => $"translate {m.Groups["x"].Value} to {(Loosely(m.Groups["l"].Value, "^عربي") ? "arabic" : "english")}"),
        (R(@"^(?:شلون|كيف|شنو حاله|ما حاله|حاله|شخبار)\s+(?:حال\s+)?(?:السيرفرات|الخوادم|السيرفر|الخادم|سيرفراتي)$"), m => Loosely(m.Value, "ات$|الخوادم|اتي$") ? "how are my servers" : "how's the server doing"),
        (R(@"^(?:في|فيه|هل هناك|اكو)\s+(?:اي\s+)?(?:شي\s+غلط|مشكله|مشاكل)(?:\s+(?:في|ب)\s*(?:السيرفرات|السيرفر))?$"), _ => "is anything wrong with my servers"), (R(@"^(?:شنو|شو|وش|ايش|ماذا)\s+(?:صار|حصل|حدث)(?:\s+(?:في|ب)\s*(?:السيرفرات|السيرفر))?$"), _ => "what happened on my servers"),
        (R(@"^ليش\s+(?:ال)?(?:رام|ذاكره)\s+(?:عاليه?|مرتفعه|ممتلي\p{L}*)$"), _ => "why is the memory so high on my server"), (R(@"^ليش\s+(?:ال)?معالج\s+(?:عالي|مرتفع|حار)$"), _ => "why is the cpu so high on my server"),
        (R(@"^(?:كم|شكثر)\s+(?:باقي|المساحه|مساحه)\s*(?:في|ب|ال)?\s*(?:القرص|الهارد|التخزين|الباقيه|المتبقيه)?$"), _ => "how much disk space is left on my server"), (R(@"^(?:هل\s+)?(?:في|فيه|يحتاج)\s+(?:السيرفر\s+)?(?:تحديثات|صيانه|تحديث)$"), _ => "is any maintenance needed"),
        (R(@"^(?:تذكر|احفظ|سجل)\s+(?:ان|اني|انه)\s+(?<x>.+)$"), m => $"remember that {m.Groups["x"].Value}"), (R(@"^(?:شنو|شو|وش|ايش|ماذا)\s+(?:تتذكر|تعرف|تذكر)(?:\s+عني)?$"), _ => "what do you remember"),
        (R(@"^(?:شنو|شو|وش|ايش|ما)\s+(?:هي\s+)?(?:روتيناتي|الروتينات)$"), _ => "what are my routines"), (R(@"^(?:شغل|ابدا)\s+روتين\s+(?<x>.+)$"), m => $"run {m.Groups["x"].Value} routine"),
        (R(@"^(?:كيف حال|افحص|شيك علي)\s+(?:نظام\s+)?(?:الاتمته|n8n)$"), _ => "check your automation system"), (R(@"^(?:شغل|افتح)\s+(?:ال)?(?:كمبيوتر|بيسي|بي سي)$"), _ => "turn on my pc"),
    ];

    private static string Prayer(string x) => Loosely(x, "فجر") ? "fajr" : Loosely(x, "شروق") ? "sunrise" : Loosely(x, "ظهر") ? "dhuhr" : Loosely(x, "عصر") ? "asr" : Loosely(x, "مغرب") ? "maghrib" : "isha";

    private static readonly Regex BriefAt = R(@"(?<!\p{L})(?:ال)?(?:موجز|ملخص|تقرير)\s+(?:ال)?(?:صباحي|صباح|مسائي|مساء)(?!\p{L})");
    private static readonly Regex TimerAsk = R(@"^(?:حط|سو|شغل|ابدا|اضبط)?\s*(?:لي\s+)?(?:ال)?موقت\s+(?:ل|لمده\s+)?\s*(?<x>.+)$"), WakeAsk = R(@"^(?:صحني|ايقظني|قومني|(?:حط|سو|اضبط)\s+(?:لي\s+)?(?:ال)?منبه)\s*(?<x>.+)$");

    public static string? ToEnglish(string request)
    {
        if (!ArabicOrders.IsArabic(request)) return null;
        var t = Marks().Replace(request, "").Replace('ؤ', 'و');
        t = Regex.Replace(t, "[٠-٩]", m => ((char)('0' + m.Value[0] - '٠')).ToString());
        t = Regex.Replace(t, @"[؟?!.،]+\s*$|[؟!]", "").Replace('،', ' ');
        t = Regex.Replace(t, @"\s+", " ").Trim();
        for (var before = ""; before != t;) { before = t; t = Opening_.Replace(t, "").Trim(); }

        foreach (var (pattern, say) in Whole) if (pattern.Match(t) is { Success: true } m) return say(m);
        if (TimerAsk.Match(t) is { Success: true } timer && English("بعد " + timer.Groups["x"].Value) is var length && length.StartsWith("in ", StringComparison.Ordinal)) return "set a timer for " + length[3..];
        if (WakeAsk.Match(t) is { Success: true } wake) return "wake me " + English(wake.Groups["x"].Value);
        if (Reminder.Match(t) is { Success: true } r)
        {
            var (times, rest) = Split(t[r.Length..]);
            return $"remind me {times} {Join.Replace(rest, "").Trim()}".Replace("  ", " ").Trim();
        }
        // "كل يوم الساعة 9 افتح المتصفح": a window order or one of the above, with a time.
        if (BriefAt.Match(t) is { Success: true } b && Split(t.Remove(b.Index, b.Length)) is { Times.Length: > 0 } at) return $"{at.Times} {(Regex.IsMatch(b.Value, "مسا") ? "evening" : "morning")} briefing";
        var (when, what) = Split(t);
        return when.Length > 0 && what.Length > 0 && (ToEnglish(what) ?? ArabicOrders.ToEnglish(what)) is { } order ? $"{when} {order}" : null;
    }

    private static string English(string t) { foreach (var (p, say) in Times) t = p.Replace(t, m => say(m)); return Regex.Replace(t, @"\s+", " ").Trim(); }

    private static (string Times, string Left) Split(string t)
    {
        var times = new List<string>();
        foreach (var (p, say) in Times) t = p.Replace(t, m => { times.Add(say(m)); return " "; });
        return (string.Join(" ", times), Regex.Replace(t, @"\s+", " ").Trim());
    }

    // ------------------------------------------------------------ and back

    private static readonly (Regex Pattern, Func<Match, string> Say)[] Answers =
    [
        (A(@"^I'll remind you again (?<t>.+?): (?<x>.+)\.$"), m => $"راح أذكرك مرة ثانية {When(m.Groups["t"].Value)}: {m.Groups["x"].Value}."), (A(@"^I'll remind you (?<t>.+?): (?<x>.+)\.$"), m => $"راح أذكرك {When(m.Groups["t"].Value)}: {m.Groups["x"].Value}."),
        (A(@"^Alarm set (?<t>.+)\.$"), m => $"ضبطت المنبه {When(m.Groups["t"].Value)}."), (A(@"^(?<t>.+), starting now\.$"), m => $"بدأ المؤقت: {When(m.Groups["t"].Value)}."), (A(@"^Scheduled (?<t>.+?): (?<x>.+)\.$"), m => $"تمت الجدولة {When(m.Groups["t"].Value)}: {m.Groups["x"].Value}."),
        (A(@"^Cancelled: (?<x>.+)\.$"), m => $"ألغيت: {m.Groups["x"].Value}."), (A(@"^There was nothing to cancel\.$|^There's nothing on my agenda to cancel\.$"), _ => "ما في شي ألغيه."), (A(@"^When should I remind you\?$"), _ => "متى أذكرك؟"), (A(@"^For what time\?$"), _ => "لأي ساعة؟"), (A(@"^For how long\?$"), _ => "لكم من الوقت؟"),
        (A(@"^Remind you of what\?.*$|^What should I remind you of.*$"), _ => "بشنو أذكرك؟"), (A(@"^Nothing on my agenda\.$"), _ => "ما عندك شي في الجدول."), (A(@"^Nothing (?:more )?for (?<d>today|tomorrow)\.$"), m => $"ما عندك شي {When(m.Groups["d"].Value)}."),
        (A(@"^(?:One thing|(?<n>\d+) things): (?<x>.+)\.$"), m => $"عندك {(m.Groups["n"].Success ? m.Groups["n"].Value : "شي واحد")}: {string.Join("؛ ", m.Groups["x"].Value.Split("; ").Select(i => i.LastIndexOf(", ", StringComparison.Ordinal) is > 0 and var c ? $"{i[..c]}، {When(i[(c + 2)..])}" : i))}."),
        (A(@"^Moved: (?<x>.+), (?<t>[^,]+)\.$"), m => $"نقلته: {m.Groups["x"].Value}، {When(m.Groups["t"].Value)}."), (A(@"^I'll remember that\.$"), _ => "تمام، راح أتذكر."), (A(@"^You told me: (?<x>.+)\.$"), m => $"قلت لي: {m.Groups["x"].Value}."), (A(@"^You haven't asked me to remember anything yet\.$"), _ => "ما طلبت مني أتذكر شي للحين."),
        (A(@"^Stopped\.$"), _ => "توقفت."), (A(@"^Done\.$"), _ => "تم."), (A(@"^Very well\.$"), _ => "تمام."),
    ];
    private static Regex A(string p) => new(p, RegexOptions.Compiled);

    /// <summary>The answer in Arabic, for the ones that are always worded the same. Null: it stays in English.</summary>
    public static string? Answer(string english)
    {
        foreach (var (pattern, say) in Answers) if (pattern.Match(english) is { Success: true } m) return say(m);
        return null;
    }

    internal static string When(string t)
    {
        t = Regex.Replace(t, @"\bat (\d{1,2}(?::\d{2})?) (AM|PM)", m => $"الساعة {m.Groups[1].Value} {(m.Groups[2].Value == "AM" ? "صباحاً" : "مساءً")}");
        t = Regex.Replace(t, @"\b1 (minute|hour|second)\b|\b2 (minutes|hours|seconds)\b", m => m.Value switch { "1 minute" => "دقيقة", "1 hour" => "ساعة", "1 second" => "ثانية", "2 minutes" => "دقيقتين", "2 hours" => "ساعتين", _ => "ثانيتين" });
        foreach (var (en, ar) in new[]
        {
            ("every weekday", "كل يوم عمل"), ("every weekend", "كل نهاية أسبوع"), ("every day", "كل يوم"), ("every month on day", "كل شهر يوم"), ("every hour", "كل ساعة"), ("every", "كل"), ("tomorrow", "بكرة"), ("today", "اليوم"), ("in a moment", "بعد لحظات"), (", starting", "، من"), ("starting", "من"),
            ("minutes", "دقيقة"), ("minute", "دقيقة"), ("hours", "ساعات"), ("hour", "ساعة"), ("seconds", "ثانية"), ("Sunday", "الأحد"), ("Monday", "الاثنين"), ("Tuesday", "الثلاثاء"), ("Wednesday", "الأربعاء"), ("Thursday", "الخميس"), ("Friday", "الجمعة"), ("Saturday", "السبت"), ("days", "أيام"), ("left", "باقي"), ("and", "و"), ("on", "يوم"),
        }) t = Regex.Replace(t, $@"\b{en}\b|(?<=^|\s){Regex.Escape(en)}(?=\s|$)", ar);
        return t;
    }

    [GeneratedRegex(@"[\u064B-\u0652\u0640]")]
    private static partial Regex Marks();
}
