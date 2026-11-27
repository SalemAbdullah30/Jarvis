using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Everyday;

/// <summary>
/// Plain arithmetic for "what's 15 percent of 80" or "12 times 4": spoken words become operators, then a
/// small recursive-descent parser works it out. No eval, no code runs.
/// </summary>
public static partial class Calculator
{
    public readonly record struct Result(bool Ok, double Value, string? Error);

    public static Result Evaluate(string expression)
    {
        var text = ToSymbols(expression);
        if (text.Length == 0 || text.Length > 200) return new(false, 0, "Say a sum like 12 times 4.");
        if (!AllowedChars().IsMatch(text)) return new(false, 0, "I can only work out sums with numbers and + - × ÷ ^ % brackets.");
        try
        {
            var value = new Parser(text).ParseAll();
            if (double.IsNaN(value) || double.IsInfinity(value)) return new(false, 0, "That doesn't come out to a number.");
            return new(true, value, null);
        }
        catch (FormatException e)
        {
            return new(false, 0, e.Message);
        }
    }

    /// <summary>True when the sum actually does something (not just a bare number).</summary>
    public static bool HasOperator(string expression) => OperatorChar().IsMatch(ToSymbols(expression));

    /// <summary>How a number is said or shown: whole numbers bare, decimals trimmed, no exponent for normal sizes.</summary>
    public static string Show(double value)
    {
        if (Math.Abs(value) >= 1e15) return value.ToString("G6", CultureInfo.InvariantCulture);
        return Math.Round(value, 10).ToString("0.##########", CultureInfo.InvariantCulture);
    }

    /// <summary>Turns spoken maths into the symbols the parser reads. Lower case in, symbols out.</summary>
    public static string ToSymbols(string expression)
    {
        var s = expression.ToLowerInvariant().Trim().TrimEnd('?', '.', '!', '=');
        s = LeadWords().Replace(s, "");
        s = TrailWords().Replace(s, "");
        s = s.Replace("to the power of", "^").Replace("raised to", "^").Replace("to the power", "^");
        s = Squared().Replace(s, "^2");
        s = Cubed().Replace(s, "^3");
        s = PercentOf().Replace(s, "%*");
        s = s.Replace("multiplied by", "*").Replace("divided by", "/").Replace("times", "*").Replace("plus", "+").Replace("minus", "-");
        s = TimesX().Replace(s, "*");
        s = PointWord().Replace(s, ".");
        return CollapseSpaces().Replace(s, " ").Trim();
    }

    private sealed class Parser(string text)
    {
        private int _at;

        public double ParseAll()
        {
            var v = Expr();
            Skip();
            if (_at < text.Length) throw new FormatException($"I couldn't read the sum past \"{text[_at..]}\".");
            return v;
        }

        private double Expr()
        {
            var v = Term();
            for (Skip(); _at < text.Length && text[_at] is '+' or '-'; Skip())
            {
                var op = text[_at++];
                var r = Term();
                v = op == '+' ? v + r : v - r;
            }
            return v;
        }

        private double Term()
        {
            var v = Power();
            for (Skip(); _at < text.Length && text[_at] is '*' or '/'; Skip())
            {
                var op = text[_at++];
                var r = Power();
                if (op == '/')
                {
                    if (r == 0) throw new FormatException("You can't divide by zero.");
                    v /= r;
                }
                else v *= r;
            }
            return v;
        }

        private double Power()
        {
            var b = Unary();
            Skip();
            if (_at < text.Length && text[_at] == '^')
            {
                _at++;
                return Math.Pow(b, Power()); // right-associative: 2^3^2 is 2^9
            }
            return b;
        }

        private double Unary()
        {
            Skip();
            if (_at < text.Length && text[_at] == '-') { _at++; return -Unary(); }
            if (_at < text.Length && text[_at] == '+') { _at++; return Unary(); }
            return Postfix();
        }

        private double Postfix()
        {
            var v = Primary();
            while (_at < text.Length && text[_at] == '%') { _at++; v /= 100; }
            return v;
        }

        private double Primary()
        {
            Skip();
            if (_at < text.Length && text[_at] == '(')
            {
                _at++;
                var inner = Expr();
                Skip();
                if (_at >= text.Length || text[_at] != ')') throw new FormatException("A bracket is missing its partner.");
                _at++;
                return inner;
            }
            var start = _at;
            while (_at < text.Length && (char.IsDigit(text[_at]) || text[_at] == '.')) _at++;
            if (start == _at) throw new FormatException("I need a number there.");
            if (!double.TryParse(text[start.._at], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                throw new FormatException("That number doesn't look right.");
            return n;
        }

        private void Skip()
        {
            while (_at < text.Length && text[_at] == ' ') _at++;
        }
    }

    [GeneratedRegex(@"^(?:(?:what(?:'s| is)|calculate|work out|how much is|quick math)\s+)")]
    private static partial Regex LeadWords();

    [GeneratedRegex(@"\s+(?:equals|equal to|is)$")]
    private static partial Regex TrailWords();

    [GeneratedRegex(@"\s*squared\b")]
    private static partial Regex Squared();

    [GeneratedRegex(@"\s*cubed\b")]
    private static partial Regex Cubed();

    [GeneratedRegex(@"\s*percent of\s*")]
    private static partial Regex PercentOf();

    [GeneratedRegex(@"(?<=\d)\s*x\s*(?=[\d(])")]
    private static partial Regex TimesX();

    [GeneratedRegex(@"(?<=\d)\s*point\s*(?=\d)")]
    private static partial Regex PointWord();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex CollapseSpaces();

    [GeneratedRegex(@"^[\d\s\.\+\-\*/\^%\(\)]+$")]
    private static partial Regex AllowedChars();

    [GeneratedRegex(@"[\+\-\*/\^%]")]
    private static partial Regex OperatorChar();
}
