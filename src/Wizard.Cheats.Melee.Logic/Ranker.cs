// layer: game | responsibility: score and sort TargetSnapshots into attack order
namespace Wizard.Cheats.Melee.Logic;

public readonly record struct RankedTarget<TKey>(TKey Id, TargetSnapshot Snap, float Score)
    where TKey : struct, IEquatable<TKey>;

public static class Ranker
{
    /// <summary>
    /// Attack order: standing before downed; among standing — one-shot, then gun threat,
    /// then lowest HP left, tanks last. Downed only stay if the host kept them (finish mark).
    /// </summary>
    public static List<RankedTarget<TKey>> Order<TKey>(
        IReadOnlyList<(TKey Id, TargetSnapshot Snap)> targets)
        where TKey : struct, IEquatable<TKey>
    {
        var standing = new List<RankedTarget<TKey>>();
        var downed = new List<RankedTarget<TKey>>();

        foreach (var (id, snap) in targets)
        {
            var ranked = new RankedTarget<TKey>(id, snap, Score(snap));
            if (snap.Downed)
                downed.Add(ranked);
            else
                standing.Add(ranked);
        }

        SortGroup(standing);
        // One-shot unarmed soft targets first; guns stay in HP order (score already favors threat).
        Promote(standing, static s => !s.Firearm && s.OneHitFromCrit && s.WeaponRank == 0);

        SortGroup(downed);

        standing.AddRange(downed);
        return standing;
    }

    public static float Score(TargetSnapshot snap)
    {
        // Low remaining HP first. Armed melee threat slightly sooner than naked fists of same HP.
        // Heavy armor later (tanks). Distance is a weak tie-break.
        // Primary: lowest HP left. Firearm is only a small tie-break so 10% HP
        // still beats 50% HP + gun (user kill-order).
        var armor = ArmorClass.Weight((ArmorTier)snap.ArmorRank);
        var armorTerm = snap.Downed ? 0f : armor;
        var threatTerm = snap.Firearm ? -0.05f : -0.01f * snap.WeaponRank;
        var dist = Math.Clamp(snap.Distance / 10f, 0f, 1f);
        var downedPenalty = snap.Downed ? 100f : 0f;
        return MeleeTuning.WHp * snap.HpLeft
               + MeleeTuning.WThreat * threatTerm
               + MeleeTuning.WArmor * armorTerm
               + MeleeTuning.WDistance * dist
               + downedPenalty;
    }

    private static void SortGroup<TKey>(List<RankedTarget<TKey>> scored)
        where TKey : struct, IEquatable<TKey>
    {
        scored.Sort(static (a, b) =>
        {
            var cmp = a.Score.CompareTo(b.Score);
            if (cmp != 0)
                return cmp;
            return Comparer<TKey>.Default.Compare(a.Id, b.Id);
        });
    }

    private static void Promote<TKey>(List<RankedTarget<TKey>> scored, Func<TargetSnapshot, bool> pred)
        where TKey : struct, IEquatable<TKey>
    {
        var pick = -1;
        for (var i = 0; i < scored.Count; i++)
        {
            if (pred(scored[i].Snap))
            {
                pick = i;
                break;
            }
        }

        if (pick <= 0)
            return;

        var item = scored[pick];
        scored.RemoveAt(pick);
        scored.Insert(0, item);
    }
}
