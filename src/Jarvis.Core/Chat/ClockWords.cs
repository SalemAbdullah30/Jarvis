using System.Globalization;

namespace Jarvis.Core.Chat;

/// <summary>
/// The time and the date, said from the clock (never from the model's guess). 9 Dec: "What term is it?" got the time
/// plus a line about summoning a ghost; "Show me the time" went to the model.
/// </summary>
public static class ClockWords
{
    public static string Time(DateTime now) => $"It's {now.ToString("h:mm tt", CultureInfo.InvariantCulture)}.";

    public static string Date(DateTime now) => $"It's {now.ToString("dddd, MMMM d", CultureInfo.InvariantCulture)}.";
}
