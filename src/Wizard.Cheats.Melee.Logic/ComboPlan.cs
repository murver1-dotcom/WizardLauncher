// layer: game | responsibility: pure martial-arts intent sequences and divergence restart
namespace Wizard.Cheats.Melee.Logic;

public enum MeleeIntent
{
    Harm,
    HarmLight,
    Disarm,
    Grab,
    Hug,
}

public sealed class ComboPlan
{
    private readonly List<MeleeIntent> _steps = new();
    private int _index;

    public IReadOnlyList<MeleeIntent> Steps => _steps;
    public int Index => _index;
    public bool Complete => _index >= _steps.Count;
    public MeleeIntent? Current => Complete ? null : _steps[_index];

    public void Set(IEnumerable<MeleeIntent> steps)
    {
        _steps.Clear();
        _steps.AddRange(steps);
        _index = 0;
    }

    public void Restart() => _index = 0;

    public void Advance()
    {
        if (!Complete)
            _index++;
    }

    public bool MatchesPrefix(IReadOnlyList<MeleeIntent> lastAttacks)
    {
        if (lastAttacks.Count > _index)
            return false;

        for (var i = 0; i < lastAttacks.Count; i++)
        {
            if (!_steps[i].Equals(lastAttacks[i]))
                return false;
        }

        return true;
    }

    public void SyncFromLastAttacks(IReadOnlyList<MeleeIntent> lastAttacks)
    {
        if (!MatchesPrefix(lastAttacks))
        {
            Restart();
            return;
        }

        _index = lastAttacks.Count;
    }

    public static IReadOnlyList<MeleeIntent> DefaultStanding() =>
        [MeleeIntent.Harm, MeleeIntent.Harm, MeleeIntent.Disarm];

    /// <summary>Crashing Waves (#2) — standing only (Harm+Disarm).</summary>
    public static IReadOnlyList<MeleeIntent> CarpWaves() =>
        [MeleeIntent.Harm, MeleeIntent.Disarm];

    /// <summary>Knee Haul / Киль-Хол (#1) — downed: stun + disarm (Harm+Grab).</summary>
    public static IReadOnlyList<MeleeIntent> CarpKneeHaul() =>
        [MeleeIntent.Harm, MeleeIntent.Grab];

    /// <summary>Gnashing Teeth (#3) — downed+stunned finish (Harm+Harm).</summary>
    public static IReadOnlyList<MeleeIntent> CarpGnashing() =>
        [MeleeIntent.Harm, MeleeIntent.Harm];

    // Back-compat aliases used by older tests/callers.
    public static IReadOnlyList<MeleeIntent> CarpStanding() => CarpWaves();
    public static IReadOnlyList<MeleeIntent> CarpProne() => CarpGnashing();

    /// <summary>Capoeira SpinKick — standing knockdown (Grab+Harm+Disarm+Harm).</summary>
    public static IReadOnlyList<MeleeIntent> CapoeiraSpinKick() =>
        [MeleeIntent.Grab, MeleeIntent.Harm, MeleeIntent.Disarm, MeleeIntent.Harm];

    /// <summary>Capoeira CircleKick — grind downed target (Disarm+Disarm+Harm).</summary>
    public static IReadOnlyList<MeleeIntent> CapoeiraCircleKick() =>
        [MeleeIntent.Disarm, MeleeIntent.Disarm, MeleeIntent.Harm];

    /// <summary>Capoeira KickUp — get up from prone (Disarm+Disarm on self).</summary>
    public static IReadOnlyList<MeleeIntent> CapoeiraKickUp() =>
        [MeleeIntent.Disarm, MeleeIntent.Disarm];

    /// <summary>
    /// Mimejutsu Silent Execution (#1 in guidebook) — only combo we run for Mimejutsu.
    /// Goob: Harm → Grab → Harm → Disarm (bone break on selected limb).
    /// </summary>
    public static IReadOnlyList<MeleeIntent> MimeSilentExecution() =>
        [MeleeIntent.Harm, MeleeIntent.Grab, MeleeIntent.Harm, MeleeIntent.Disarm];

    /// <summary>CQC Pressure — strip active hand (Disarm → Grab).</summary>
    public static IReadOnlyList<MeleeIntent> CqcPressure() =>
        [MeleeIntent.Disarm, MeleeIntent.Grab];

    /// <summary>CQC Restrain / Удержание — stam grind (Grab → Grab).</summary>
    public static IReadOnlyList<MeleeIntent> CqcRestrain() =>
        [MeleeIntent.Grab, MeleeIntent.Grab];

    /// <summary>CQC Kick / Пинок — finish stam-crit (Harm → Harm).</summary>
    public static IReadOnlyList<MeleeIntent> CqcKick() =>
        [MeleeIntent.Harm, MeleeIntent.Harm];

    public static bool StyleOutranksHeldWeapon(int weaponRank, bool styleKnown) =>
        styleKnown && weaponRank <= 2;
}

/// <summary>CQC script phase for tests and logging.</summary>
public enum CqcPhase : byte
{
    Pressure,
    Restrain,
    Kick,
}

public static class CqcPlan
{
    /// <summary>
    /// Weapon in hand → Pressure. Stam-crit (and not hard-crit) → Kick.
    /// Else if still fighting → Restrain. Hard-crit → Kick finish.
    /// </summary>
    public static CqcPhase Pick(bool hasWeapon, bool stamCrit, bool hardCrit)
    {
        if (hasWeapon)
            return CqcPhase.Pressure;
        if (hardCrit)
            return CqcPhase.Kick;
        if (stamCrit)
            return CqcPhase.Kick;
        return CqcPhase.Restrain;
    }

    public static IReadOnlyList<MeleeIntent> Steps(CqcPhase phase) => phase switch
    {
        CqcPhase.Pressure => ComboPlan.CqcPressure(),
        CqcPhase.Kick => ComboPlan.CqcKick(),
        _ => ComboPlan.CqcRestrain(),
    };
}

/// <summary>Body-part cycle for Mimejutsu Silent Execution: hands → legs → head → arms.</summary>
public enum MimBodyCycle : byte
{
    Hands = 0,
    Legs = 1,
    Head = 2,
    Arms = 3,
}

public static class MimBodyCycleUtil
{
    public static MimBodyCycle Next(MimBodyCycle current) =>
        (MimBodyCycle)(((int)current + 1) % 4);

    public static string Label(MimBodyCycle part) => part switch
    {
        MimBodyCycle.Hands => "hands",
        MimBodyCycle.Legs => "legs",
        MimBodyCycle.Head => "head",
        MimBodyCycle.Arms => "arms",
        _ => "hands",
    };
}
