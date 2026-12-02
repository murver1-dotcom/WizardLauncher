// layer: game | responsibility: read player, weapon, range, mob state into cheat-facing snapshots
using System.Numerics;
using Content.Shared.Armor;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Clothing.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Wizard.Cheats.Melee.Logic;
using MeleeWeaponSystem = Content.Client.Weapons.Melee.MeleeWeaponSystem;

namespace Wizard.Cheats.Melee;

internal readonly record struct WeaponSnapshot(
    EntityUid WeaponUid,
    MeleeWeaponComponent Weapon,
    float LightRange,
    float AttackRate,
    string Proto,
    bool IsFirearmHeld);

internal static class MeleeWorld
{
    private static string? _lastWeaponLog;

    public static bool TryGetLocalPlayer(out EntityUid player)
    {
        player = default;
        if (IoCManager.Instance is null)
            return false;

        var players = IoCManager.Resolve<IPlayerManager>();
        if (players.LocalEntity is not { } uid)
            return false;

        player = uid;
        return true;
    }

    public static bool TryReadWeapon(EntityUid player, out WeaponSnapshot snap)
    {
        snap = default;
        var ent = IoCManager.Resolve<IEntityManager>();
        var melee = ent.System<MeleeWeaponSystem>();
        if (!melee.TryGetWeapon(player, out var weaponUid, out var weapon) || weapon is null)
            return false;

        var range = weapon.Range;

        var proto = ProtoId(ent, weaponUid);
        var firearm = false;
        var hands = ent.System<SharedHandsSystem>();
        if (hands.TryGetActiveItem(player, out var held) && held is { } heldUid)
        {
            firearm = ent.HasComponent<GunComponent>(heldUid);
            proto = ProtoId(ent, heldUid);
        }

        var meleeSys = ent.System<MeleeWeaponSystem>();
        var effectiveRate = MathF.Max(0.05f, meleeSys.GetAttackRate(weaponUid, player, weapon));
        snap = new WeaponSnapshot(weaponUid, weapon, range, effectiveRate, proto, firearm);

        var line = $"melee: weapon={proto} range={range:0.##} rate={effectiveRate:0.##} (comp={weapon.AttackRate:0.##})";
        if (!string.Equals(line, _lastWeaponLog, StringComparison.Ordinal))
        {
            _lastWeaponLog = line;
            MeleeHost.Log(line);
        }

        return true;
    }

    public static bool CadenceReady(EntityUid player, WeaponSnapshot snap)
    {
        _ = player;
        var timing = IoCManager.Resolve<IGameTiming>();
        var ent = IoCManager.Resolve<IEntityManager>();
        if (ent.TryGetComponent(snap.WeaponUid, out MeleeWeaponComponent? live))
            return live.NextAttack <= timing.CurTime;
        return snap.Weapon.NextAttack <= timing.CurTime;
    }

    public static bool InAttackRange(EntityUid player, EntityUid target, float range)
    {
        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            if (!ent.EntityExists(player) || !ent.EntityExists(target))
                return false;

            var session = IoCManager.Resolve<IPlayerManager>().LocalSession;
            var melee = ent.System<MeleeWeaponSystem>();
            if (session is not null && melee.InRange(player, target, range, session))
                return true;

            // Client InRangeUnobstructed fails through doors and prediction while the
            // body is already inside weapon reach. The server still validates the swing.
            return Distance(player, target) <= MathF.Max(0.1f, range);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// True when no other Alive/Critical mob sits on the world-space segment player→target.
    /// Walls/furniture ignored — only humanoids (for no-collateral firearm aim).
    /// </summary>
    public static bool IsHumanoidPathClear(EntityUid player, EntityUid target, float bodyRadius = 0.4f)
    {
        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            if (!ent.EntityExists(player) || !ent.EntityExists(target))
                return false;
            if (!ent.TryGetComponent(player, out TransformComponent? playerXform)
                || !ent.TryGetComponent(target, out TransformComponent? targetXform))
                return false;

            var xforms = ent.System<SharedTransformSystem>();
            var from = xforms.GetWorldPosition(playerXform);
            var to = xforms.GetWorldPosition(targetXform);
            var delta = to - from;
            var lenSq = delta.LengthSquared();
            if (lenSq < 0.0001f)
                return true;

            var mapId = playerXform.MapID;
            const float eps = 0.05f;
            var radius = MathF.Max(0.15f, bodyRadius);

            var query = ent.EntityQueryEnumerator<MobStateComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out _, out var xform))
            {
                if (uid.Equals(player) || uid.Equals(target))
                    continue;
                if (xform.MapID != mapId)
                    continue;
                if (ReadMobState(uid) is MobState.Dead)
                    continue;

                var p = xforms.GetWorldPosition(xform);
                var t = Vector2.Dot(p - from, delta) / lenSq;
                if (t <= eps || t >= 1f - eps)
                    continue;

                var closest = from + delta * t;
                if ((p - closest).Length() < radius)
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static float Distance(EntityUid a, EntityUid b)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var xforms = ent.System<SharedTransformSystem>();
        if (!ent.TryGetComponent(a, out TransformComponent? ta) ||
            !ent.TryGetComponent(b, out TransformComponent? tb))
            return float.MaxValue;

        var pa = xforms.GetWorldPosition(ta);
        var pb = xforms.GetWorldPosition(tb);
        return (pa - pb).Length();
    }

    public static bool IsValidTarget(EntityUid player, EntityUid candidate)
    {
        if (candidate == player)
            return false;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.EntityExists(candidate))
            return false;
        if (!ent.HasComponent<MobStateComponent>(candidate))
            return false;
        if (!ent.HasComponent<DamageableComponent>(candidate))
            return false;
        return true;
    }

    public static string NameOf(EntityUid uid)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        return ent.TryGetComponent(uid, out MetaDataComponent? meta) ? meta.EntityName : uid.ToString();
    }

    public static MobState ReadMobState(EntityUid uid)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var mobs = ent.System<MobStateSystem>();
        if (mobs.IsDead(uid))
            return MobState.Dead;
        if (mobs.IsCritical(uid))
            return MobState.Critical;
        if (mobs.IsIncapacitated(uid))
            return MobState.Critical;
        return MobState.Alive;
    }

    /// <summary>Damage fraction toward crit (0 = full HP, 1 = crit). Prefer <see cref="HpLeft"/> for UI.</summary>
    public static float HpRatio(EntityUid uid)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(uid, out DamageableComponent? dmg))
            return 0f;

        var total = (float)dmg.Damage.GetTotal();

        float critValue = 100f;
        try
        {
            var thresholds = ent.System<MobThresholdSystem>();
            if (thresholds.TryGetThresholdForState(uid, MobState.Critical, out var crit) && crit is { } c && c > 0)
                critValue = (float)c;
        }
        catch
        {
            // human MobThresholds default
        }

        var ratio = total / critValue;
        if (ratio < 0f)
            return 0f;
        if (ratio > 1f)
            return 1f;
        return ratio;
    }

    /// <summary>Remaining HP until crit (1 = full, 0 = crit). This is what the HUD shows as %.</summary>
    public static float HpLeft(EntityUid uid) => 1f - HpRatio(uid);

    /// <summary>
    /// Default <c>MobDamageable</c> gib trigger: Blunt ≥ 400 → GibBehavior (organs/parts).
    /// DestructibleComponent is server-only, so we mirror the prototype value.
    /// </summary>
    public const float DefaultGibBluntThreshold = 400f;

    public static float BluntDamage(EntityUid uid)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(uid, out DamageableComponent? dmg))
            return 0f;
        return dmg.Damage.DamageDict.TryGetValue("Blunt", out var blunt) ? (float)blunt : 0f;
    }

    public static float DamageRemainingToGib(EntityUid uid) =>
        Math.Max(0f, DefaultGibBluntThreshold - BluntDamage(uid));

    public static float TotalDamage(EntityUid uid)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(uid, out DamageableComponent? dmg))
            return 0f;

        return (float)dmg.Damage.GetTotal();
    }

    public static float? CritThreshold(EntityUid uid)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var thresholds = ent.System<MobThresholdSystem>();
        if (!thresholds.TryGetThresholdForState(uid, MobState.Critical, out var crit) || crit is null)
            return null;
        return (float)crit.Value;
    }

    public static float OurDamage(EntityUid player, WeaponSnapshot weapon)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var melee = ent.System<MeleeWeaponSystem>();
        return (float)melee.GetDamage(weapon.WeaponUid, player, weapon.Weapon).GetTotal();
    }

    /// <summary>
    /// Predicted damage of one hit: weapon DamageSpecifier after inherent + torso armor
    /// (outer/inner only — do not stack helmet). Per-type coeffs, not Min-of-all-types.
    /// </summary>
    public static float EstimateHitDamage(EntityUid player, EntityUid target, WeaponSnapshot weapon)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var melee = ent.System<MeleeWeaponSystem>();
        var spec = ResolveWeaponDamage(player, weapon, melee);
        if (spec.GetTotal() <= 0.01)
            return 0f;

        return MathF.Max(0.01f, (float)ApplyTargetResistances(player, target, spec).GetTotal());
    }

    /// <summary>
    /// Blunt-only gib prediction. Slash/pierce knives do not gib MobDamageable (Blunt≥400) —
    /// they can sever parts, but hits-to-gib must stay 0 without blunt.
    /// Tiny residual blunt (e.g. 0.4 → ~1000 hits) is treated as no-gib, not a real sample.
    /// </summary>
    public const float MinMeaningfulGibBlunt = 1f;

    public static float EstimateGibHitDamage(EntityUid player, EntityUid target, WeaponSnapshot weapon)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var melee = ent.System<MeleeWeaponSystem>();
        var spec = ResolveWeaponDamage(player, weapon, melee);
        if (!spec.DamageDict.TryGetValue("Blunt", out var rawBlunt) || rawBlunt < MinMeaningfulGibBlunt)
            return 0f;

        var bluntOnly = new DamageSpecifier();
        bluntOnly.DamageDict["Blunt"] = rawBlunt;
        bluntOnly.ArmorPenetration = spec.ArmorPenetration;

        var after = ApplyTargetResistances(player, target, bluntOnly);
        if (after.DamageDict.TryGetValue("Blunt", out var blunt) && blunt >= MinMeaningfulGibBlunt)
            return (float)blunt;
        return 0f;
    }

    /// <summary>
    /// Inherent resists + armor pieces whose <see cref="ArmorComponent.ArmorCoverage"/>
    /// covers the player's currently targeted body part (Shitmed doll).
    /// </summary>
    public static DamageSpecifier ApplyTargetResistances(
        EntityUid player,
        EntityUid target,
        DamageSpecifier damage)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var result = damage;

        if (ent.TryGetComponent(target, out DamageableComponent? dmg)
            && dmg.DamageModifierSetId is { } setId)
        {
            var protos = IoCManager.Resolve<IPrototypeManager>();
            if (protos.TryIndex(setId, out DamageModifierSetPrototype? inherent))
                result = DamageSpecifier.ApplyModifierSet(result, inherent);
        }

        if (!ent.TryGetComponent(target, out InventoryComponent? inv))
            return result;

        var partType = ResolveAimedBodyPart(player, ent);

        var inventory = ent.System<InventorySystem>();
        var slots = inventory.GetSlotEnumerator((target, inv), SlotFlags.All);
        while (slots.MoveNext(out var container))
        {
            if (container.ContainedEntity is not { } item)
                continue;
            if (!ent.TryGetComponent(item, out ArmorComponent? armor))
                continue;
            if (ent.TryGetComponent(item, out MaskComponent? mask) && mask.IsToggled)
                continue;
            // Empty coverage = treat as full-body (legacy). Otherwise must cover aimed part.
            if (armor.ArmorCoverage.Count > 0 && !armor.ArmorCoverage.Contains(partType))
                continue;

            result = DamageSpecifier.ApplyModifierSet(
                result,
                DamageSpecifier.PenetrateArmor(armor.Modifiers, result.ArmorPenetration));
        }

        return result;
    }

    private static BodyPartType ResolveAimedBodyPart(EntityUid player, IEntityManager ent)
    {
        // Shitmed TargetingComponent is fork-only — portable default is Chest.
        _ = (player, ent);
        return BodyPartType.Chest;
    }

    /// <summary>Armor coefficient for probe/UI — outer/inner Slash/Blunt only (no helmet stack, no Min-Heat).</summary>
    public static float ArmorDamageCoefficient(EntityUid target, string? preferType)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(target, out InventoryComponent? inv))
            return 1f;

        var inventory = ent.System<InventorySystem>();
        var query = new CoefficientQueryEvent(SlotFlags.OUTERCLOTHING | SlotFlags.INNERCLOTHING);
        inventory.RelayEvent((target, inv), ref query);

        var type = preferType ?? "Slash";
        if (query.DamageModifiers.Coefficients.TryGetValue(type, out var preferred))
            return Math.Clamp(preferred, 0.05f, 1f);

        if (query.DamageModifiers.Coefficients.TryGetValue("Blunt", out var blunt))
            return Math.Clamp(blunt, 0.05f, 1f);

        return 1f;
    }

    private static DamageSpecifier ResolveWeaponDamage(EntityUid player, WeaponSnapshot weapon, MeleeWeaponSystem melee)
    {
        var spec = melee.GetDamage(weapon.WeaponUid, player, weapon.Weapon);
        if (spec.GetTotal() > 0.01)
            return spec;

        if (!weapon.IsFirearmHeld)
            return spec;

        var gun = EstimateHeldGunDamage(player);
        if (gun <= 0.01f)
            return spec;

        // Avoid FixedPoint2 compile ref (Goob moved it to Goobstation.Maths; Vanilla keeps Content.Shared).
        // Spec without dict entries still reports via EstimateHeldGunDamage callers.
        _ = gun;
        return spec;
    }

    private static float EstimateHeldGunDamage(EntityUid player)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var hands = ent.System<SharedHandsSystem>();
        if (!hands.TryGetActiveItem(player, out var held) || held is not { } item)
            return 0f;

        // Bayonet / gun-as-melee damage if present.
        if (ent.TryGetComponent(item, out MeleeWeaponComponent? melee))
        {
            var total = (float)melee.Damage.GetTotal();
            if (total > 0.01f)
                return total;
        }

        return 0f;
    }

    public static TargetSnapshot BuildSnapshot(EntityUid player, EntityUid target, float ourDamage)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var armorRank = (int)ProbeArmor(target);
        var (weaponRank, firearm) = ProbeThreat(target);
        var hpLeft = HpLeft(target);
        var thr = CritThreshold(target);
        var oneHit = thr is { } t && (t - TotalDamage(target)) <= ourDamage && weaponRank == 0;
        var downed = ReadMobState(target) is MobState.Critical or MobState.Dead;
        return new TargetSnapshot(hpLeft, weaponRank, armorRank, firearm, oneHit, Distance(player, target), downed);
    }

    public static ArmorTier ProbeArmor(EntityUid target)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var coeff = 1f;
        if (ent.TryGetComponent(target, out InventoryComponent? inv))
        {
            var inventory = ent.System<InventorySystem>();
            var query = new CoefficientQueryEvent(SlotFlags.HEAD | SlotFlags.OUTERCLOTHING | SlotFlags.SUITSTORAGE | SlotFlags.BACK);
            inventory.RelayEvent((target, inv), ref query);
            if (query.DamageModifiers.Coefficients.TryGetValue("Blunt", out var blunt))
                coeff = MathF.Min(coeff, blunt);
            if (query.DamageModifiers.Coefficients.TryGetValue("Slash", out var slash))
                coeff = MathF.Min(coeff, slash);
        }

        var tags = new List<string>();
        if (ent.TryGetComponent(target, out MetaDataComponent? meta) && meta.EntityPrototype is { } proto)
            tags.Add(proto.ID);

        return ArmorClass.From(coeff, tags);
    }

    public static (int Rank, bool Firearm) ProbeThreat(EntityUid target)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var hands = ent.System<SharedHandsSystem>();
        if (!hands.TryGetActiveItem(target, out var held) || held is not { } item)
            return (0, false);

        var firearm = ent.HasComponent<GunComponent>(item);
        var tags = new List<string> { ProtoId(ent, item) };
        var damage = 0f;
        var wide = false;
        if (ent.TryGetComponent(item, out MeleeWeaponComponent? melee))
        {
            damage = (float)melee.Damage.GetTotal();
            wide = melee.Angle > 0;
        }

        return (WeaponClass.Rank(damage, wide, firearm, tags), firearm);
    }

    private static string ProtoId(IEntityManager ent, EntityUid uid) =>
        ent.TryGetComponent(uid, out MetaDataComponent? meta) && meta.EntityPrototype is { } proto
            ? proto.ID
            : uid.ToString();
}
