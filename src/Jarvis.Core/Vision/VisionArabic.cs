using System.Text.RegularExpressions;

namespace Jarvis.Core.Vision;

/// <summary>
/// Arabic about the cameras (standard, Gulf and some Egyptian and Levantine), word for word into the English that <see cref="VisionTalk"/> reads. Not a translation he'd
/// hear: only what is looked at, what is asked and when. Words it doesn't know stay as they are, so a new way of putting it still works by the words it does know.
/// </summary>
internal static class VisionArabic
{
    private static readonly (Regex From, string To)[] Words =
    [
        // Several words first.
        W("مره (?:ثانيه|اخري|تانيه|كمان)|من جديد|كمان مره|بعد مره", "again"), W("قبل (?:شوي|شويه|قليل|دقيقه|دقايق|دقائق|لحظه)|من شوي|سابقا|في السابق", "earlier"),
        W("(?:ما ?زلت|لا ?زلت|لسه ?اني|لساتني|بعدني|للحين انا)", "am i still"), W("(?:لسه|للحين|ما ?زال|لا ?زال|لسا)", "still"), W("نفس (?:الشي|الشيء|الحركه|الوضع)", "the same thing"),
        W("(?:انظر|طالع|ناظر|بص|شوف|شيك) (?:الي|علي|لي)(?! مكتب| طاول| ال)", "look at me"), W("(?:خذ|خد|الق|القي) (?:نظره|لقطه|صوره)", "take a look"),
        W("(?:قل|قول|قولي|خبر|حك|احك) لي|قلي|قللي|خبرني|علمني|قولي", "tell me"), W("(?:شو|شنو|وش|ايش|اش) (?:في|فيه)", "what is"), W("(?:كيف|شلون|ازاي) (?:ابدو|شكلي|مظهري|طالع)", "how do i look"),
        W("قدام(?:ك|ي)|امام(?:ك|ي)", "in front of you"), W("وراي|خلفي|ورايي", "behind me"), W("حول(?:ك|ي)", "around you"),
        W("(?:هل )?(?:في|فيه|اكو|يوجد|هناك) (?:اي )?(?:شي|شيء)", "is there anything"),
        // Looking.
        W("(?:شوف|طالع|ناظر|انظر|راقب|شيك علي|بص علي)ني|شوفني", "look at me"), W("(?:تقدر |تستطيع |ممكن |فيك )?(?:تشوفني|تراني|شايفني|تشوفنا|بتشوفني)", "can you see me"), W("شفتني|رايتني", "did you see me"),
        W("(?:تقدر |تستطيع |ممكن )?(?:تشوف|تري|شايف|تلاحظ|بتشوف|يبان)", "do you see"), W("شفت|رايت|لاحظت", "did you see"), W("شوف|شوفي|طالع|ناظر|انظر|بص|شيك|راقب|تفرج", "look at"),
        W("اوصف|وصف|صف", "describe"), W("(?:تقدر |تستطيع |ممكن )?(?:اقرا|تقرا|تقراي|قراءه)", "read"), W("مكتوب", "written"),
        // Himself.
        W("(?:اللي |الذي )?(?:ماسكه?|شايله?|حامله?|احمله?|امسكه?)", "am i holding"), W("لابسه?|البس|مرتدي|ارتدي", "am i wearing"), W("(?:قاعد |جالس |عم )?(?:اسوي|افعل|اعمل|مسوي|بعمل)", "am i doing"),
        W("(?:هل )?(?:انا )?(?:قاعد|جالس)", "am i sitting"), W("(?:انا )?واقف", "am i standing"), W("(?:انا )?(?:ابتسم|مبتسم)", "am i smiling"), W("(?:انا )?(?:الوح|ااشر|اشر)", "am i waving"),
        W("(?:ب|في )?(?:ايدي|يدي|ايديني|يديني|كفي)", "in my hand"), W("اصابعي|اصبعي", "my fingers"), W("وجهي", "my face"), W("شعري", "my hair"), W("لحيتي", "my beard"), W("عيوني|عيني", "my eyes"),
        W("قميصي|بلوزتي|دشداشتي|ثوبي", "my shirt"), W("ملابسي|هدومي|لبسي|ثيابي", "my clothes"), W("نظارتي", "my glasses"), W("انا", "i"), W("كنت", "was i"),
        // Places and cameras.
        W("(?:ع|عل|علي |فوق |في |ب)(?:ال)?(?:مكتبي|طاولتي|مكتب|طاوله|ديسك|ترابيزه)", "on my desk"), W("(?:لل|ل|ال)?(?:مكتبي|طاولتي|مكتب|طاوله|ديسك|ترابيزه)", "my desk"),
        W("(?:ال|لل|ل|بال|ب)?(?:كاميرا|كاميره|كاميرات|كام|كمره)", "camera"), W("(?:ال)?(?:ثانيه|تانيه|اخري)", "other"), W("(?:ال)?(?:غرفه|مكان|صاله|حجره)", "the room"),
        W("بدل|غير|حول|اقلب|انتقل|تبديل|استخدم|استعمل", "switch"), W("ارجع|رجع|عد|رد", "go back"),
        // Asking, time, change.
        W("شنو|شنهو|شو|وش|ايش|اش|ماذا|ما|ايه|شني", "what"), W("وين|فين|اين", "where is"), W("كم", "how many"), W("منو|مين", "who"), W("هل", ""), W("(?:في |فيه |اكو )?(?:احد|حد|شخص)", "is anyone"), W("اي شي|شي|شيء", "anything"),
        W("(?:ال)?(?:حين|ان|هسه|هلا|دلوقتي)|حاليا|هالحين|توه", "now"), W("تغيرت?|اختلفت?|(?:ال)?(?:فرق|اختلاف|تغيير)|مختلف", "changed"), W("قبل|امس|البارحه", "earlier"), W("كانت?", "was"),
        W("هذا|هذي|هذه|هاذا|هاذي|ذا|ده|دي", "this"), W("هنا|هني", "here"), W("لون", "colour"), W("ثم|بعدين", "then"),
        // Orders for somebody else, so that the sentence isn't taken for his eyes only.
        W("ذكرني|نبهني|فكرني", "remind me"), W("افتح", "open"), W("شغل", "play"), W("سكر|اغلق|اقفل", "close"), W("حط|ضيف|اضف|سجل", "add"), W("(?:ال)?(?:شاشه|كمبيوتر)", "screen"), W("ابحث", "search"), W("ترجم", "translate"),
        W("احسن|افضل", "best"), W("اشتري|شراء", "buy"), W("سعر|بكم", "price"), W("ليش|لماذا|ليه", "why"), W("بكره|باجر|غدا", "tomorrow"),
    ];

    /// <summary>A word of its own, with "and" (و) in front or not.</summary>
    private static (Regex, string) W(string from, string to) => (new(@"(?<!\p{L})(?<and>و)?(?:" + from + @")(?!\p{L})", RegexOptions.Compiled | RegexOptions.CultureInvariant), to);

    public static string Gloss(string text)
    {
        var t = Regex.Replace(text, @"[\u064B-\u0652\u0640]", "");
        t = Regex.Replace(t, "[أإآٱ]", "ا").Replace('ة', 'ه').Replace('ى', 'ي').Replace('ؤ', 'و').Replace('ئ', 'ي').Replace('گ', 'ك');
        t = Regex.Replace(t, @"\s+", " ");
        t = Regex.Replace(t, @"(?<!\p{L})(?:يا )?(?:جارفس|جارفيس|جارفز)(?!\p{L})|(?<!\p{L})(?:لو سمحت|من فضلك|رجاء)(?!\p{L})", " ");
        foreach (var (from, to) in Words) t = from.Replace(t, m => (m.Groups["and"].Success ? " and " : " ") + to + " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        t = Regex.Replace(t, @"\b(am i still|was i) (?:am i|i) ", "$1 "); // "بعدني ماسك": one "am I" is enough
        t = Regex.Replace(t, @"\bstill am i\b", "am i still");
        return Regex.Replace(t, @"\bi am i\b", "am i").Replace("on on my desk", "on my desk").Replace("on my desk hand", "on my desk");
    }
}
