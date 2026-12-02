// layer: game | responsibility: ESP+ antag badges from replicated PVS data only
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Implants.Components;
using Content.Shared.Inventory;
using Content.Shared.NPC.Components;
using Content.Shared.Zombies;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

internal static class EspAntagIcons
{
    private static readonly SpriteSpecifier SyndS =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/job_icons.rsi"), "Syndicate");
    private static readonly SpriteSpecifier Zombie =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/job_icons.rsi"), "Zombie");
    private static readonly SpriteSpecifier Infected =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/job_icons.rsi"), "InitialInfected");
    private static readonly SpriteSpecifier Ninja =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/job_icons.rsi"), "SyndicateAgent");

    public static void CollectBadges(
        EntityUid uid,
        IEntityManager ent,
        IPrototypeManager protos,
        List<EspAntagBadge> badges)
    {
        _ = protos;
        try
        {
            if (ent.HasComponent<ZombieComponent>(uid))
                Add(badges, "zombie", Zombie, EspAntagBadgeBg.None);
            if (LiveSeam.HasComponent(ent, uid, "Content.Shared.Zombies.PendingZombieComponent")
                || LiveSeam.HasComponent(ent, uid, "Content.Shared.Zombies.InitialInfectedComponent"))
                Add(badges, "infected", Infected, EspAntagBadgeBg.None);

            if (LiveSeam.HasComponent(ent, uid, "Content.Shared.NukeOps.NukeOperativeComponent"))
                Add(badges, "nukeop", SyndS, EspAntagBadgeBg.NukeBlack);
            if (LiveSeam.HasComponent(ent, uid, "Content.Shared.Ninja.Components.SpaceNinjaComponent")
                || LiveSeam.HasComponent(ent, uid, "Content.Shared.Ninja.Components.NinjaComponent"))
                Add(badges, "ninja", Ninja, EspAntagBadgeBg.None);
            if (LiveSeam.HasComponent(ent, uid, "Content.Goobstation.Shared.Gangwars.Components.GangMemberComponent"))
                Add(badges, "gang", SyndS, EspAntagBadgeBg.SyndicateRed);
            if (LiveSeam.HasComponent(ent, uid, "Content.Shared._Goobstation.Wizard.Components.WizardComponent")
                || LiveSeam.HasComponent(ent, uid, "Content.Shared._Goobstation.Wizard.WizardComponent"))
                Add(badges, "wizard", SyndS, EspAntagBadgeBg.None);

            // Mind roles are not replicated. Every PDA on this fork parents StorePresetUplink,
            // so a Telecrystal store is NOT an antag. Only an actual uplink entity is.
            if (HasUplink(ent, uid))
                Add(badges, "traitor", SyndS, EspAntagBadgeBg.SyndicateRed);
            if (ent.HasComponent<HumanoidAppearanceComponent>(uid) && InFaction(ent, uid, "Syndicate"))
                Add(badges, "nukeop", SyndS, EspAntagBadgeBg.NukeBlack);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("antag-icons", ex);
        }
    }

    private static bool HasUplink(IEntityManager ent, EntityUid uid)
    {
        try
        {
            var hands = ent.System<SharedHandsSystem>();
            foreach (var held in hands.EnumerateHeld(uid))
            {
                if (IsUplink(ent, held))
                    return true;
            }
        }
        catch
        {
            // hands system missing on this fork
        }

        try
        {
            var inv = ent.System<InventorySystem>();
            var slots = inv.GetSlotEnumerator(uid);
            while (slots.NextItem(out var item))
            {
                if (IsUplink(ent, item))
                    return true;
            }
        }
        catch
        {
            // no inventory
        }

        try
        {
            if (!ent.TryGetComponent(uid, out ImplantedComponent? implanted))
                return false;
            foreach (var item in implanted.ImplantContainer.ContainedEntities)
            {
                if (IsUplink(ent, item))
                    return true;
            }
        }
        catch
        {
            // implant container not replicated
        }

        return false;
    }

    private static bool IsUplink(IEntityManager ent, EntityUid item)
    {
        if (!ent.EntityExists(item))
            return false;

        // BasePDA inherits StorePresetUplink, so every crew PDA has a Telecrystal store.
        // The entity id is still "CaptainPDA" / "MedicalPDA", not an uplink.
        return ent.TryGetComponent(item, out MetaDataComponent? meta)
               && meta.EntityPrototype is { } proto
               && proto.ID.Contains("Uplink", StringComparison.OrdinalIgnoreCase);
    }

    private static bool InFaction(IEntityManager ent, EntityUid uid, string faction)
    {
        if (!ent.TryGetComponent(uid, out NpcFactionMemberComponent? member))
            return false;
        foreach (var id in member.Factions)
        {
            if (string.Equals(id.Id, faction, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void Add(List<EspAntagBadge> badges, string key, SpriteSpecifier icon, EspAntagBadgeBg bg)
    {
        if (badges.Exists(b => b.Key == key))
            return;
        badges.Add(new EspAntagBadge(icon, bg, key, Color.White));
    }
}
