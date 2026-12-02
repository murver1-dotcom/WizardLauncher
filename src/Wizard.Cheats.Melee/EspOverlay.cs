// layer: game | responsibility: ESP — pixel sprite highlight through FOV darkness (no boxes)
using System.Numerics;
using Content.Client.Resources;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

internal readonly record struct EspHit(
    EntityUid Uid,
    string Name,
    float Dist,
    MobState State);

/// <summary>
/// Re-draws mob sprites in WorldSpace (above FOV) so people stay pixel-perfect through darkness
/// even when Eyes are off. Includes sprite layers (body + hands / equipment).
/// </summary>
internal sealed class EspOverlay : Overlay
{
    private readonly List<EspHit> _hits = new();

    public bool Enabled { get; set; }
    public IReadOnlyList<EspHit> Hits => _hits;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    public EspOverlay() => ZIndex = 200;

    public void Refresh()
    {
        _hits.Clear();
        if (!Enabled || IoCManager.Instance is null)
            return;

        try
        {
            var players = IoCManager.Resolve<IPlayerManager>();
            if (players.LocalEntity is not { } local)
                return;

            var ent = IoCManager.Resolve<IEntityManager>();
            var xforms = ent.System<SharedTransformSystem>();
            if (!ent.TryGetComponent(local, out TransformComponent? localXform))
                return;

            var localPos = xforms.GetWorldPosition(localXform);
            var maxDist = EyeVision.EspRange;
            var query = ent.EntityQueryEnumerator<MobStateComponent, TransformComponent, MetaDataComponent, SpriteComponent>();
            while (query.MoveNext(out var uid, out var mob, out var xform, out var meta, out var sprite))
            {
                if (uid == local || !ent.EntityExists(uid))
                    continue;
                if (xform.MapID != localXform.MapID)
                    continue;
                if (!sprite.Visible)
                    continue;

                var world = xforms.GetWorldPosition(xform);
                var dist = Vector2.Distance(localPos, world);
                if (dist > maxDist)
                    continue;

                var name = string.IsNullOrWhiteSpace(meta.EntityName) ? uid.ToString() : meta.EntityName;
                _hits.Add(new EspHit(uid, name, dist, mob.CurrentState));
            }

            _hits.Sort(static (a, b) =>
            {
                var byPri = MeleeHost.State.PriorityOf(b.Uid).CompareTo(MeleeHost.State.PriorityOf(a.Uid));
                return byPri != 0 ? byPri : a.Dist.CompareTo(b.Dist);
            });
        }
        catch
        {
            _hits.Clear();
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!Enabled || _hits.Count == 0)
            return;

        var ent = IoCManager.Resolve<IEntityManager>();
        var sprites = ent.System<SpriteSystem>();
        var xforms = ent.System<SharedTransformSystem>();
        var handle = args.WorldHandle;
        var eyeRot = args.Viewport.Eye?.Rotation ?? default;

        foreach (var hit in _hits)
        {
            if (!ent.EntityExists(hit.Uid)
                || !ent.TryGetComponent(hit.Uid, out TransformComponent? xform)
                || !ent.TryGetComponent(hit.Uid, out SpriteComponent? sprite))
                continue;
            if (xform.MapID != args.MapId || !sprite.Visible)
                continue;

            var bounds = sprites.GetLocalBounds((hit.Uid, sprite));
            var worldPos = xforms.GetWorldPosition(xform);
            if (!bounds.Translated(worldPos).Intersects(args.WorldAABB))
                continue;

            var (position, rotation) = xforms.GetWorldPositionRotation(xform);
            sprites.RenderSprite((hit.Uid, sprite), handle, eyeRot, rotation, position);
        }

        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(null);
    }
}
