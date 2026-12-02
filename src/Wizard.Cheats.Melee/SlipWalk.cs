// layer: game | responsibility: Walk down just before soap, Walk up the instant it is clear
using System.Numerics;
using Content.Shared.Movement.Components;
using Content.Shared.Slippery;
using Content.Shared.StepTrigger.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;

namespace Wizard.Cheats.Melee;

/// <summary>
/// One Walk Down about 70ms before the body meets a slippery step, one Walk Up when it no longer will.
/// AntiAfk must not touch Walk while <see cref="HoldingWalk"/> is true.
/// </summary>
internal static class SlipWalk
{
    private const float LeadSeconds = 0.07f;
    private const string ShoesSlot = "shoes";

    private static bool _holding;
    private static string? _lastLog;

    public static bool HoldingWalk => _holding;

    public static void Tick()
    {
        if (!CheatFlags.AntiSoap || !MeleeWorld.TryGetLocalPlayer(out var player))
        {
            Release();
            return;
        }

        try
        {
            if (OnOrApproachingSoap(player))
                Hold();
            else
                Release();
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("slip-walk", ex);
            Release();
        }
    }

    private static void Hold()
    {
        if (_holding)
            return;
        if (!InputWalk.Send(BoundKeyState.Down).Sent)
            return;
        _holding = true;
        LogOnce("slip: walk on");
    }

    private static void Release()
    {
        if (!_holding)
            return;
        if (!InputWalk.Send(BoundKeyState.Up).Sent)
            return;
        _holding = false;
        LogOnce("slip: walk off");
    }

    private static bool OnOrApproachingSoap(EntityUid player)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        if (HasNoSlip(ent, player))
            return false;

        var xforms = ent.System<SharedTransformSystem>();
        var lookup = ent.System<EntityLookupSystem>();
        var physics = ent.System<SharedPhysicsSystem>();
        var containers = ent.System<SharedContainerSystem>();
        var mapId = xforms.GetMapId(player);
        var (walk, sprint) = ReadSpeeds(ent, player);

        var travel = physics.GetMapLinearVelocity(player);
        if (TryResolveMover(player, out var mover))
        {
            var wish = mover.WishDir;
            if (wish.LengthSquared() > travel.LengthSquared() + 0.04f)
                travel = wish;
            else if (travel.LengthSquared() < 0.04f && mover.HasDirectionalMovement)
            {
                var facing = xforms.GetWorldRotation(player).ToWorldVec();
                if (facing.LengthSquared() > 0.01f)
                    travel = Vector2.Normalize(facing) * MathF.Max(sprint, 0.1f);
            }
        }

        var body = lookup.GetWorldAABB(player);
        if (body.Right - body.Left < 0.05f && body.Top - body.Bottom < 0.05f)
        {
            var pos = xforms.GetWorldPosition(player);
            body = Box2.CenteredAround(pos, new Vector2(0.7f, 0.7f));
        }

        var ahead = body.Translated(travel * LeadSeconds);
        var broad = 4f + travel.Length() * LeadSeconds;
        var broad2 = broad * broad;
        var origin = xforms.GetWorldPosition(player);

        var query = ent.EntityQueryEnumerator<SlipperyComponent, StepTriggerComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var step, out var xform))
        {
            if (!step.Active || xform.MapID != mapId)
                continue;
            if (containers.IsEntityInContainer(uid))
                continue;
            if (sprint < step.RequiredTriggeredSpeed || walk >= step.RequiredTriggeredSpeed)
                continue;

            var soapPos = xforms.GetWorldPosition(xform);
            if ((soapPos - origin).LengthSquared() > broad2)
                continue;

            var soap = lookup.GetWorldAABB(uid, xform);
            if (soap.Right - soap.Left < 0.05f && soap.Top - soap.Bottom < 0.05f)
                soap = Box2.CenteredAround(soapPos, new Vector2(1f, 1f));

            if (body.Intersects(soap) || ahead.Intersects(soap))
                return true;
        }

        return false;
    }

    private static bool HasNoSlip(IEntityManager ent, EntityUid player)
    {
        if (ent.HasComponent<NoSlipComponent>(player))
            return true;

        try
        {
            var containers = ent.System<SharedContainerSystem>();
            if (!containers.TryGetContainer(player, ShoesSlot, out var bag) || bag.ContainedEntities.Count == 0)
                return false;
            return ent.HasComponent<NoSlipComponent>(bag.ContainedEntities[0]);
        }
        catch
        {
            return false;
        }
    }

    private static (float Walk, float Sprint) ReadSpeeds(IEntityManager ent, EntityUid player)
    {
        if (ent.TryGetComponent(player, out MovementSpeedModifierComponent? move))
            return (move.CurrentWalkSpeed, move.CurrentSprintSpeed);
        return (MovementSpeedModifierComponent.DefaultBaseWalkSpeed, MovementSpeedModifierComponent.DefaultBaseSprintSpeed);
    }

    private static bool TryResolveMover(EntityUid player, out InputMoverComponent mover)
    {
        mover = null!;
        var ent = IoCManager.Resolve<IEntityManager>();
        var uid = player;
        if (ent.TryGetComponent(player, out RelayInputMoverComponent? relay) && relay.RelayEntity.IsValid())
            uid = relay.RelayEntity;
        return ent.TryGetComponent(uid, out mover!);
    }

    private static void LogOnce(string line)
    {
        if (string.Equals(_lastLog, line, StringComparison.Ordinal))
            return;
        _lastLog = line;
        MeleeHost.Log(line);
    }
}
