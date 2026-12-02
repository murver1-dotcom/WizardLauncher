// layer: game | responsibility: feet RGB pulse ellipses + stable slot numerals (Framer option 02)
using System.Numerics;
using Content.Client.Resources;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Wizard.Cheats.Melee;

/// <summary>Screen-space slot numbers near feet markers (outside silhouette, not pulsing).</summary>
internal sealed class MeleeHudOverlay : Overlay
{
    private Font? _font;

    public List<(EntityUid Uid, int Slot, bool Active)> Numerals { get; } = new();

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public MeleeHudOverlay() => ZIndex = 10_000;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (MeleeHost.State.HasActive)
            MeleeHost.RefreshMarkers();
        if (Numerals.Count == 0 && !MeleeHost.State.HasActive)
            return;

        _font ??= IoCManager.Resolve<IResourceCache>()
            .GetFont("/Fonts/NotoSans/NotoSans-Bold.ttf", 12);

        var handle = args.ScreenHandle;
        var eye = IoCManager.Resolve<IEyeManager>();
        var ent = IoCManager.Resolve<IEntityManager>();
        var xforms = ent.System<SharedTransformSystem>();
        var eyeRot = eye.CurrentEye.Rotation;
        var timing = IoCManager.Resolve<IGameTiming>();
        var nowRt = timing.RealTime.TotalSeconds;
        var flash = nowRt < TargetHitFeedback.HitFlashUntilRt;

        foreach (var (uid, slot, active) in Numerals)
        {
            try
            {
                if (!ent.TryGetComponent(uid, out TransformComponent? xform))
                    continue;
                if (xform.MapID != args.MapId)
                    continue;

                var bounds = HudBounds.For(uid, ent);
                ent.TryGetComponent(uid, out SpriteComponent? sprite);
                var world = xforms.GetWorldPosition(xform);
                // Number sits beside the feet marker, outside the body (eye frame, not raw world XY).
                var feet = HudAnchor.WorldFromLocal(
                    world,
                    eyeRot,
                    HudAnchor.LocalFeet(bounds, HudAnchor.SpriteOffset(sprite)));
                var screen = eye.WorldToScreen(feet);
                var label = TargetSlotMap.Format(slot);
                var color = active ? Color.FromHex("#E8FBFF") : Color.FromHex("#A8B4BC").WithAlpha(0.85f);
                if (active && flash)
                    color = Color.FromHex("#FF6B4A");
                // Offset right of ellipse so it does not cover the character.
                NakiTheme.DrawOutlinedLabelLeft(
                    handle,
                    screen + new Vector2(18f, -2f),
                    label,
                    12,
                    _font,
                    color);

                // ESP+/захват attack pill — hits-to-crit + last hit % above the active target.
                if (active && TargetHitFeedback.TryFormatHud(uid, out var title, out var subtitle, out var accent))
                {
                    var overhead = HudAnchor.WorldFromLocal(
                        world,
                        eyeRot,
                        HudAnchor.LocalTop(bounds, HudAnchor.SpriteOffset(sprite)));
                    var pill = eye.WorldToScreen(overhead);
                    var line = string.IsNullOrWhiteSpace(subtitle) ? title : $"{title}  {subtitle}";
                    if (flash)
                        accent = Color.FromHex("#FF6B4A");
                    NakiTheme.DrawOutlinedLabel(
                        handle,
                        pill + new Vector2(0f, -14f),
                        line,
                        12,
                        _font,
                        accent);
                }
            }
            catch
            {
                // skip stale uid
            }
        }
    }
}

/// <summary>
/// Option 02 — two thin RGB elliptical waves under the feet (WorldSpaceBelowFOV).
/// Active: dual staggered pulse. Peers: 50% brightness, no continuous pulse.
/// </summary>
internal sealed class MeleeWorldOverlay : Overlay
{
    private const int Segments = 48;
    private const float RefCharWidthPx = 32f;
    private const float OuterWPx = 40f;
    private const float OuterHPx = 14f;
    private const float InnerWPx = 30f;
    private const float InnerHPx = 10f;
    private const float PulsePeriod = 1.6f;
    private const float GradientPeriod = 5f;
    private const float AcquireFade = 0.120f;
    private const float DeselectFade = 0.100f;

    public List<(EntityUid Uid, int Slot, bool Active)> Boxes { get; } = new();

    private EntityUid? _acquireUid;
    private double _acquireStartRt;
    private EntityUid? _fadeUid;
    private Vector2 _fadeFeet;
    private float _fadeCharW;
    private double _fadeStartRt;

    // Reused segment buffer — no per-frame alloc of geometry objects.
    private readonly Vector2[] _ring = new Vector2[Segments + 1];

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (MeleeHost.State.HasActive)
            MeleeHost.RefreshMarkers();
        var ent = IoCManager.Resolve<IEntityManager>();
        var xforms = ent.System<SharedTransformSystem>();
        var handle = args.WorldHandle;
        var timing = IoCManager.Resolve<IGameTiming>();
        var now = timing.RealTime.TotalSeconds;
        var ppm = EyeManager.PixelsPerMeter;
        var eyeRot = args.Viewport.Eye?.Rotation ?? default;

        EntityUid? activeUid = null;
        foreach (var (uid, _, active) in Boxes)
        {
            if (!active)
                continue;
            activeUid = uid;
            break;
        }

        if (activeUid is { } acquired)
        {
            if (_acquireUid is not { } prev || !prev.Equals(acquired))
            {
                _acquireUid = acquired;
                _acquireStartRt = now;
                _fadeUid = null;
            }
        }
        else if (_acquireUid is { } lost)
        {
            if (ent.EntityExists(lost) && ent.TryGetComponent(lost, out TransformComponent? fx)
                && fx.MapID == args.MapId)
            {
                var fb = HudBounds.For(lost, ent);
                ent.TryGetComponent(lost, out SpriteComponent? lostSprite);
                var wp = xforms.GetWorldPosition(fx);
                _fadeFeet = HudAnchor.WorldFromLocal(
                    wp,
                    eyeRot,
                    HudAnchor.LocalFeet(fb, HudAnchor.SpriteOffset(lostSprite)));
                _fadeCharW = fb.Width * ppm;
                _fadeUid = lost;
                _fadeStartRt = now;
            }

            _acquireUid = null;
        }

        // Draw rings in the StatusIcon eye frame so "feet" track the silhouette, not world -Y.
        foreach (var (uid, _, active) in Boxes)
        {
            if (!ent.EntityExists(uid) || !ent.TryGetComponent(uid, out TransformComponent? xform))
                continue;
            if (xform.MapID != args.MapId)
                continue;

            var bounds = HudBounds.For(uid, ent);
            ent.TryGetComponent(uid, out SpriteComponent? sprite);
            var worldPos = xforms.GetWorldPosition(xform);
            var localFeet = HudAnchor.LocalFeet(bounds, HudAnchor.SpriteOffset(sprite));
            var feet = HudAnchor.WorldFromLocal(worldPos, eyeRot, localFeet);
            var charW = bounds.Width * ppm;
            if (charW < 1f)
                charW = RefCharWidthPx;

            // Cull loosely around feet (world AABB).
            var cullR = (OuterWPx * (charW / RefCharWidthPx) * 0.6f) / ppm;
            var cull = new Box2(feet.X - cullR, feet.Y - cullR, feet.X + cullR, feet.Y + cullR);
            if (!cull.Intersects(args.WorldAABB))
                continue;

            var fadeIn = 1f;
            if (active && _acquireUid is { } a && a.Equals(uid))
            {
                var t = (float)Math.Clamp((now - _acquireStartRt) / AcquireFade, 0.0, 1.0);
                fadeIn = t;
            }

            var brightness = active ? 1f : 0.5f;
            if (active && now < TargetHitFeedback.HitFlashUntilRt)
                brightness = 1.35f;
            var worldMatrix = Matrix3Helpers.CreateTranslation(worldPos);
            var rotationMatrix = Matrix3Helpers.CreateRotation(-eyeRot);
            handle.SetTransform(Matrix3x2.Multiply(rotationMatrix, worldMatrix));
            DrawDualRings(handle, localFeet, charW, ppm, now, active, brightness * fadeIn);
        }

        if (_fadeUid is not null)
        {
            var t = (now - _fadeStartRt) / DeselectFade;
            if (t >= 1.0)
            {
                _fadeUid = null;
            }
            else
            {
                // Fade ring was cached in world space — draw with identity at that point.
                handle.SetTransform(Matrix3x2.Identity);
                DrawDualRings(handle, _fadeFeet, _fadeCharW, ppm, now, pulse: false, (float)(1.0 - t) * 0.5f);
            }
        }

        handle.SetTransform(Matrix3x2.Identity);
    }

    private void DrawDualRings(
        DrawingHandleWorld handle,
        Vector2 feet,
        float charWidthPx,
        float ppm,
        double now,
        bool pulse,
        float brightness)
    {
        if (brightness <= 0.01f)
            return;

        var s = charWidthPx / RefCharWidthPx;
        var baseRx = (OuterWPx * 0.5f * s) / ppm;
        var baseRy = (OuterHPx * 0.5f * s) / ppm;
        var innRx = (InnerWPx * 0.5f * s) / ppm;
        var innRy = (InnerHPx * 0.5f * s) / ppm;

        // Wave 0
        var (sc0, op0) = PulseFactors(now, 0f, pulse);
        DrawRgbEllipse(handle, feet, baseRx * sc0, baseRy * sc0, now, op0 * brightness);

        // Wave 1 — half-cycle offset
        var (sc1, op1) = PulseFactors(now, PulsePeriod * 0.5f, pulse);
        DrawRgbEllipse(handle, feet, innRx * sc1, innRy * sc1, now + 0.35, op1 * brightness);
    }

    private static (float Scale, float Opacity) PulseFactors(double now, float phaseOffset, bool pulse)
    {
        if (!pulse)
            return (1f, 0.55f);

        var u = (float)((now + phaseOffset) / PulsePeriod % 1.0);
        // Smooth triangle-ish: expand then fade; reset while nearly invisible.
        var wave = MathF.Sin(u * MathF.PI); // 0→1→0
        var scale = 0.90f + 0.22f * wave;   // 0.90 .. 1.12
        var opacity = 0.15f + 0.60f * (1f - wave); // bright when small, fade as expands
        // Spec: opacity 0.75 → 0.15 over pulse — invert mapping so peak opacity at start of expand.
        opacity = 0.75f - 0.60f * wave;
        return (scale, opacity);
    }

    private void DrawRgbEllipse(
        DrawingHandleWorld handle,
        Vector2 center,
        float rx,
        float ry,
        double now,
        float opacity)
    {
        if (rx <= 0f || ry <= 0f || opacity <= 0.01f)
            return;

        var phase = (float)(now / GradientPeriod); // revolutions
        for (var i = 0; i <= Segments; i++)
        {
            var ang = i / (float)Segments * MathF.Tau;
            _ring[i] = new Vector2(
                center.X + MathF.Cos(ang) * rx,
                center.Y + MathF.Sin(ang) * ry);
        }

        for (var i = 0; i < Segments; i++)
        {
            var hue = (i / (float)Segments + phase) % 1f;
            if (hue < 0f)
                hue += 1f;
            var color = Color.FromHsv(new Vector4(hue, 0.92f, 1f, Math.Clamp(opacity, 0f, 1f)));
            handle.DrawLine(_ring[i], _ring[i + 1], color);
        }
    }
}
