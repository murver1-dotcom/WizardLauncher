// layer: game | responsibility: stable 01–04 display slots for tracked targets (never renumber on remove)
using Robust.Shared.GameObjects;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Maps EntityUid → display number 1..MaxHudSlots. Slots stay fixed while the target
/// remains tracked; freed numbers are reused for new targets.
/// </summary>
internal static class TargetSlotMap
{
    public const int MaxHudSlots = 4;

    private static readonly Dictionary<EntityUid, int> Slots = new();

    public static void Sync(IReadOnlyList<EntityUid> selection)
    {
        // Drop removed targets.
        List<EntityUid>? dead = null;
        foreach (var kv in Slots)
        {
            var found = false;
            for (var i = 0; i < selection.Count; i++)
            {
                if (selection[i].Equals(kv.Key))
                {
                    found = true;
                    break;
                }
            }

            if (found)
                continue;
            dead ??= new List<EntityUid>();
            dead.Add(kv.Key);
        }

        if (dead is not null)
        {
            foreach (var uid in dead)
                Slots.Remove(uid);
        }

        // Assign free slots to new targets (selection order).
        for (var i = 0; i < selection.Count; i++)
        {
            var uid = selection[i];
            if (Slots.ContainsKey(uid))
                continue;
            var free = LowestFree();
            if (free is null)
                break;
            Slots[uid] = free.Value;
        }
    }

    public static void Clear() => Slots.Clear();

    public static bool TryGet(EntityUid uid, out int slot) => Slots.TryGetValue(uid, out slot);

    public static string Format(int slot) => slot.ToString("00");

    /// <summary>Targets with slots, ordered by slot number (stable HUD order).</summary>
    public static void FillOrdered(List<(EntityUid Uid, int Slot)> dst)
    {
        dst.Clear();
        foreach (var kv in Slots)
            dst.Add((kv.Key, kv.Value));
        dst.Sort(static (a, b) => a.Slot.CompareTo(b.Slot));
    }

    private static int? LowestFree()
    {
        for (var n = 1; n <= MaxHudSlots; n++)
        {
            var used = false;
            foreach (var s in Slots.Values)
            {
                if (s != n)
                    continue;
                used = true;
                break;
            }

            if (!used)
                return n;
        }

        return null;
    }
}
