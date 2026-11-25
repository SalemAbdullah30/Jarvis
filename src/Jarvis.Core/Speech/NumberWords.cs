namespace Jarvis.Core.Speech;

/// <summary>Numbers as British English words ("one hundred and five"), for a voice that only reads words.</summary>
public static class NumberWords
{
    private static readonly string[] Small =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];

    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    private static readonly (long Value, string Name)[] Scales =
    [
        (1_000_000_000_000, "trillion"), (1_000_000_000, "billion"), (1_000_000, "million"), (1_000, "thousand"),
    ];

    /// <summary>Whole numbers. Uses spaces, not hyphens ("twenty one"), because the voice reads word by word.</summary>
    public static string Cardinal(long n)
    {
        if (n < 0) return "minus " + Cardinal(-n);
        if (n >= 1_000_000_000_000_000) return Digits(n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var parts = new List<string>();
        foreach (var (value, name) in Scales)
        {
            if (n < value) continue;
            parts.Add($"{BelowThousand((int)(n / value), false)} {name}");
            n %= value;
        }
        if (n > 0 || parts.Count == 0) parts.Add(BelowThousand((int)n, parts.Count > 0));
        return string.Join(" ", parts);
    }

    private static string BelowThousand(int n, bool afterScale)
    {
        if (n == 0) return "zero";
        var words = new List<string>();
        if (n >= 100)
        {
            words.Add($"{Small[n / 100]} hundred");
            n %= 100;
            if (n > 0) words.Add("and");
        }
        else if (afterScale)
        {
            words.Add("and"); // "two thousand and five"
        }
        if (n >= 20)
        {
            words.Add(Tens[n / 10]);
            if (n % 10 > 0) words.Add(Small[n % 10]);
        }
        else if (n > 0)
        {
            words.Add(Small[n]);
        }
        return string.Join(" ", words);
    }

    /// <summary>"1st" → "first", "22nd" → "twenty second".</summary>
    public static string Ordinal(long n)
    {
        var words = Cardinal(n).Split(' ');
        words[^1] = words[^1] switch
        {
            "one" => "first", "two" => "second", "three" => "third", "five" => "fifth", "eight" => "eighth",
            "nine" => "ninth", "twelve" => "twelfth",
            var w when w.EndsWith('y') => w[..^1] + "ieth",
            var w => w + "th",
        };
        return string.Join(" ", words);
    }

    /// <summary>Years read the way people say them: 1999 → nineteen ninety nine, 2026 → twenty twenty six, 2005 → two thousand and five.</summary>
    public static string Year(int year)
    {
        if (year is >= 2000 and <= 2009 || year % 1000 == 0) return Cardinal(year);
        var high = year / 100;
        var low = year % 100;
        return low == 0 ? $"{Cardinal(high)} hundred" : low < 10 ? $"{Cardinal(high)} oh {Small[low]}" : $"{Cardinal(high)} {Cardinal(low)}";
    }

    /// <summary>A clock time: 3:00 → three o'clock, 3:05 → three oh five, 15:45 → fifteen forty five.</summary>
    public static string Time(int hour, int minute, string? amPm)
    {
        var suffix = string.IsNullOrEmpty(amPm) ? "" : amPm.StartsWith('p') || amPm.StartsWith('P') ? " p m" : " a m";
        if (minute == 0) return Cardinal(hour) + (suffix.Length > 0 ? suffix : " o'clock");
        var m = minute < 10 ? $"oh {Small[minute]}" : Cardinal(minute);
        return $"{Cardinal(hour)} {m}{suffix}";
    }

    /// <summary>Each digit on its own: "0.75" decimals, version numbers.</summary>
    public static string Digits(string digits) =>
        string.Join(" ", digits.Where(char.IsAsciiDigit).Select(c => Small[c - '0']));
}
