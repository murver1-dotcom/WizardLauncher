// layer: game | responsibility: StatusIcon-aligned world anchors (eye frame + sprite offset)
using System.Numerics;
using Robust.Client.GameObjects;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Mirrors <c>StatusIconOverlay</c> / Chrono layout: local offsets live in the
/// <c>R(-eyeRot) * T(worldPos)</c> frame. Adding <see cref="Box2"/> extents as raw
/// world XY (without <c>-eyeRot</c>) parks markers diagonally off the sprite whenever
/// the eye is rotated — common on Goob/Reserve shuttles and facing camera.
/// </summary>
internal static class HudAnchor
{
    /// <summary>Local feet point under the StatusIcon box (optional sprite offset).</summary>
    public static Vector2 LocalFeet(Box2 bounds, Vector2 spriteOffset = default)
    {
        var midX = (bounds.Left + bounds.Right) * 0.5f;
        return new Vector2(midX + spriteOffset.X, bounds.Bottom + spriteOffset.Y);
    }

    /// <summary>Local top-center of the StatusIcon box (labels / overhead).</summary>
    public static Vector2 LocalTop(Box2 bounds, Vector2 spriteOffset = default)
    {
        var midX = (bounds.Left + bounds.Right) * 0.5f;
        return new Vector2(midX + spriteOffset.X, bounds.Top + spriteOffset.Y);
    }

    /// <summary>
    /// World position of a local HUD point. Same composition as StatusIcon:
    /// <c>worldPos + (-eyeRot).Rotate(local)</c>.
    /// </summary>
    public static Vector2 WorldFromLocal(Vector2 worldPos, Angle eyeRot, Vector2 local)
        => worldPos + (-eyeRot).RotateVec(local);

    public static Vector2 SpriteOffset(SpriteComponent? sprite)
        => sprite is null ? Vector2.Zero : sprite.Offset;

    /// <summary>
    /// Goob Chrono <c>EntityHealthBarOverlay</c> dropped <c>sprite.Offset</c>; Vanilla keeps it.
    /// Stamina/labels that must sit on Chrono HP should follow the running fork.
    /// </summary>
    public static Vector2 ChronoBarOffset(SpriteComponent? sprite, bool goobChrono)
        => goobChrono || sprite is null ? Vector2.Zero : sprite.Offset;
}
