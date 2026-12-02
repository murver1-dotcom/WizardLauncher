// layer: game | responsibility: pure math — hit % of crit pool and remaining hits-to-crit
namespace Wizard.Cheats.Melee.Logic;

/// <summary>
/// Crit-pool fractions: 1 = full HP to crit, 0 = at/over crit threshold.
/// </summary>
public static class HitToCrit
{
    /// <summary>Remaining HP fraction until crit (1 = untouched, 0 = crit).</summary>
    public static float HpLeft(float totalDamage, float critThreshold)
    {
        if (critThreshold <= 0f)
            return 0f;
        return Math.Clamp(1f - totalDamage / critThreshold, 0f, 1f);
    }

    /// <summary>Damage dealt this hit as % of the crit threshold.</summary>
    public static float HitPercent(float damageDelta, float critThreshold)
    {
        if (critThreshold <= 0f || damageDelta <= 0f)
            return 0f;
        return damageDelta / critThreshold * 100f;
    }

    /// <summary>
    /// How many more hits of the same size are needed to reach crit.
    /// Null when no positive sample hit yet.
    /// </summary>
    public static int? HitsRemaining(float damageRemaining, float lastHitDamage)
    {
        if (lastHitDamage <= 0.01f)
            return null;
        if (damageRemaining <= 0f)
            return 0;
        return (int)Math.Ceiling(damageRemaining / lastHitDamage);
    }

    /// <summary>
    /// Hits left from bar % and % removed per hit (same units the HUD shows).
    /// <paramref name="hpLeftFraction"/> is 0..1 remaining; <paramref name="hitPercent"/> is 0..100 per hit.
    /// </summary>
    public static int? HitsRemainingFromPercent(float hpLeftFraction, float hitPercent)
    {
        if (hitPercent <= 0.01f)
            return null;
        if (hpLeftFraction <= 0f)
            return 0;
        return (int)Math.Ceiling(hpLeftFraction * 100f / hitPercent);
    }

    public static float DamageRemaining(float totalDamage, float critThreshold) =>
        critThreshold <= 0f ? 0f : Math.Max(0f, critThreshold - totalDamage);
}
