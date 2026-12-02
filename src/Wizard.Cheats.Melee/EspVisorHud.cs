// layer: game | responsibility: ESP+ Chrono visor — force EquipmentHud + HP bar; never draws antags
using System.Reflection;
using Content.Client.Overlays;
using Content.Shared.Antag;
using Content.Shared.Overlays;
using Content.Shared.StatusIcon;
using Content.Shared.StatusIcon.Components;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Virtual ClothingEyesHudChrono: tell the client we have a med/sec visor so vanilla
/// <see cref="EntityHealthBarOverlay"/> and <c>StatusIconOverlay</c> paint hunger, thirst,
/// mindshield, job, wanted, life, AFK — with zero custom redraw of those icons.
/// Antags are NOT enabled here; <see cref="EspPlusOverlay"/> owns the Framer L1 antag row.
/// </summary>
internal static class EspVisorHud
{
    /// <summary>Chrono Show* systems — antag deliberately omitted (custom Framer row).</summary>
    private static readonly string[] HudSystemNames =
    [
        "Content.Client.Overlays.ShowHealthBarsSystem",
        "Content.Client.Overlays.ShowHealthIconsSystem",
        "Content.Client.Overlays.ShowJobIconsSystem",
        "Content.Client.Overlays.ShowMindShieldIconsSystem",
        "Content.Client.Overlays.ShowCriminalRecordIconsSystem",
        "Content.Client.Overlays.ShowSyndicateIconsSystem",
        "Content.Client.Overlays.ShowHungerIconsSystem",
        "Content.Client.Overlays.ShowThirstIconsSystem",
    ];

    private static readonly string[] DamageContainers =
    [
        "Biological",
        "Inorganic",
        "Silicon",
        "SiliconRadiation",
    ];

    private static Hook? _healthSlotHook;
    private static bool _active;
    private static EntityUid? _lastLocal;
    private static EntityUid? _viewerCompsOn;
    private static long _lastArmMs;
    private static long _lastLogMs;

    /// <summary>Entities whose Framer antag row owns L1 — Chrono life icon yields to L2.</summary>
    private static readonly HashSet<EntityUid> AntagOwnsL1 = new();

    public static bool Active => _active;

    public static void SetAntagOwnsL1(IEnumerable<EntityUid> uids)
    {
        AntagOwnsL1.Clear();
        foreach (var uid in uids)
            AntagOwnsL1.Add(uid);
    }

    public static void SetEnabled(bool enabled)
    {
        _active = enabled;
        if (enabled)
        {
            EnsureHealthSlotHook();
            Apply();
            MeleeHost.Log("esp+: chrono visor on");
        }
        else
        {
            Clear();
        }
    }

    public static void Apply()
    {
        if (!_active || IoCManager.Instance is null)
            return;

        try
        {
            var players = IoCManager.Resolve<IPlayerManager>();
            if (players.LocalEntity is not { } local)
                return;

            var ent = IoCManager.Resolve<IEntityManager>();
            _lastLocal = local;
            // EnsureComp once per body — re-Ensure every tick fires ComponentStartup → RefreshOverlay flicker (right column).
            if (_viewerCompsOn is not { } on || !on.Equals(local))
            {
                if (_viewerCompsOn is { } prev && ent.EntityExists(prev))
                    ClearViewerComps(ent, prev);
                EnsureViewerComps(ent, local);
                _viewerCompsOn = local;
            }

            var now = Environment.TickCount64;
            if (now - _lastArmMs > 500
                || !IoCManager.Resolve<IOverlayManager>().HasOverlay<EntityHealthBarOverlay>())
            {
                _lastArmMs = now;
                EnsureHealthBarOverlay(ent);
                EnsureHealthIconContainers(ent);
            }

            // Only poke IsActive when something dropped it (avoids right-side job/wanted flicker).
            ForceIsActiveIfNeeded(ent);

            if (now - _lastLogMs > 4000)
            {
                _lastLogMs = now;
                var overlays = IoCManager.Resolve<IOverlayManager>();
                MeleeHost.Log(
                    "esp+: visor keep-alive hasHp="
                    + overlays.HasOverlay<EntityHealthBarOverlay>()
                    + " antagSlots=" + AntagOwnsL1.Count);
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp-visor", ex);
        }
    }

    public static void Clear()
    {
        if (IoCManager.Instance is null)
            return;

        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            ForceIsActive(ent, active: false);
            DeactivateAll(ent);

            try
            {
                IoCManager.Resolve<IOverlayManager>().RemoveOverlay<EntityHealthBarOverlay>();
            }
            catch
            {
                // optional
            }

            if (_lastLocal is { } local && ent.EntityExists(local))
                ClearViewerComps(ent, local);

            AntagOwnsL1.Clear();
            _viewerCompsOn = null;
            _lastLocal = null;
            MeleeHost.Log("esp+: chrono visor off");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp-visor-clear", ex);
        }
    }

    private static void EnsureViewerComps(IEntityManager ent, EntityUid local)
    {
        ent.EnsureComponent<ShowHealthIconsComponent>(local);
        ent.EnsureComponent<ShowJobIconsComponent>(local);
        ent.EnsureComponent<ShowMindShieldIconsComponent>(local);
        ent.EnsureComponent<ShowCriminalRecordIconsComponent>(local);
        ent.EnsureComponent<ShowSyndicateIconsComponent>(local);
        // Food/Water NAKI toggle: quality hide = never equip hunger/thirst Show* comps.
        if (CheatFlags.FoodWater)
        {
            ent.EnsureComponent<ShowHungerIconsComponent>(local);
            ent.EnsureComponent<ShowThirstIconsComponent>(local);
        }
        else
        {
            try
            {
                ent.RemoveComponent<ShowHungerIconsComponent>(local);
                ent.RemoveComponent<ShowThirstIconsComponent>(local);
            }
            catch
            {
                // optional
            }
        }

        // SessionSpecific revs/cult: server only replicates those comps to ShowAntagIcons viewers.
        // Chrono Faction paint stays suppressed in OnIsVisible — EspPlus owns the Framer row.
        ent.EnsureComponent<ShowAntagIconsComponent>(local);
    }

    private static void ClearViewerComps(IEntityManager ent, EntityUid local)
    {
        try
        {
            ent.RemoveComponent<ShowHealthIconsComponent>(local);
            ent.RemoveComponent<ShowJobIconsComponent>(local);
            ent.RemoveComponent<ShowMindShieldIconsComponent>(local);
            ent.RemoveComponent<ShowCriminalRecordIconsComponent>(local);
            ent.RemoveComponent<ShowSyndicateIconsComponent>(local);
            ent.RemoveComponent<ShowHungerIconsComponent>(local);
            ent.RemoveComponent<ShowThirstIconsComponent>(local);
            ent.RemoveComponent<ShowAntagIconsComponent>(local);
        }
        catch
        {
            // real chrono glasses may own some
        }
    }

    private static void EnsureHealthBarOverlay(IEntityManager ent)
    {
        try
        {
            var overlays = IoCManager.Resolve<IOverlayManager>();
            var type = ResolveType("Content.Client.Overlays.ShowHealthBarsSystem");
            if (type is null)
                return;

            var sys = ent.EntitySysManager.GetEntitySystem(type);
            InvokeUpdateInternal(
                ent,
                type,
                typeof(ShowHealthBarsComponent),
                () =>
                {
                    var c = new ShowHealthBarsComponent { HealthStatusIcon = null };
                    c.DamageContainers.Clear();
                    foreach (var id in DamageContainers)
                        c.DamageContainers.Add(id);
                    return c;
                });

            var overlayField = type.GetField("_overlay", BindingFlags.Instance | BindingFlags.NonPublic);
            if (overlayField?.GetValue(sys) is EntityHealthBarOverlay overlay)
            {
                if (overlay.DamageContainers.Count == 0)
                {
                    foreach (var id in DamageContainers)
                        overlay.DamageContainers.Add(id);
                }

                overlay.StatusIcon = null;
                if (!overlays.HasOverlay<EntityHealthBarOverlay>())
                    overlays.AddOverlay(overlay);
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp-visor-hpbar", ex);
        }
    }

    private static void EnsureHealthIconContainers(IEntityManager ent)
    {
        try
        {
            // UpdateInternal(RefreshEquipmentHudEvent<>) — set the live HashSet directly.
            var sys = ent.System<ShowHealthIconsSystem>();
            sys.DamageContainers.Clear();
            foreach (var id in DamageContainers)
                sys.DamageContainers.Add(id);

            // Keep viewer comp in sync so EquipmentHud refresh does not wipe back to Biological-only.
            if (_viewerCompsOn is { } local
                && ent.TryGetComponent(local, out ShowHealthIconsComponent? icons))
            {
                icons.DamageContainers.Clear();
                foreach (var id in DamageContainers)
                    icons.DamageContainers.Add(id);
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp-visor-health-icons", ex);
        }
    }

    private static void InvokeUpdateInternal(
        IEntityManager ent,
        Type sysType,
        Type compType,
        Func<object> makeComp)
    {
        var sys = ent.EntitySysManager.GetEntitySystem(sysType);
        var method = sysType.GetMethod(
            "UpdateInternal",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            types: [compType],
            modifiers: null);
        method?.Invoke(sys, [makeComp()]);
    }

    private static void DeactivateAll(IEntityManager ent)
    {
        foreach (var name in HudSystemNames)
        {
            try
            {
                var type = ResolveType(name);
                if (type is null)
                    continue;
                var sys = ent.EntitySysManager.GetEntitySystem(type);
                var deactivate = type.GetMethod(
                    "DeactivateInternal",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                deactivate?.Invoke(sys, null);
            }
            catch
            {
                // optional
            }
        }
    }

    private static int ForceIsActive(IEntityManager ent, bool active)
    {
        var n = 0;
        foreach (var name in HudSystemNames)
        {
            try
            {
                var type = ResolveType(name);
                if (type is null)
                    continue;
                var sys = ent.EntitySysManager.GetEntitySystem(type);
                var field = FindIsActiveField(type);
                if (field is null)
                    continue;
                field.SetValue(sys, active);
                n++;
            }
            catch
            {
                // optional
            }
        }

        return n;
    }

    private static void ForceIsActiveIfNeeded(IEntityManager ent)
    {
        foreach (var name in HudSystemNames)
        {
            try
            {
                var type = ResolveType(name);
                if (type is null)
                    continue;
                var sys = ent.EntitySysManager.GetEntitySystem(type);
                var field = FindIsActiveField(type);
                if (field is null)
                    continue;
                if (field.GetValue(sys) is true)
                    continue;
                field.SetValue(sys, true);
            }
            catch
            {
                // optional
            }
        }
    }

    private static FieldInfo? FindIsActiveField(Type sysType)
    {
        for (var t = sysType; t is not null; t = t.BaseType)
        {
            var f = t.GetField("IsActive", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f is not null)
                return f;
        }

        return null;
    }

    private static Type? ResolveType(string name) =>
        Type.GetType(name + ", Content.Client")
        ?? AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(name, throwOnError: false))
            .FirstOrDefault(t => t is not null);

    /// <summary>
    /// Framer: when antags own L1, Chrono must not also paint the life cross there.
    /// Life is then drawn at L2 by <see cref="EspPlusOverlay"/> (only exception to "Chrono draws life").
    /// </summary>
    private static void EnsureHealthSlotHook()
    {
        if (_healthSlotHook is not null)
            return;

        try
        {
            var method = typeof(Content.Client.StatusIcon.StatusIconSystem).GetMethod(
                nameof(Content.Client.StatusIcon.StatusIconSystem.IsVisible),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: [typeof(Entity<MetaDataComponent>), typeof(StatusIconData)],
                modifiers: null);
            if (method is null)
            {
                MeleeHost.Log("esp+: StatusIcon.IsVisible seam missing (L2 life fallback only)");
                return;
            }

            var entType = typeof(Entity<>).MakeGenericType(typeof(MetaDataComponent));
            var original = typeof(Func<,,,>).MakeGenericType(
                typeof(Content.Client.StatusIcon.StatusIconSystem),
                entType,
                typeof(StatusIconData),
                typeof(bool));
            var detour = typeof(Func<,,,,>).MakeGenericType(
                original,
                typeof(Content.Client.StatusIcon.StatusIconSystem),
                entType,
                typeof(StatusIconData),
                typeof(bool));
            var body = typeof(EspVisorHud).GetMethod(nameof(OnIsVisible), BindingFlags.Static | BindingFlags.NonPublic)!;
            _healthSlotHook = new Hook(method, Delegate.CreateDelegate(detour, body));
            MeleeHost.Log("esp+: health L1 yield hook armed");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp-visor-health-hook", ex);
        }
    }

    private static bool OnIsVisible(
        Func<Content.Client.StatusIcon.StatusIconSystem, Entity<MetaDataComponent>, StatusIconData, bool> original,
        Content.Client.StatusIcon.StatusIconSystem self,
        Entity<MetaDataComponent> ent,
        StatusIconData data)
    {
        if (!_active)
            return original(self, ent, data);

        // NAKI food/water off — mask satiation icons even if a real chrono glass added them.
        if (!CheatFlags.FoodWater && data is SatiationIconPrototype)
            return false;

        // Framer L1 row is EspPlusOverlay — Chrono must not also paint Faction (double Reva L+R).
        if (data is FactionIconPrototype)
            return false;

        // Framer L4: ZZZ always bottom-left — never pack next to / over life (native Left SSD).
        if (data is SsdIconPrototype)
            return false;

        var antagOwns = AntagOwnsL1.Contains(ent.Owner);

        // When antags own L1: life → EspPlus L2; thirst Chrono would pack into L1 under the row.
        // Hunger (Right) stays Chrono/vanilla — never force-fill Okay.
        if (antagOwns && data is HealthIconPrototype)
            return false;
        if (antagOwns && data is SatiationIconPrototype sat && sat.LocationPreference == StatusIconLocationPreference.Left)
            return false; // thirst — EspPlus L3

        return original(self, ent, data);
    }
}
