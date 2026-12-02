// layer: game | responsibility: ESP+ — Framer L1 antag row / L2 life / L3 thirst / L4 ZZZ; silicon Fine/Crit/Dead
using System.Numerics;
using Content.Shared.Damage.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.SSDIndicator;
using Content.Shared.StatusIcon;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Wizard.Cheats.Melee;

/// <summary>Framer badge: admin-menu RSI + optional solid background (synd red / nuke black / thief white) + modulate (gang color).</summary>
internal readonly record struct EspAntagBadge(
    SpriteSpecifier Icon,
    EspAntagBadgeBg Background,
    string Key,
    Color Modulate);

internal enum EspAntagBadgeBg : byte
{
    None = 0,
    SyndicateRed = 1,
    NukeBlack = 2,
    ThiefWhite = 3,
}

internal sealed class EspPlusHit
{
    public EntityUid Uid;
    public float Dist;
    public MobState State;
    public bool IsSsd;
    /// <summary>
    /// Chrono ShowHealthIcons only emits Fine/Crit/Dead for Biological —
    /// silicon/borg/IPC need EspPlus to paint the life glyph.
    /// </summary>
    public bool NeedsSiliconLife;
    public readonly List<EspAntagBadge> Antags = new();
}

/// <summary>
/// Custom draw ONLY for Framer antag rules on top of Chrono.
/// Spec: https://ss14grtegre.framer.website/ — antag row right-anchored at L1, grows left;
/// when antags present, life state icon moves to L2 (Chrono life yielded via EspVisorHud).
/// </summary>
internal sealed class EspPlusOverlay : Overlay
{
    private const int IconPx = 8;
    /// <summary>Framer geometry: 8×8 cell, 9–10 px stride. One “slot left” = one stride (not a new L-level).</summary>
    private const int StridePx = 9;

    private static readonly SpriteSpecifier HealthFine =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/health_icons.rsi"), "Fine");
    private static readonly SpriteSpecifier HealthCritical =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/health_icons.rsi"), "Critical");
    private static readonly SpriteSpecifier HealthDead =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/health_icons.rsi"), "Dead");
    private static readonly SpriteSpecifier ThirstAlways =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/food_icons.rsi"), "thirsty");
    private static readonly SpriteSpecifier FallbackSkull =
        new SpriteSpecifier.Rsi(new ResPath("/Textures/Interface/Misc/job_icons.rsi"), "Syndicate");

    private static readonly Color BgSynd = new(0.75f, 0.12f, 0.12f, 1f);
    private static readonly Color BgNuke = Color.Black;
    private static readonly Color BgThief = new(0.95f, 0.95f, 0.95f, 1f);
    private static readonly Color NukeSRed = new(0xF1 / 255f, 0x03 / 255f, 0x03 / 255f, 1f);

    /// <summary>Red S pixels from job_icons Syndicate.png (white/border stripped) — row-major, y=0 top.</summary>
    private static readonly (byte X, byte Y)[] NukeSPixels =
    [
        (3, 2), (5, 2),
        (3, 3), (4, 3), (5, 3), (6, 3),
        (1, 5), (2, 5), (3, 5), (4, 5),
    ];

    private readonly List<EspPlusHit> _hits = new();
    private static readonly ProtoId<ShaderPrototype> UnshadedShader = "unshaded";
    private ShaderInstance? _unshaded;

    public bool Enabled { get; set; }
    public IReadOnlyList<EspPlusHit> Hits => _hits;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    public EspPlusOverlay() => ZIndex = 220;

    public void Refresh()
    {
        _hits.Clear();
        if (!Enabled || IoCManager.Instance is null)
        {
            EspVisorHud.SetAntagOwnsL1(Array.Empty<EntityUid>());
            return;
        }

        try
        {
            var players = IoCManager.Resolve<IPlayerManager>();
            if (players.LocalEntity is not { } local)
                return;

            var ent = IoCManager.Resolve<IEntityManager>();
            var protos = IoCManager.Resolve<IPrototypeManager>();
            var xforms = ent.System<SharedTransformSystem>();
            if (!ent.TryGetComponent(local, out TransformComponent? localXform))
                return;

            var localPos = xforms.GetWorldPosition(localXform);
            var maxDist = EyeVision.EspRange;
            var query = ent.EntityQueryEnumerator<MobStateComponent, TransformComponent, SpriteComponent>();
            while (query.MoveNext(out var uid, out var mob, out var xform, out var sprite))
            {
                if (!ent.EntityExists(uid) || !sprite.Visible)
                    continue;
                if (xform.MapID != localXform.MapID)
                    continue;

                var world = xforms.GetWorldPosition(xform);
                var dist = uid == local ? 0f : Vector2.Distance(localPos, world);
                if (dist > maxDist)
                    continue;

                var hit = new EspPlusHit
                {
                    Uid = uid,
                    Dist = dist,
                    State = mob.CurrentState,
                    IsSsd = IsSsd(ent, uid),
                    NeedsSiliconLife = NeedsSiliconLifeIcon(ent, uid),
                };

                EspAntagIcons.CollectBadges(uid, ent, protos, hit.Antags);
                DedupBadges(hit.Antags);

                // Antag row, L4 ZZZ, and/or silicon Fine/Crit/Dead (Chrono skips non-Biological).
                if (hit.Antags.Count > 0 || hit.IsSsd || hit.NeedsSiliconLife)
                    _hits.Add(hit);
            }

            EspVisorHud.SetAntagOwnsL1(_hits.Where(h => h.Antags.Count > 0).Select(h => h.Uid));
            _hits.Sort(static (a, b) => a.Dist.CompareTo(b.Dist));
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp+-refresh", ex);
            _hits.Clear();
            EspVisorHud.SetAntagOwnsL1(Array.Empty<EntityUid>());
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!Enabled || _hits.Count == 0)
            return;

        var ent = IoCManager.Resolve<IEntityManager>();
        var timing = IoCManager.Resolve<IGameTiming>();
        var sprites = ent.System<SpriteSystem>();
        var xforms = ent.System<SharedTransformSystem>();
        var handle = args.WorldHandle;
        var eyeRot = args.Viewport.Eye?.Rotation ?? default;
        _unshaded ??= IoCManager.Resolve<IPrototypeManager>().Index(UnshadedShader).Instance();

        var now = timing.RealTime;
        var cell = (float)IconPx / EyeManager.PixelsPerMeter;
        var stride = (float)StridePx / EyeManager.PixelsPerMeter;

        foreach (var hit in _hits)
        {
            if (!ent.EntityExists(hit.Uid)
                || !ent.TryGetComponent(hit.Uid, out TransformComponent? xform)
                || !ent.TryGetComponent(hit.Uid, out SpriteComponent? sprite))
                continue;
            if (xform.MapID != args.MapId)
                continue;

            var bounds = HudBounds.For(hit.Uid, ent);
            var worldPos = xforms.GetWorldPosition(xform);
            if (!bounds.Translated(worldPos).Intersects(args.WorldAABB))
                continue;

            var scaleMatrix = Matrix3Helpers.CreateScale(Vector2.One);
            var rotationMatrix = Matrix3Helpers.CreateRotation(-eyeRot);
            var worldMatrix = Matrix3Helpers.CreateTranslation(worldPos);
            handle.SetTransform(Matrix3x2.Multiply(rotationMatrix, Matrix3x2.Multiply(scaleMatrix, worldMatrix)));

            var leftEdge = -(bounds.Width + sprite.Offset.X) / 2f;
            var topY = (bounds.Height + sprite.Offset.Y) / 2f;
            var l1Y = topY - cell;
            var hasAntag = hit.Antags.Count > 0;
            var lifeSpec = hit.State switch
            {
                MobState.Critical => HealthCritical,
                MobState.Dead => HealthDead,
                _ => HealthFine,
            };

            if (hasAntag)
            {
                // L1 antag row — right edge at Chrono left origin, grows LEFT.
                for (var i = 0; i < hit.Antags.Count; i++)
                {
                    var badge = hit.Antags[i];
                    if (!TryFrame(sprites, badge.Icon, now, out var tex)
                        && !TryFrame(sprites, FallbackSkull, now, out tex))
                        continue;

                    var x = leftEdge - i * stride;
                    var dest = new Box2(x, l1Y, x + cell, l1Y + cell);
                    handle.UseShader(null);

                    // Nuke: Syndicate.png has baked white+red border — paint solid black plate + red S only.
                    if (badge.Background == EspAntagBadgeBg.NukeBlack)
                    {
                        handle.DrawRect(dest, BgNuke, filled: true);
                        DrawNukeS(handle, dest);
                        continue;
                    }

                    if (badge.Background != EspAntagBadgeBg.None)
                        handle.DrawRect(dest, BgColor(badge.Background), filled: true);

                    // Gang markers use prototype icon + gang Color tint (vanilla GangIconsSystem).
                    handle.DrawTextureRect(tex, dest, badge.Modulate);
                }

                // L2 life / L3 thirst (Chrono yielded).
                if (TryFrame(sprites, lifeSpec, now, out var lifeTex))
                {
                    handle.UseShader(_unshaded);
                    var l2Y = l1Y - stride;
                    handle.DrawTextureRect(lifeTex, new Box2(leftEdge, l2Y, leftEdge + cell, l2Y + cell));
                }

                if (CheatFlags.FoodWater)
                {
                    var thirstSpec = ResolveThirstIcon(ent, hit.Uid) ?? ThirstAlways;
                    if (TryFrame(sprites, thirstSpec, now, out var thirstTex))
                    {
                        handle.UseShader(null);
                        var l3Y = l1Y - 2 * stride;
                        handle.DrawTextureRect(thirstTex, new Box2(leftEdge, l3Y, leftEdge + cell, l3Y + cell));
                    }
                }
            }
            else if (hit.NeedsSiliconLife
                     && TryFrame(sprites, lifeSpec, now, out var siliconLifeTex))
            {
                // Chrono never emits HealthIcon for non-Biological — paint Fine/Crit/Dead at L1.
                handle.UseShader(_unshaded);
                handle.DrawTextureRect(
                    siliconLifeTex,
                    new Box2(leftEdge, l1Y, leftEdge + cell, l1Y + cell));
            }

            // L4 ZZZ — always bottom-left slot (Framer), never beside life.
            if (hit.IsSsd && TrySsdIcon(ent, hit.Uid, now, sprites, out var ssdTex))
            {
                handle.UseShader(_unshaded);
                var l4Y = l1Y - 3 * stride;
                handle.DrawTextureRect(ssdTex, new Box2(leftEdge, l4Y, leftEdge + cell, l4Y + cell));
            }

            handle.UseShader(null);
        }

        handle.SetTransform(Matrix3x2.Identity);
    }

    private static Color BgColor(EspAntagBadgeBg bg) => bg switch
    {
        EspAntagBadgeBg.SyndicateRed => BgSynd,
        EspAntagBadgeBg.NukeBlack => BgNuke,
        EspAntagBadgeBg.ThiefWhite => BgThief,
        _ => Color.Transparent,
    };

    private static void DedupBadges(List<EspAntagBadge> badges)
    {
        // Collapse family aliases: RevolutionaryFaction + headrev + rev → one badge (prefer headrev).
        for (var i = badges.Count - 1; i >= 0; i--)
        {
            var fi = Family(badges[i].Key);
            for (var j = 0; j < i; j++)
            {
                if (Family(badges[j].Key) != fi)
                    continue;
                // Keep the earlier slot; prefer headrev / ganghead over plain.
                if ((fi == "rev" || fi == "gang")
                    && badges[i].Key.Contains("head", StringComparison.OrdinalIgnoreCase)
                    && !badges[j].Key.Contains("head", StringComparison.OrdinalIgnoreCase))
                {
                    badges[j] = badges[i];
                }

                badges.RemoveAt(i);
                break;
            }
        }

        // Same S glyph: nuke plate wins over traitor/synd red (avoids double S on ops).
        if (badges.Exists(static b => Family(b.Key) == "nuke"))
        {
            for (var i = badges.Count - 1; i >= 0; i--)
            {
                if (Family(badges[i].Key) == "syndie")
                    badges.RemoveAt(i);
            }
        }
    }

    private static void DrawNukeS(DrawingHandleWorld handle, Box2 dest)
    {
        var pw = dest.Width / 8f;
        var ph = dest.Height / 8f;
        foreach (var (px, py) in NukeSPixels)
        {
            // Image y=0 is top of cell; Box2 Y grows up → flip.
            var left = dest.Left + px * pw;
            var bottom = dest.Bottom + (7 - py) * ph;
            handle.DrawRect(new Box2(left, bottom, left + pw, bottom + ph), NukeSRed, filled: true);
        }
    }

    private static string Family(string key)
    {
        if (key.Contains("head", StringComparison.OrdinalIgnoreCase)
            && key.Contains("rev", StringComparison.OrdinalIgnoreCase))
            return "rev";
        if (key.Contains("rev", StringComparison.OrdinalIgnoreCase))
            return "rev";
        if (key.Contains("heretic", StringComparison.OrdinalIgnoreCase)
            || key.Contains("ghoul", StringComparison.OrdinalIgnoreCase))
            return "heretic";
        if (key.Contains("wizard", StringComparison.OrdinalIgnoreCase)
            || key.Contains("apprentice", StringComparison.OrdinalIgnoreCase))
            return "wizard";
        if (key.Contains("changling", StringComparison.OrdinalIgnoreCase)
            || key.Contains("changeling", StringComparison.OrdinalIgnoreCase)
            || key.Contains("hivemind", StringComparison.OrdinalIgnoreCase))
            return "changeling";
        if (key.Contains("cosmic", StringComparison.OrdinalIgnoreCase)
            || key.Contains("cultist", StringComparison.OrdinalIgnoreCase))
            return "cosmic";
        if (key.Contains("synd", StringComparison.OrdinalIgnoreCase)
            || key.Contains("traitor", StringComparison.OrdinalIgnoreCase))
            return "syndie";
        if (key.Contains("nuke", StringComparison.OrdinalIgnoreCase)
            || key.Contains("operative", StringComparison.OrdinalIgnoreCase))
            return "nuke";
        // SleepingCarpFaction + MartialArts SleepingCarp both stamp the same carp glyph.
        if (key.Contains("carp", StringComparison.OrdinalIgnoreCase))
            return "carp";
        if (key.Contains("gang", StringComparison.OrdinalIgnoreCase))
            return "gang";
        return key.ToLowerInvariant();
    }

    private static SpriteSpecifier? ResolveThirstIcon(IEntityManager ent, EntityUid uid)
    {
        try
        {
            if (!ent.TryGetComponent(uid, out ThirstComponent? thirst))
                return null;
            var sys = ent.System<ThirstSystem>();
            if (sys.TryGetStatusIconPrototype(thirst, out var proto))
                return proto.Icon;
        }
        catch
        {
            // optional
        }

        return null;
    }

    private static bool IsSsd(IEntityManager ent, EntityUid uid)
    {
        try
        {
            return ent.TryGetComponent(uid, out SSDIndicatorComponent? ssd) && ssd.IsSSD;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Vanilla DecideHealthIcons only paints Biological. Silicon/borg/IPC get the HP bar only —
    /// EspPlus supplies Fine/Crit/Dead for those bodies.
    /// </summary>
    private static bool NeedsSiliconLifeIcon(IEntityManager ent, EntityUid uid)
    {
        try
        {
            if (!ent.TryGetComponent(uid, out DamageableComponent? dmg))
                return false;
            if (dmg.DamageContainerID is not { } container)
                return false;
            // ProtoId → string; Chrono only emits HealthIcon for Biological.
            return !string.Equals(container.Id, "Biological", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TrySsdIcon(
        IEntityManager ent,
        EntityUid uid,
        TimeSpan now,
        SpriteSystem sprites,
        out Texture tex)
    {
        tex = default!;
        try
        {
            if (!ent.TryGetComponent(uid, out SSDIndicatorComponent? ssd) || !ssd.IsSSD)
                return false;
            var protos = IoCManager.Resolve<IPrototypeManager>();
            if (!protos.TryIndex(ssd.Icon, out SsdIconPrototype? proto))
                return false;
            return TryFrame(sprites, proto.Icon, now, out tex);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryFrame(SpriteSystem sprites, SpriteSpecifier spec, TimeSpan now, out Texture tex)
    {
        tex = default!;
        try
        {
            var layer = sprites.GetFrame(spec, now);
            if (layer is null)
                return false;
            tex = layer;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
