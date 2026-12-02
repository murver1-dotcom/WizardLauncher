// layer: game | responsibility: engine-free target ranking inputs
namespace Wizard.Cheats.Melee.Logic;

/// <param name="HpLeft">Remaining to crit (1 = full, 0 = at crit). Lower = kill sooner.</param>
/// <param name="Downed">Crit or dead — never auto-picked over a standing peer.</param>
public readonly record struct TargetSnapshot(
    float HpLeft,
    int WeaponRank,
    int ArmorRank,
    bool Firearm,
    bool OneHitFromCrit,
    float Distance,
    bool Downed = false);
