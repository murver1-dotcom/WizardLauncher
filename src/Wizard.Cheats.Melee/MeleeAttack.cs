// layer: game | responsibility: one networked combat toggle and one LightAttackEvent
using System.Reflection;
using Content.Shared.Actions;
using Content.Shared.Actions.Components;
using Content.Shared.CombatMode;
using Content.Shared.Input;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using MonoMod.RuntimeDetour;
using Robust.Client.GameObjects;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Timing;
using MeleeWeaponSystem = Content.Client.Weapons.Melee.MeleeWeaponSystem;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Network path for melee aim.
/// Combat mode is one <see cref="RequestPerformActionEvent"/> per arm and one per disarm.
/// A hit is one <see cref="LightAttackEvent"/>. The engine mouse Update is skipped while this
/// owns the weapon so it cannot raise a second light attack at the cursor.
/// </summary>
internal static class MeleeAttack
{
    private static Hook? _mouseHook;
    private static bool _wantCombat;
    private static bool _toggleSent;
    private static bool? _restoreCombat;
    private static GameTick _toggleTick;

    public static void EnsureSuppressionHook()
    {
        if (_mouseHook is not null)
            return;

        try
        {
            var type = typeof(MeleeWeaponSystem);
            var method = type.GetMethod(
                nameof(MeleeWeaponSystem.Update),
                BindingFlags.Instance | BindingFlags.Public,
                binder: null,
                types: [typeof(float)],
                modifiers: null);
            if (method is null)
            {
                MeleeHost.Log("melee: seam missing MeleeWeaponSystem.Update");
                return;
            }

            var original = typeof(Action<,>).MakeGenericType(type, typeof(float));
            var detour = typeof(Action<,,>).MakeGenericType(original, type, typeof(float));
            var body = typeof(MeleeAttack).GetMethod(nameof(OnMouseUpdate), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type);
            _mouseHook = new Hook(method, Delegate.CreateDelegate(detour, body));
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("melee-mouse-hook", ex);
        }
    }

    public static void DisposeSuppressionHook()
    {
        _mouseHook?.Dispose();
        _mouseHook = null;
    }

    // Одна попытка удара на кадр: спам LightAttackEvent забивает сеть и сбивает кулдаун.
    private static bool _attemptedThisFrame;

    public static void BeginFrame() => _attemptedThisFrame = false;

    /// <summary>True while melee aim is the only thing that may raise a light attack.</summary>
    public static bool OwnsWeapon()
    {
        if (!CheatFlags.Melee || !MeleeHost.State.HasActive)
            return false;
        if (!MeleeWorld.TryGetLocalPlayer(out var player))
            return false;
        if (!MeleeWorld.TryReadWeapon(player, out var weapon))
            return false;
        return !weapon.IsFirearmHeld;
    }

    /// <summary>
    /// Arm or restore combat mode. Reads <see cref="CombatModeComponent.IsInCombatMode"/> only.
    /// Never writes the component.
    /// </summary>
    public static void SyncCombatMode(EntityUid player, bool want)
    {
        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted)
            return;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(player, out CombatModeComponent? combat))
        {
            if (!want)
                ClearCombatRequest();
            return;
        }

        var on = combat.IsInCombatMode;
        if (want)
        {
            if (!_wantCombat)
            {
                _wantCombat = true;
                _restoreCombat = on;
                _toggleSent = on;
            }

            if (on || _toggleSent)
                return;

            if (!TrySendToggle(ent, combat))
                return;

            _toggleSent = true;
            _toggleTick = timing.CurTick;
            return;
        }

        if (!_wantCombat)
            return;

        // The arm event is still in flight. A second toggle now would flip the server the wrong way.
        if (_toggleSent && _restoreCombat == false && !on)
            return;

        var restore = _restoreCombat ?? false;
        var sent = _toggleSent;
        ClearCombatRequest();
        if (!sent || on == restore)
            return;

        if (TrySendToggle(ent, combat))
            _toggleTick = timing.CurTick;
    }

    /// <summary>Replicated combat is on, and this tick did not just send the toggle.</summary>
    public static bool IsCombatReady(EntityUid player)
    {
        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted || timing.CurTick == _toggleTick)
            return false;

        var ent = IoCManager.Resolve<IEntityManager>();
        return ent.TryGetComponent(player, out CombatModeComponent? combat) && combat.IsInCombatMode;
    }

    public static bool TryLightAttack(EntityUid player, WeaponSnapshot weapon, EntityUid target)
    {
        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted || !IsCombatReady(player))
            return false;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(target, out TransformComponent? xform))
            return false;

        ReleaseGrabIfAny(player);
        if (CheatFlags.FaceTarget)
            MeleeFacing.FaceTarget(player, target);

        if (!ResolveLiveWeapon(player, weapon, out var weaponUid, out var live))
            return false;
        if (live.NextAttack > timing.CurTime)
            return false;
        if (!MeleeWorld.InAttackRange(player, target, live.Range))
            return false;

        ent.RaisePredictiveEvent(new LightAttackEvent(
            ent.GetNetEntity(target),
            ent.GetNetEntity(weaponUid),
            ent.GetNetCoordinates(xform.Coordinates)));
        return true;
    }

    public static bool TryDisarmAttack(EntityUid player, WeaponSnapshot weapon, EntityUid target)
    {
        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted || !IsCombatReady(player))
            return false;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(target, out TransformComponent? xform))
            return false;

        ReleaseGrabIfAny(player);
        if (CheatFlags.FaceTarget)
            MeleeFacing.FaceTarget(player, target);

        if (!ResolveLiveWeapon(player, weapon, out _, out var live))
            return false;
        if (live.NextAttack > timing.CurTime)
            return false;

        ent.RaisePredictiveEvent(new DisarmAttackEvent(
            ent.GetNetEntity(target),
            ent.GetNetCoordinates(xform.Coordinates)));
        return true;
    }

    public static bool TryGrabAttack(EntityUid player, EntityUid target)
    {
        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted || !IsCombatReady(player))
            return false;

        var ent = IoCManager.Resolve<IEntityManager>();
        var melee = ent.System<MeleeWeaponSystem>();
        if (!melee.TryGetWeapon(player, out _, out var live) || live is null)
            return false;
        if (live.NextAttack > timing.CurTime)
            return false;

        var pulling = ent.System<PullingSystem>();
        if (ent.TryGetComponent(player, out PullerComponent? puller) && puller.Pulling == target)
            return pulling.TogglePull(target, player);

        return FireTryPullObject(target);
    }

    public static void ReleaseGrabIfAny(EntityUid player)
    {
        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            if (!ent.TryGetComponent(player, out PullerComponent? puller) || puller.Pulling is not { } held)
                return;
            if (!ent.TryGetComponent(held, out PullableComponent? pullable))
                return;
            ent.System<PullingSystem>().TryStopPull(held, pullable, player, ignoreGrab: true);
        }
        catch
        {
            // ignore teardown races
        }
    }

    private static void OnMouseUpdate<T>(Action<T, float> original, T self, float frameTime)
    {
        if (OwnsWeapon())
            return;

        original(self, frameTime);
    }

    private static void ClearCombatRequest()
    {
        _wantCombat = false;
        _toggleSent = false;
        _restoreCombat = null;
    }

    private static bool TrySendToggle(IEntityManager ent, CombatModeComponent combat)
    {
        if (combat.CombatToggleActionEntity is not { } action)
            return false;
        if (!ent.HasComponent<InstantActionComponent>(action))
            return false;

        try
        {
            ent.RaisePredictiveEvent(new RequestPerformActionEvent(ent.GetNetEntity(action)));
            return true;
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("combat-toggle-net", ex);
            return false;
        }
    }

    private static bool ResolveLiveWeapon(
        EntityUid player,
        WeaponSnapshot snap,
        out EntityUid weaponUid,
        out MeleeWeaponComponent live)
    {
        weaponUid = default;
        live = null!;
        var ent = IoCManager.Resolve<IEntityManager>();
        var melee = ent.System<MeleeWeaponSystem>();
        if (!melee.TryGetWeapon(player, out weaponUid, out var resolved) || resolved is null)
            return false;
        if (ent.HasComponent<VirtualItemComponent>(weaponUid))
            return false;

        live = resolved;
        _ = snap;
        return true;
    }

    private static bool FireTryPullObject(EntityUid target)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var timing = IoCManager.Resolve<IGameTiming>();
        var inputManager = IoCManager.Resolve<IInputManager>();
        var players = IoCManager.Resolve<IPlayerManager>();
        if (players.LocalSession is null)
            return false;
        if (!ent.TryGetComponent(target, out TransformComponent? xform))
            return false;

        var input = ent.System<InputSystem>();
        var func = ContentKeyFunctions.TryPullObject;
        var funcId = inputManager.NetworkBindMap.KeyFunctionID(func);
        var coords = xform.Coordinates;

        void Send(BoundKeyState state)
        {
            var msg = new ClientFullInputCmdMessage(
                timing.CurTick,
                timing.TickFraction,
                funcId,
                coords,
                default,
                state,
                target);
            input.HandleInputCommand(players.LocalSession, func, msg);
        }

        if (input.CmdStates.GetState(func) == BoundKeyState.Down)
            Send(BoundKeyState.Up);
        Send(BoundKeyState.Down);
        Send(BoundKeyState.Up);
        return true;
    }
}
