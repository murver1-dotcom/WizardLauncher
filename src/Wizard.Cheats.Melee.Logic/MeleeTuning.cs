// layer: game | responsibility: all melee cheat tuning constants in one place
namespace Wizard.Cheats.Melee.Logic;

public static class MeleeTuning
{
    public const int MaxSelection = 8;
    public const int RetryFailThreshold = 3;
    public const int RetryPauseMs = 250;
    public const int OutOfRangeDropMs = 5000;
    public const int RankingRefreshMs = 100;

    // 0 = exact weapon reach (MeleeWeaponSystem.InRange). Was 0.15 for latency slack.
    public const float RangeMargin = 0f;

    public const float WHp = 1.0f;
    public const float WThreat = 1.0f;
    public const float WArmor = 1.0f;
    public const float WDistance = 0.25f;

    /// <summary>ESP range when Eye is off (tiles).</summary>
    public const float EspRangeNear = 56f;

    /// <summary>ESP / Eye mid layer (tiles).</summary>
    public const float EspRangeMid = 96f;

    /// <summary>ESP / Eye far layer (tiles).</summary>
    public const float EspRangeFar = 128f;

    /// <summary>Soft veil alpha for Eye layers 1..3 (lower = clearer wall vision).</summary>
    public static readonly float[] EyeVeilAlpha = [0f, 0.32f, 0.22f, 0.12f];
}
