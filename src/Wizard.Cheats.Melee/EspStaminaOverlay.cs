// layer: game | responsibility: ESP+ Framer stamina — 5 lightning pairs above Chrono HP
using System.Numerics;
using Content.Client.Damage.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.StatusIcon.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Wizard.Cheats.Melee.Logic;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

/// <summary>
/// World-space stamina strip: five overlapping ice-cyan lightning pairs.
/// Source mask 48×10 scaled to ~90% of Chrono HP width, 1.5 px above the bar.
/// </summary>
internal sealed class EspStaminaOverlay : Overlay
{
    private static readonly Color Lit = new(125 / 255f, 249 / 255f, 255 / 255f, 1f);
    private static readonly Color Dark = new(0.14f, 0.20f, 0.28f, 1f);
    private static readonly Color Seam = new(0.05f, 0.07f, 0.10f, 1f);

    public bool Enabled { get; set; }

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public EspStaminaOverlay() => ZIndex = 5;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!Enabled || IoCManager.Instance is null)
            return;

        try
        {
            DrawCore(args);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp-stamina-draw", ex);
        }
    }

    private void DrawCore(in OverlayDrawArgs args)
    {
        var players = IoCManager.Resolve<IPlayerManager>();
        if (players.LocalEntity is not { } local)
            return;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(local, out TransformComponent? localXform))
            return;

        var xforms = ent.System<SharedTransformSystem>();
        var sprites = ent.System<SpriteSystem>();
        var stamina = ent.System<StaminaSystem>();
        var localPos = xforms.GetWorldPosition(localXform);
        var maxDist = EyeVision.EspRange;
        var handle = args.WorldHandle;
        var eyeRot = args.Viewport.Eye?.Rotation ?? default;
        var ppm = EyeManager.PixelsPerMeter;
        var px = 1f / ppm;

        var scaleMatrix = Matrix3Helpers.CreateScale(Vector2.One);
        var rotationMatrix = Matrix3Helpers.CreateRotation(-eyeRot);

        var query = ent.EntityQueryEnumerator<StaminaComponent, MobStateComponent, TransformComponent, SpriteComponent>();
        while (query.MoveNext(out var uid, out var stam, out _, out var xform, out var sprite))
        {
            if (!ent.EntityExists(uid) || !sprite.Visible)
                continue;
            if (xform.MapID != args.MapId || xform.MapID != localXform.MapID)
                continue;

            var worldPos = xforms.GetWorldPosition(xform);
            if (Vector2.Distance(localPos, worldPos) > maxDist)
                continue;

            var bounds = ent.GetComponentOrNull<StatusIconComponent>(uid)?.Bounds
                         ?? sprites.GetLocalBounds((uid, sprite));
            if (!bounds.Translated(worldPos).Intersects(args.WorldAABB))
                continue;

            var crit = stam.CritThreshold;
            if (crit <= 0f)
                continue;

            var damage = stamina.GetStaminaDamage(uid, stam);
            var remaining = Math.Clamp(1f - damage / crit, 0f, 1f);
            var litDivs = EspStaminaMeter.LitDivisions(remaining);

            var worldMatrix = Matrix3Helpers.CreateTranslation(worldPos);
            var matty = Matrix3x2.Multiply(rotationMatrix, Matrix3x2.Multiply(scaleMatrix, worldMatrix));
            handle.SetTransform(matty);

            // Match EntityHealthBarOverlay: HP = [8, widthOfMob-8], origin at mob left + yOffset.
            var widthOfMobPx = bounds.Width * ppm;
            var hpWidthPx = EspStaminaMeter.ChronoHpWidthPx(widthOfMobPx);
            var displayScale = EspStaminaMeter.DisplayScaleForHpWidth(hpWidthPx);
            if (displayScale <= 0f)
                continue;

            var cell = px * displayScale;
            var stripWidthPx = EspStaminaMeter.StripWidthPx * displayScale;

            // Goob Chrono EntityHealthBarOverlay omits sprite.Offset; Vanilla keeps it.
            var barOff = HudAnchor.ChronoBarOffset(sprite, ForkCaps.Goobstation);
            var yOffset = bounds.Height * ppm / 2f - EspStaminaMeter.HpBarHeightPx;
            var barOriginX = barOff.X - widthOfMobPx * 0.5f * px;
            var barOriginY = barOff.Y + yOffset / ppm;
            // Chrono HP is symmetric in [pad, width-pad] → center = mob center.
            var hpCenterX = barOriginX + widthOfMobPx * 0.5f * px;
            var stripLeft = hpCenterX - stripWidthPx * 0.5f * px;
            var stripBottom = barOriginY + EspStaminaMeter.StripBottomPx() * px;

            for (var pair = 0; pair < EspStaminaMeter.PairCount; pair++)
            {
                var pairLeft = stripLeft + EspStaminaMeter.PairLeftPx(pair) * cell;
                var leftBolt = pair * 2;
                var rightBolt = leftBolt + 1;
                var leftLit = EspStaminaMeter.LitRowsFromBottom(litDivs, leftBolt);
                var rightLit = EspStaminaMeter.LitRowsFromBottom(litDivs, rightBolt);

                DrawBolt(handle, pairLeft, stripBottom, cell, leftLit);

                // Subtle seam only where right bolt overlaps left silhouette.
                DrawOverlapSeam(handle, pairLeft, stripBottom, cell);

                DrawBolt(
                    handle,
                    pairLeft + EspStaminaMeter.RightBoltOffsetPx() * cell,
                    stripBottom,
                    cell,
                    rightLit);
            }
        }

        handle.SetTransform(Matrix3x2.Identity);
    }

    /// <summary>
    /// One-pixel dark edge on shared columns (left lx ↔ right rx+3) so both zigzags stay readable.
    /// </summary>
    private static void DrawOverlapSeam(DrawingHandleWorld handle, float pairLeft, float bottom, float px)
    {
        var h = EspStaminaMeter.DivisionsPerBolt;
        var shift = (int)EspStaminaMeter.RightBoltShiftPx;
        for (var row = 0; row < h; row++)
        {
            for (var lx = 0; lx < EspStaminaMeter.MaskWidth; lx++)
            {
                var rx = lx - shift;
                if (rx < 0 || rx >= EspStaminaMeter.MaskWidth)
                    continue;
                if (!EspStaminaMeter.MaskSolid(row, lx) || !EspStaminaMeter.MaskSolid(row, rx))
                    continue;

                // Paint seam on the left edge of the right bolt (shared column).
                var ox = pairLeft + (shift + rx) * px;
                var oy = bottom + (h - 1 - row) * px;
                handle.DrawRect(new Box2(ox, oy, ox + px, oy + px), Seam, filled: true);
            }
        }
    }

    private static void DrawBolt(DrawingHandleWorld handle, float left, float bottom, float px, int litRowsFromBottom)
    {
        var h = EspStaminaMeter.DivisionsPerBolt;
        var w = EspStaminaMeter.MaskWidth;

        for (var row = 0; row < h; row++)
        {
            // Ten independent rows: dark from top, cyan from bottom.
            var lit = row >= h - litRowsFromBottom;
            var color = lit ? Lit : Dark;
            for (var x = 0; x < w; x++)
            {
                if (!EspStaminaMeter.MaskSolid(row, x))
                    continue;

                var ox = left + x * px;
                var oy = bottom + (h - 1 - row) * px;
                handle.DrawRect(new Box2(ox, oy, ox + px, oy + px), color, filled: true);
            }
        }
    }
}
