// layer: game | responsibility: per-target combat snapshots for multi-row HUD (keyed by EntityUid)
using Content.Shared.Mobs;
using Robust.Shared.GameObjects;
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Holds one CombatSnapshot per tracked target. Active target uses TargetHitFeedback
/// (real hit samples); peers use the same estimation math, marked Approximate.
/// </summary>
internal static class TargetCombatStore
{
    private static readonly Dictionary<EntityUid, TargetHitFeedback.CombatSnapshot> Snaps = new();

    public static void Clear() => Snaps.Clear();

    public static void TickAll(EntityUid player, IReadOnlyList<EntityUid> selection, EntityUid active)
    {
        // Drop stale.
        List<EntityUid>? dead = null;
        foreach (var uid in Snaps.Keys)
        {
            var keep = false;
            for (var i = 0; i < selection.Count; i++)
            {
                if (selection[i].Equals(uid))
                {
                    keep = true;
                    break;
                }
            }

            if (keep)
                continue;
            dead ??= new List<EntityUid>();
            dead.Add(uid);
        }

        if (dead is not null)
        {
            foreach (var uid in dead)
                Snaps.Remove(uid);
        }

        TargetHitFeedback.Tick(player, active);

        for (var i = 0; i < selection.Count; i++)
        {
            var uid = selection[i];
            if (uid.Equals(active) && TargetHitFeedback.TryGetCombatSnapshot(uid, out var activeSnap))
            {
                Snaps[uid] = activeSnap;
                continue;
            }

            Snaps[uid] = EstimatePeer(player, uid);
        }
    }

    public static bool TryGet(EntityUid uid, out TargetHitFeedback.CombatSnapshot snap) =>
        Snaps.TryGetValue(uid, out snap);

    private static TargetHitFeedback.CombatSnapshot EstimatePeer(EntityUid player, EntityUid target)
    {
        var name = MeleeWorld.NameOf(target);
        var state = MeleeWorld.ReadMobState(target);
        var gib = state is MobState.Critical or MobState.Dead;

        float hpFrac;
        float pool;
        if (gib)
        {
            pool = MeleeWorld.DefaultGibBluntThreshold;
            hpFrac = Math.Clamp(MeleeWorld.DamageRemainingToGib(target) / pool, 0f, 1f);
        }
        else
        {
            hpFrac = MeleeWorld.HpLeft(target);
            pool = MeleeWorld.CritThreshold(target) ?? 0f;
        }

        float? dmgPct = null;
        int? hits = null;
        var approx = true;

        if (pool > 0.01f && MeleeWorld.TryReadWeapon(player, out var weapon))
        {
            var predicted = gib
                ? MeleeWorld.EstimateGibHitDamage(player, target, weapon)
                : MeleeWorld.EstimateHitDamage(player, target, weapon);
            if (predicted > 0.01f)
            {
                dmgPct = HitToCrit.HitPercent(predicted, pool);
                hits = HitToCrit.HitsRemainingFromPercent(hpFrac, dmgPct.Value);
            }
        }

        return new TargetHitFeedback.CombatSnapshot(
            name,
            hpFrac,
            gib,
            dmgPct is > 0.05f ? dmgPct : null,
            hits,
            hits is 0,
            approx);
    }
}
