// layer: game | responsibility: fixed StatusIcon bounds for HUD/capture (never sprite AABB)
using Content.Shared.StatusIcon.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Local-space StatusIcon box only. Callers must map through <see cref="HudAnchor"/>
/// (<c>-eyeRot</c> + optional sprite offset) — never add Left/Bottom as raw world XY.
/// </summary>
internal static class HudBounds
{
    /// <summary>Human StatusIcon prototype default — does not stretch when targeting head.</summary>
    private static readonly Box2 Fallback = new(-0.5f, -0.5f, 0.5f, 0.5f);

    public static Box2 For(EntityUid uid, IEntityManager ent)
    {
        if (ent.TryGetComponent(uid, out StatusIconComponent? status) && status.Bounds is { } b)
            return b;
        return Fallback;
    }
}
