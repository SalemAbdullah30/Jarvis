namespace Jarvis.Core.Config;

/// <summary>
/// The name JARVIS uses for the person he works for. Set from owner_name in config/jarvis.json at startup.
/// The code and persona say "Salem" as a placeholder; <see cref="Fill"/> swaps it for the owner's name,
/// so nobody else's install says someone else's name.
/// </summary>
public static class Owner
{
    public const string DefaultName = "Sir";
    public const string Placeholder = "Salem";

    private static string _name = DefaultName;

    public static string Name
    {
        get => _name;
        set => _name = Valid(value) ? value.Trim() : DefaultName;
    }

    /// <summary>A name JARVIS can say out loud: letters, a space or an apostrophe, up to 40 characters.</summary>
    public static bool Valid(string? name)
    {
        var t = (name ?? "").Trim();
        return t.Length is >= 1 and <= 40 && t.All(c => char.IsLetter(c) || c is ' ' or '\'' or '-');
    }

    public static string Fill(string? text) =>
        string.IsNullOrEmpty(text) ? text ?? "" : text.Replace(Placeholder, Name, StringComparison.Ordinal);
}
