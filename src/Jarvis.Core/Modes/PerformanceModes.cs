namespace Jarvis.Core.Modes;

public enum PerformanceMode { Standby, Gaming, Normal, MaximumAI }

/// <summary>How long the local model stays in video memory.</summary>
public enum ModelResidency
{
    /// <summary>Unloaded now; loaded for a request and unloaded right after.</summary>
    OnDemand,
    /// <summary>Loaded on first use, then kept warm for a while.</summary>
    KeepWarm,
    /// <summary>Loaded now and kept loaded.</summary>
    Preload,
}

public sealed record ModePolicy(
    PerformanceMode Mode,
    string Label,
    bool Hud,
    ModelResidency Model,
    bool UnpromptedSpeech);

public static class PerformanceModes
{
    public static ModePolicy Policy(PerformanceMode mode) => mode switch
    {
        PerformanceMode.Standby => new(mode, "Standby", Hud: false, ModelResidency.OnDemand, UnpromptedSpeech: false),
        PerformanceMode.Gaming => new(mode, "Gaming", Hud: false, ModelResidency.OnDemand, UnpromptedSpeech: false),
        PerformanceMode.Normal => new(mode, "Normal", Hud: true, ModelResidency.KeepWarm, UnpromptedSpeech: true),
        PerformanceMode.MaximumAI => new(mode, "Maximum AI", Hud: true, ModelResidency.Preload, UnpromptedSpeech: true),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>A running game always wins over the mode the owner picked, and gives it back when the game closes.</summary>
    public static PerformanceMode Effective(PerformanceMode chosen, bool gameRunning) =>
        gameRunning ? PerformanceMode.Gaming : chosen;

    public static bool TryParse(string? text, out PerformanceMode mode)
    {
        switch (text?.Trim().ToLowerInvariant().Replace(" ", "_").Replace("-", "_"))
        {
            case "standby": mode = PerformanceMode.Standby; return true;
            case "gaming": mode = PerformanceMode.Gaming; return true;
            case "normal": mode = PerformanceMode.Normal; return true;
            case "maximum_ai" or "max_ai" or "maximum" or "max": mode = PerformanceMode.MaximumAI; return true;
            default: mode = PerformanceMode.Normal; return false;
        }
    }
}
