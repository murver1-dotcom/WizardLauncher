// layer: game | responsibility: one RequestShootEvent at the captured target
using System.Numerics;
using System.Reflection;
using Content.Client.Weapons.Ranged.Systems;
using Content.Shared.CCVar;
using Content.Shared.Input;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using MonoMod.RuntimeDetour;
using Content.Shared.Throwing;
using Robust.Client.GameObjects;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;
using InputSystem = Robust.Client.GameObjects.InputSystem;

namespace Wizard.Cheats.Melee;

internal static class RangedAim
{
    private static Hook? _gunHook;
    private static MethodInfo? _sharedGunUpdate;
    private static string? _lastLog;

    public static void EnsureHook()
    {
        if (_gunHook is not null)
            return;

        try
        {
            var type = typeof(GunSystem);
            var method = type.GetMethod(
                nameof(GunSystem.Update),
                BindingFlags.Instance | BindingFlags.Public,
                binder: null,
                types: [typeof(float)],
                modifiers: null);
            if (method is null)
            {
                MeleeHost.Log("aim: seam missing GunSystem.Update");
                return;
            }

            var original = typeof(Action<,>).MakeGenericType(type, typeof(float));
            var detour = typeof(Action<,,>).MakeGenericType(original, type, typeof(float));
            var body = typeof(RangedAim).GetMethod(nameof(OnGunUpdate), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type);
            _gunHook = new Hook(method, Delegate.CreateDelegate(detour, body));
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("aim-hook", ex);
        }
    }

    public static void DisposeHook()
    {
        _gunHook?.Dispose();
        _gunHook = null;
    }

    public static bool IsSilentAimArmed()
    {
        if (!CheatFlags.SilentAim || !MeleeHost.State.HasActive)
            return false;
        if (!MeleeWorld.TryGetLocalPlayer(out var player))
            return false;
        var ent = IoCManager.Resolve<IEntityManager>();
        return ent.System<SharedGunSystem>().TryGetGun(player, out _);
    }

    private static void OnGunUpdate<T>(Action<T, float> orig, T self, float frameTime)
    {
        if (!IsSilentAimArmed())
        {
            orig(self, frameTime);
            return;
        }

        // SharedGunSystem.Update recharges ammo. GunSystem.Update would also shoot at the mouse.
        try
        {
            if (self is not null)
                RunSharedGunUpdate(self, frameTime);
            if (!IoCManager.Resolve<IGameTiming>().IsFirstTimePredicted)
                return;
            TryShoot();
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("aim-update", ex);
        }
    }

    public static void TickThrow()
    {
        if (!CheatFlags.SilentAim || !MeleeHost.State.HasActive)
            return;
        if (!MeleeWorld.TryGetLocalPlayer(out var player))
            return;

        try
        {
            var timing = IoCManager.Resolve<IGameTiming>();
            if (!timing.IsFirstTimePredicted)
                return;

            var ent = IoCManager.Resolve<IEntityManager>();
            var inputSys = ent.System<InputSystem>();
            if (inputSys.CmdStates.GetState(ContentKeyFunctions.ThrowItemInHand) != BoundKeyState.Down)
                return;

            var hands = ent.System<Content.Shared.Hands.EntitySystems.SharedHandsSystem>();
            if (!hands.TryGetActiveItem(player, out var item) || item is null)
                return;
            if (ent.HasComponent<GunComponent>(item.Value))
                return;

            MeleeHost.State.PreferCloserLowerHp(
                uid => MeleeWorld.Distance(player, uid),
                MeleeWorld.HpLeft);

            var target = MeleeHost.State.Active;
            var xforms = ent.System<SharedTransformSystem>();
            if (!ent.TryGetComponent(player, out TransformComponent? playerXform)
                || !ent.TryGetComponent(target, out TransformComponent? targetXform))
                return;

            var from = xforms.GetWorldPosition(playerXform);
            var to = xforms.GetWorldPosition(targetXform);
            var delta = to - from;
            if (delta.LengthSquared() < 0.0001f)
                return;

            ThrowItem(ent, item.Value, delta, player);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("aim-throw", ex);
        }
    }

    private static Type? _throwType;
    private static MethodInfo? _throwMethod;
    private static bool _throwMissLogged;

    /// <summary>
    /// Fork-safe throw. Forks change the <c>TryThrow</c> signature (Goob appends unanchor
    /// args), so a compile-time call throws MissingMethodException at JIT and kills the
    /// frame loop. Bind the live overload at runtime instead and fill only its parameters.
    /// </summary>
    private static void ThrowItem(IEntityManager ent, EntityUid item, Vector2 delta, EntityUid player)
    {
        var system = ent.System<ThrowingSystem>();
        var type = system.GetType();

        if (_throwType != type)
        {
            _throwType = type;
            _throwMethod = ResolveThrow(type);
            _throwMissLogged = false;
        }

        if (_throwMethod is null)
        {
            if (!_throwMissLogged)
            {
                _throwMissLogged = true;
                MeleeHost.Log("aim: seam missing ThrowingSystem.TryThrow");
            }

            return;
        }

        try
        {
            _throwMethod.Invoke(system, BuildThrowArgs(_throwMethod, item, delta, player));
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("aim-throw-invoke", ex);
        }
    }

    private static MethodInfo? ResolveThrow(Type type)
    {
        MethodInfo? best = null;
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (!string.Equals(method.Name, "TryThrow", StringComparison.Ordinal))
                continue;

            var ps = method.GetParameters();
            if (ps.Length < 2 || ps[0].ParameterType != typeof(EntityUid) || ps[1].ParameterType != typeof(Vector2))
                continue;

            // Smallest matching overload wins: that is the fork-era-compatible one.
            if (best is null || ps.Length < best.GetParameters().Length)
                best = method;
        }

        return best;
    }

    private static object?[] BuildThrowArgs(MethodInfo method, EntityUid item, Vector2 delta, EntityUid player)
    {
        var ps = method.GetParameters();
        var args = new object?[ps.Length];
        var directionGiven = false;

        for (var i = 0; i < ps.Length; i++)
        {
            var p = ps[i];
            var t = p.ParameterType;

            if (t == typeof(EntityUid))
                args[i] = item;
            else if (t == typeof(Vector2) && !directionGiven)
            {
                args[i] = delta;
                directionGiven = true;
            }
            else if (Nullable.GetUnderlyingType(t) == typeof(EntityUid))
                args[i] = player;
            else if (p.HasDefaultValue && p.DefaultValue is not DBNull)
                args[i] = p.DefaultValue;
            else if (t.IsValueType)
                args[i] = Activator.CreateInstance(t);
            else
                args[i] = null;
        }

        return args;
    }

    private static void TryShoot()
    {
        if (!MeleeWorld.TryGetLocalPlayer(out var player))
            return;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!MeleeAttack.IsCombatReady(player))
        {
            MeleeAttack.SyncCombatMode(player, want: true);
            return;
        }

        var guns = ent.System<SharedGunSystem>();
        if (!guns.TryGetGun(player, out var gun))
            return;

        var timing = IoCManager.Resolve<IGameTiming>();
        if (gun.Comp.NextFire > timing.CurTime)
            return;

        MeleeHost.State.PreferCloserLowerHp(
            uid => MeleeWorld.Distance(player, uid),
            MeleeWorld.HpLeft);

        var target = MeleeHost.State.Active;
        if (!ent.EntityExists(target))
            return;

        var useKey = gun.Comp.UseKey ? EngineKeyFunctions.Use : EngineKeyFunctions.UseSecondary;
        var inputSys = ent.System<InputSystem>();
        var fireHeld = inputSys.CmdStates.GetState(useKey) == BoundKeyState.Down || gun.Comp.BurstActivated;
        var wantShoot = CheatFlags.AutoFire || fireHeld;

        if (!wantShoot)
        {
            if (gun.Comp.ShotCounter != 0)
            {
                ent.RaisePredictiveEvent(new RequestStopShootEvent
                {
                    Gun = ent.GetNetEntity(gun.Owner),
                });
            }

            return;
        }

        // Semi and burst refuse another shot until ShotCounter is cleared. Full-auto does not.
        if (NeedsShotReset(gun.Comp))
        {
            ent.RaisePredictiveEvent(new RequestStopShootEvent
            {
                Gun = ent.GetNetEntity(gun.Owner),
            });
            return;
        }

        if (!ent.TryGetComponent(player, out TransformComponent? playerXform)
            || !ent.TryGetComponent(target, out TransformComponent? targetXform))
            return;
        if (playerXform.MapID != targetXform.MapID || playerXform.MapID == MapId.Nullspace)
            return;

        if (!CheatFlags.AllowCollateral && !MeleeWorld.IsHumanoidPathClear(player, target))
        {
            LogOnce($"silent: hold — path blocked to {MeleeWorld.NameOf(target)}");
            return;
        }

        if (CheatFlags.FaceTarget)
            MeleeTargeting.EnsureHead(player);

        var xforms = ent.System<SharedTransformSystem>();
        var physics = ent.System<SharedPhysicsSystem>();
        var from = xforms.GetWorldPosition(playerXform);
        var to = xforms.GetWorldPosition(targetXform);
        var aimWorld = ComputeLeadPoint(from, to, physics.GetMapLinearVelocity(target), gun.Comp.ProjectileSpeedModified);
        var coordinates = xforms.ToCoordinates(player, new MapCoordinates(aimWorld, playerXform.MapID));

        ent.RaisePredictiveEvent(new RequestShootEvent
        {
            Target = ent.GetNetEntity(target),
            Coordinates = ent.GetNetCoordinates(coordinates),
            Gun = ent.GetNetEntity(gun.Owner),
            Continuous = HoldToAttack(),
        });
    }

    /// <summary>Semi and burst keep ShotCounter until a stop. A second shoot in that state fires zero rounds.</summary>
    private static bool NeedsShotReset(GunComponent gun)
    {
        if (gun.ShotCounter == 0 || gun.BurstActivated)
            return false;
        return gun.SelectedMode is not SelectiveFire.FullAuto;
    }

    private static bool HoldToAttack()
    {
        try
        {
            return IoCManager.Resolve<IConfigurationManager>().GetCVar(CCVars.ControlHoldToAttackRanged);
        }
        catch
        {
            return false;
        }
    }

    private static void RunSharedGunUpdate(object self, float frameTime)
    {
        _sharedGunUpdate ??= typeof(SharedGunSystem).GetMethod(
            nameof(SharedGunSystem.Update),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly,
            binder: null,
            types: [typeof(float)],
            modifiers: null);
        _sharedGunUpdate?.Invoke(self, [frameTime]);
    }

    internal static Vector2 ComputeLeadPoint(Vector2 from, Vector2 to, Vector2 targetVel, float projectileSpeed)
    {
        var toTarget = to - from;
        var distSq = toTarget.LengthSquared();
        if (distSq < 0.0001f)
            return to;

        var speed = MathF.Max(1f, projectileSpeed);
        var speedSq = speed * speed;
        var a = Vector2.Dot(targetVel, targetVel) - speedSq;
        var b = 2f * Vector2.Dot(toTarget, targetVel);
        var c = distSq;

        float t;
        if (MathF.Abs(a) < 0.0001f)
        {
            t = MathF.Sqrt(distSq) / speed;
        }
        else
        {
            var disc = b * b - 4f * a * c;
            if (disc < 0f)
            {
                t = MathF.Sqrt(distSq) / speed;
            }
            else
            {
                var sqrt = MathF.Sqrt(disc);
                var t1 = (-b - sqrt) / (2f * a);
                var t2 = (-b + sqrt) / (2f * a);
                t = t1 > 0.02f ? t1 : t2;
                if (t < 0.02f)
                    t = MathF.Sqrt(distSq) / speed;
            }
        }

        t = Math.Clamp(t, 0f, 1.25f);
        return to + targetVel * t;
    }

    private static void LogOnce(string line)
    {
        if (string.Equals(_lastLog, line, StringComparison.Ordinal))
            return;
        _lastLog = line;
        MeleeHost.Log(line);
    }
}
