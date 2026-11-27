using System.Globalization;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Everyday;

/// <summary>
/// Unit conversions, offline: lengths, weights, volumes, speeds and temperatures. A fixed table and plain
/// arithmetic; nothing is looked up. Money isn't here, because it needs live exchange rates.
/// </summary>
public static partial class Units
{
    public sealed record Conversion(bool Ok, string Text);

    private enum Kind { Length, Mass, Volume, Speed, Temperature }

    /// <summary>A unit and how many base units it is (base: metre, gram, litre, metre per second).</summary>
    private sealed record Unit(Kind Kind, string Symbol, double ToBase);

    private static readonly Dictionary<string, Unit> Table = Build();

    private static Dictionary<string, Unit> Build()
    {
        var table = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
        void Add(Kind kind, string symbol, double toBase, params string[] names)
        {
            var unit = new Unit(kind, symbol, toBase);
            foreach (var name in names) table[name] = unit;
        }

        Add(Kind.Length, "mm", 0.001, "mm", "millimetre", "millimetres", "millimeter", "millimeters");
        Add(Kind.Length, "cm", 0.01, "cm", "centimetre", "centimetres", "centimeter", "centimeters");
        Add(Kind.Length, "m", 1, "m", "metre", "metres", "meter", "meters");
        Add(Kind.Length, "km", 1000, "km", "kilometre", "kilometres", "kilometer", "kilometers");
        Add(Kind.Length, "in", 0.0254, "inch", "inches");
        Add(Kind.Length, "ft", 0.3048, "ft", "foot", "feet");
        Add(Kind.Length, "yd", 0.9144, "yd", "yard", "yards");
        Add(Kind.Length, "mi", 1609.344, "mi", "mile", "miles");

        Add(Kind.Mass, "mg", 0.001, "mg", "milligram", "milligrams");
        Add(Kind.Mass, "g", 1, "g", "gram", "grams");
        Add(Kind.Mass, "kg", 1000, "kg", "kilo", "kilos", "kilogram", "kilograms");
        Add(Kind.Mass, "t", 1_000_000, "tonne", "tonnes", "metric ton", "metric tons");
        Add(Kind.Mass, "oz", 28.349523125, "oz", "ounce", "ounces");
        Add(Kind.Mass, "lb", 453.59237, "lb", "lbs", "pound", "pounds");
        Add(Kind.Mass, "st", 6350.29318, "stone", "stones");

        Add(Kind.Volume, "ml", 0.001, "ml", "millilitre", "millilitres", "milliliter", "milliliters");
        Add(Kind.Volume, "l", 1, "l", "litre", "litres", "liter", "liters");
        Add(Kind.Volume, "tsp", 0.00492892159375, "tsp", "teaspoon", "teaspoons");
        Add(Kind.Volume, "tbsp", 0.01478676478125, "tbsp", "tablespoon", "tablespoons");
        Add(Kind.Volume, "fl oz", 0.0295735295625, "fl oz", "fluid ounce", "fluid ounces");
        Add(Kind.Volume, "cup", 0.2365882365, "cup", "cups");
        Add(Kind.Volume, "pint", 0.473176473, "pint", "pints");
        Add(Kind.Volume, "quart", 0.946352946, "quart", "quarts");
        Add(Kind.Volume, "gal", 3.785411784, "gal", "gallon", "gallons");

        Add(Kind.Speed, "m/s", 1, "m/s", "metres per second", "meters per second");
        Add(Kind.Speed, "km/h", 1000.0 / 3600, "km/h", "kph", "kmh", "kilometres per hour", "kilometers per hour", "km per hour");
        Add(Kind.Speed, "mph", 0.44704, "mph", "miles per hour", "mile per hour");
        Add(Kind.Speed, "kn", 0.514444, "kn", "knot", "knots", "kt");

        Add(Kind.Temperature, "°C", 0, "c", "°c", "celsius", "centigrade", "degrees celsius", "degrees c", "degree c");
        Add(Kind.Temperature, "°F", 0, "f", "°f", "fahrenheit", "degrees fahrenheit", "degrees f", "degree f");
        Add(Kind.Temperature, "K", 0, "k", "kelvin");
        return table;
    }

    [GeneratedRegex(@"^(?:(?:what(?:'s| is)|how many|how much is|how much|convert|change)\s+)?(?<n>[+-]?\d+(?:\.\d+)?)\s*(?<from>[a-z°/][a-z°/ ]*?)\s+(?:in|to|into)\s+(?<to>[a-z°/][a-z°/ ]*?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Sentence();

    /// <summary>
    /// "5 miles in km", "what's 100 f to c": true only when the sentence has a number and two units JARVIS knows.
    /// Anything else (e.g. "2 to the power of 10") is left to the other routes.
    /// </summary>
    public static bool TryParse(string text, out double value, out string from, out string to)
    {
        value = 0;
        from = "";
        to = "";
        var s = text.Trim().TrimEnd('?', '.', '!').Trim();
        if (Sentence().Match(s) is not { Success: true } m) return false;
        from = m.Groups["from"].Value.Trim();
        to = m.Groups["to"].Value.Trim();
        if (!Table.ContainsKey(from) || !Table.ContainsKey(to)) return false;
        return double.TryParse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static Conversion Convert(double value, string from, string to)
    {
        if (!Table.TryGetValue(from.Trim(), out var a)) return new Conversion(false, $"I don't know the unit \"{from.Trim()}\".");
        if (!Table.TryGetValue(to.Trim(), out var b)) return new Conversion(false, $"I don't know the unit \"{to.Trim()}\".");
        if (a.Kind != b.Kind)
            return new Conversion(false, $"{a.Symbol} and {b.Symbol} don't convert: one is a {KindWord(a.Kind)}, the other a {KindWord(b.Kind)}.");
        var result = a.Kind == Kind.Temperature ? Temperature(value, a.Symbol, b.Symbol) : value * a.ToBase / b.ToBase;
        return new Conversion(true, $"{Num(value)} {a.Symbol} is {Num(result)} {b.Symbol}.");
    }

    private static double Temperature(double value, string fromSymbol, string toSymbol)
    {
        var kelvin = fromSymbol switch { "°C" => value + 273.15, "°F" => (value - 32) * 5 / 9 + 273.15, _ => value };
        return toSymbol switch { "°C" => kelvin - 273.15, "°F" => (kelvin - 273.15) * 9 / 5 + 32, _ => kelvin };
    }

    private static string KindWord(Kind kind) => kind switch
    {
        Kind.Length => "length",
        Kind.Mass => "weight",
        Kind.Volume => "volume",
        Kind.Speed => "speed",
        _ => "temperature",
    };

    // Rounded to four places; adding 0.0 turns a negative zero into zero.
    private static string Num(double x) => (Math.Round(x, 4) + 0.0).ToString("0.####", CultureInfo.InvariantCulture);
}
