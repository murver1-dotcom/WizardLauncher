// layer: game | responsibility: face the active melee target before swinging
using System.Numerics;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

internal static class MeleeFacing
{
    /// <summary>
    /// Point the local player body at <paramref name="target"/> so the swing arc hits that entity
    /// (not a leftover mouse aim) when multiple targets are selected.
    /// </summary>
    public static void FaceTarget(EntityUid player, EntityUid target)
    {
        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            if (!ent.EntityExists(player) || !ent.EntityExists(target))
                return;

            var xforms = ent.System<SharedTransformSystem>();
            if (!ent.TryGetComponent(player, out TransformComponent? playerXform)
                || !ent.TryGetComponent(target, out TransformComponent? targetXform))
                return;

            if (playerXform.MapID != targetXform.MapID)
                return;

            var from = xforms.GetWorldPosition(playerXform);
            var to = xforms.GetWorldPosition(targetXform);
            var delta = to - from;
            if (delta.LengthSquared() < 0.0001f)
                return;

            var angle = Angle.FromWorldVec(delta);
            xforms.SetWorldRotation(player, angle);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("face-target", ex);
        }
    }
}
