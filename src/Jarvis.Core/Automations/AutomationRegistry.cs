using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Core.Automations;

/// <summary>Something a workflow needs to be told: filled in from {name} in a phrase, or its default.</summary>
public sealed class AutomationParameter
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>text, number or choice.</summary>
    public string Type { get; set; } = "text";
    public bool Required { get; set; } = true;
    public string? Default { get; set; }
    public int MaxLength { get; set; } = 200;
    public double? Min { get; set; }
    public double? Max { get; set; }
    public List<string> Options { get; set; } = [];
    /// <summary>What a text has to look like. A phrase that would fill it with something else isn't this workflow's ("is my server up" isn't a website).</summary>
    public string Pattern { get; set; } = "";

    public bool Fits(string said) => Pattern.Length == 0 || Regex.IsMatch(said.Trim(), Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>What he said as this parameter's value, or what's wrong with it.</summary>
    public (object? Value, string? Problem) Read(string said)
    {
        said = said.Trim();
        switch (Type)
        {
            case "number":
                if (!double.TryParse(said, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n)) return (null, $"the {Spoken} has to be a number");
                if (n < Min || n > Max) return (null, $"the {Spoken} has to be {(Min is { } low && Max is { } high ? $"between {low} and {high}" : Min is { } least ? $"at least {least}" : $"at most {Max}")}");
                return (n, null);
            case "choice":
                return Options.FirstOrDefault(o => o.Equals(said, StringComparison.OrdinalIgnoreCase)) is { } one ? (one, null) : (null, $"the {Spoken} has to be {string.Join(" or ", Options)}");
            default:
                return said.Length == 0 ? (null, $"the {Spoken} is missing") : said.Length > MaxLength ? (null, $"the {Spoken} is too long") : (said, null);
        }
    }

    public string Spoken => Name.Replace('_', ' ');
}

/// <summary>One approved n8n workflow. What isn't in the list can't be run, whoever asks.</summary>
public sealed class Automation
{
    /// <summary>Anyone JARVIS listens to, no question first: only for workflows that read or report.</summary>
    public const string Anyone = "anyone";
    /// <summary>Only the owner: his phone, the server's own command line, or his recorded voice.</summary>
    public const string OwnerOnly = "owner";
    /// <summary>Only the owner, and only after a yes to exactly this.</summary>
    public const string Confirm = "confirm";

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The webhook's path in n8n, without /webhook/.</summary>
    public string Path { get; set; } = "";
    /// <summary>anyone, owner or confirm. Left out, it's the strictest.</summary>
    public string Permission { get; set; } = Confirm;
    /// <summary>What he says to run it. {name} stands for a parameter: "add {item} to my shopping list".</summary>
    public List<string> Phrases { get; set; } = [];
    /// <summary>Words that hint at this workflow when no phrase fits: only then the model is asked whether he means it.</summary>
    public List<string> Hints { get; set; } = [];
    public List<AutomationParameter> Parameters { get; set; } = [];
    public double TimeoutSeconds { get; set; } = 10;
    /// <summary>Its answer is for him only: read out, but not kept in JARVIS's log.</summary>
    public bool Private { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>The approved workflows and where n8n is: config/automations.json. A list with a mistake in it isn't used at all.</summary>
public sealed partial class AutomationRegistry
{
    /// <summary>The workflow behind "check your automation system".</summary>
    public const string CheckId = "connection-check";

    public string N8nUrl { get; set; } = "http://127.0.0.1:5678";
    public List<Automation> Workflows { get; set; } = [];

    public Automation? Find(string id) => Workflows.FirstOrDefault(w => w.Enabled && w.Id == id);

    public static AutomationRegistry Load(string file, out string? problem)
    {
        problem = null;
        // The workflows that come with JARVIS (scripts/linux/n8n/workflows) are in automations.d; his own list goes first and wins.
        var shipped = Path.Combine(Path.ChangeExtension(file, ".d"), "assistant.json");
        var mine = One(file, out problem);
        if (One(shipped, out var bad) is { Workflows.Count: > 0 } more)
        {
            var both = new AutomationRegistry { N8nUrl = mine.N8nUrl, Workflows = [.. mine.Workflows, .. more.Workflows.Where(w => mine.Workflows.All(m => m.Id != w.Id))] };
            if ((bad = both.Problem()) is null) return both;
        }
        problem ??= bad;
        return mine;
    }

    private static AutomationRegistry One(string file, out string? problem)
    {
        problem = null;
        if (!File.Exists(file)) return new();
        try
        {
            var read = Parse(File.ReadAllText(file));
            return (problem = read.Problem()) is null ? read : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return new();
        }
    }

    public static AutomationRegistry Parse(string json) => JsonSerializer.Deserialize<AutomationRegistry>(json, Jarvis.Core.Config.JarvisConfig.JsonOptions) ?? new();

    public string? Problem()
    {
        // The key goes with every request, so only ever to this machine.
        if (!Uri.TryCreate(N8nUrl, UriKind.Absolute, out var url) || url.Scheme != "http" || !IPAddress.TryParse(url.Host.Trim('[', ']'), out var ip) || !IPAddress.IsLoopback(ip) || url.PathAndQuery != "/" || url.UserInfo.Length > 0)
            return "n8n_url must be this machine, like http://127.0.0.1:5678";
        if (Workflows.Select(w => w.Id).Distinct().Count() != Workflows.Count) return "two workflows have the same id";
        foreach (var w in Workflows)
        {
            if (!Id().IsMatch(w.Id)) return $"\"{w.Id}\" isn't a usable id (small letters, digits and -)";
            if (w.Name.Length == 0 || w.Description.Length == 0) return $"{w.Id}: needs a name and a description";
            if (!WebhookPath().IsMatch(w.Path)) return $"{w.Id}: path must be the webhook's path, like jarvis/v1/name";
            if (w.Permission is not (Automation.Anyone or Automation.OwnerOnly or Automation.Confirm)) return $"{w.Id}: permission must be anyone, owner or confirm";
            if (w.TimeoutSeconds is not (>= 1 and <= 120)) return $"{w.Id}: timeout_seconds must be between 1 and 120";
            if (w.Parameters.Select(p => p.Name).Distinct().Count() != w.Parameters.Count) return $"{w.Id}: two parameters have the same name";
            foreach (var p in w.Parameters)
            {
                if (!ParameterName().IsMatch(p.Name) || p.Name == N8nClient.RequestId) return $"{w.Id}: \"{p.Name}\" isn't a usable parameter name";
                if (p.Type is not ("text" or "number" or "choice")) return $"{w.Id}: {p.Name}: type must be text, number or choice";
                try { p.Fits("x"); } catch (Exception ex) when (ex is ArgumentException) { return $"{w.Id}: {p.Name}: the pattern isn't a usable expression"; }
                if (p.Type == "choice" && p.Options.Count == 0) return $"{w.Id}: {p.Name}: a choice needs options";
                if (p.Default is { } d && p.Read(d).Problem is { } wrong) return $"{w.Id}: {p.Name}: the default doesn't fit ({wrong})";
            }
            foreach (var phrase in w.Phrases)
            {
                var used = Placeholder().Matches(phrase).Select(m => m.Groups[1].Value).ToList();
                if (Placeholder().Replace(phrase, "").Count(char.IsLetter) < 4 && !(used.Count > 1 && used.All(u => w.Parameters.Any(p => p.Name == u && p.Pattern.Length > 0)))) return $"{w.Id}: the phrase \"{phrase}\" is too loose";
                if (used.Distinct().Count() != used.Count || used.Any(u => w.Parameters.All(p => p.Name != u))) return $"{w.Id}: the phrase \"{phrase}\" names a parameter that isn't there, or one twice";
            }
        }
        var twice = Workflows.SelectMany(w => w.Phrases).GroupBy(p => p.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        return twice is null ? null : $"the phrase \"{twice.Key}\" is there twice";
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,40}\z")]
    private static partial Regex Id();
    [GeneratedRegex(@"^[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+){0,8}\z")]
    private static partial Regex WebhookPath();
    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,30}\z")]
    private static partial Regex ParameterName();
    [GeneratedRegex(@"\{([a-z0-9_]+)\}")]
    internal static partial Regex Placeholder();
}
