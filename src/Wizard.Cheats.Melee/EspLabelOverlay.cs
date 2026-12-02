// layer: game | responsibility: ESP nick/ckey/IP stack above native overhead HUD (Framer gergeg spec)
using System.Numerics;
using Content.Client.Resources;
using Content.Shared.Mobs;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Wizard.Cheats.Melee.Logic;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Screen-space identity labels. Visual top→bottom: IP, ckey, nickname
/// (only enabled non-empty fields). Bottom of stack 6 px above native overhead HUD.
/// </summary>
internal sealed class EspLabelOverlay : Overlay
{
    private const float GapAboveHudPx = 6f;
    private const float LineGapPx = 2f;
    private const float MaxTextWidthPx = 180f;
    private const float SafeMarginPx = 8f;
    private const float BlockGapPx = 4f;

    private static readonly Color NickAlive = Color.FromHex("#FFFFFF");
    private static readonly Color NickCrit = Color.FromHex("#FFD56A");
    private static readonly Color NickDead = Color.FromHex("#FF8A8A");
    private static readonly Color CkeyColor = Color.FromHex("#83DDEA");
    private static readonly Color IpColor = Color.FromHex("#BBC4CD");

    private readonly Dictionary<int, Font> _fonts = new();
    private readonly List<LabelBlock> _blocks = new();
    private EspOverlay? _source;

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public EspLabelOverlay() => ZIndex = 210;

    public void Bind(EspOverlay source) => _source = source;

    protected override void Draw(in OverlayDrawArgs args)
    {
        // Master ESP off → hide labels only (Nick/Ckey/Ip settings preserved).
        if (_source is not { Enabled: true } || _source.Hits.Count == 0 || IoCManager.Instance is null)
            return;
        if (!CheatFlags.Nick && !CheatFlags.Ckey && !CheatFlags.Ip)
            return;

        var cache = IoCManager.Resolve<IResourceCache>();
        var ent = IoCManager.Resolve<IEntityManager>();
        var eye = IoCManager.Resolve<IEyeManager>();
        var xforms = ent.System<SharedTransformSystem>();
        var handle = args.ScreenHandle;
        var vp = args.ViewportBounds;
        var active = MeleeHost.State.HasActive ? MeleeHost.State.Active : default(EntityUid);

        _blocks.Clear();

        foreach (var hit in _source.Hits)
        {
            if (!ent.EntityExists(hit.Uid) || !ent.TryGetComponent(hit.Uid, out TransformComponent? xform))
                continue;
            if (xform.MapID != args.MapId)
                continue;

            try
            {
                if (!TryBuildLines(ent, hit, out var lines, out var totalH, out var maxW))
                    continue;

                var worldPos = xforms.GetWorldPosition(xform);
                var bounds = HudBounds.For(hit.Uid, ent);
                ent.TryGetComponent(hit.Uid, out SpriteComponent? sprite);
                var eyeRot = eye.CurrentEye.Rotation;
                var barOff = HudAnchor.ChronoBarOffset(sprite, ForkCaps.Goobstation);
                var overheadTop = OverheadTopWorld(worldPos, bounds, eyeRot, barOff);
                var anchor = eye.WorldToScreen(overheadTop);

                // Bottom of last line (nickname) sits GapAboveHudPx above native HUD top.
                var blockBottom = anchor.Y - GapAboveHudPx;
                var blockTop = blockBottom - totalH;
                var left = anchor.X - maxW * 0.5f;

                _blocks.Add(new LabelBlock(
                    hit.Uid,
                    lines,
                    left,
                    blockTop,
                    maxW,
                    totalH,
                    hit.Uid.Equals(active)));
            }
            catch
            {
                // stale uid / eye
            }
        }

        ResolveCollisionsAndClamp(vp);

        foreach (var block in _blocks)
        {
            if (block.Suppressed)
                continue;

            var y = block.Top;
            foreach (var line in block.Lines)
            {
                var font = FontFor(cache, line.Size);
                var center = new Vector2(block.Left + block.Width * 0.5f, y);
                _ = NakiTheme.DrawOutlinedLabel(handle, center, line.Text, line.Size, font, line.Color);
                y += line.Height + LineGapPx;
            }
        }
    }

    private static bool TryBuildLines(
        IEntityManager ent,
        EspHit hit,
        out List<LabelLine> lines,
        out float totalH,
        out float maxW)
    {
        lines = new List<LabelLine>(3);
        totalH = 0f;
        maxW = 0f;

        var nickColor = hit.State switch
        {
            MobState.Critical => NickCrit,
            MobState.Dead => NickDead,
            _ => NickAlive,
        };

        // Visual top → bottom: IP, ckey, nickname. Disabled/empty → zero height.
        // IP: only when a real value exists (stub ResolveIp → null → zero height).
        TryStage(lines, CheatFlags.Ip ? ResolveIp(ent, hit.Uid) : null, smaller: true, IpColor);
        TryStage(lines, CheatFlags.Ckey ? ResolveCkey(ent, hit.Uid) : null, smaller: true, CkeyColor);
        TryStage(lines, CheatFlags.Nick ? hit.Name : null, smaller: false, nickColor);

        if (lines.Count == 0)
            return false;

        for (var i = 0; i < lines.Count; i++)
        {
            maxW = Math.Max(maxW, lines[i].Width);
            totalH += lines[i].Height + (i > 0 ? LineGapPx : 0f);
        }

        return true;
    }

    private static void TryStage(List<LabelLine> lines, string? raw, bool smaller, Color color)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var size = FontSize(raw.Length, smaller);
        var text = NakiTheme.Truncate(raw.Trim(), size, MaxTextWidthPx);
        var h = size + 4f;
        var w = NakiTheme.EstimateWidth(text, size);
        lines.Add(new LabelLine(text, size, color, h, w));
    }

    /// <summary>World point at the top of native overhead (HP / stamina), above HudBounds.Top.</summary>
    private static Vector2 OverheadTopWorld(Vector2 worldPos, Box2 bounds, Angle eyeRot, Vector2 barOffset)
    {
        var ppm = EyeManager.PixelsPerMeter;
        var extraPx = EspStaminaMeter.HpBarHeightPx + EspStaminaMeter.GapAboveHpPx;
        if (CheatFlags.EspPlus)
            extraPx += 7f;
        var local = HudAnchor.LocalTop(bounds, barOffset) + new Vector2(0f, extraPx / ppm);
        return HudAnchor.WorldFromLocal(worldPos, eyeRot, local);
    }

    private void ResolveCollisionsAndClamp(UIBox2i vp)
    {
        _blocks.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));

        var placed = new List<(float L, float T, float R, float B)>();
        if (NakiCombatHudOverlay.LastPanelScreen is { } c && c.Width > 1f && c.Height > 1f)
            placed.Add((c.Left, c.Top, c.Right, c.Bottom));

        for (var i = 0; i < _blocks.Count; i++)
        {
            var b = _blocks[i];
            var left = b.Left;
            var top = b.Top;
            var right = left + b.Width;
            var bottom = top + b.Height;

            if (left < vp.Left + SafeMarginPx)
            {
                var d = vp.Left + SafeMarginPx - left;
                left += d;
                right += d;
            }

            if (right > vp.Right - SafeMarginPx)
            {
                var d = right - (vp.Right - SafeMarginPx);
                left -= d;
                right -= d;
            }

            if (top < vp.Top + SafeMarginPx)
            {
                var d = vp.Top + SafeMarginPx - top;
                top += d;
                bottom += d;
            }

            // Push upward (smaller Y) until clear of higher-priority boxes.
            for (var guard = 0; guard < 24; guard++)
            {
                var moved = false;
                foreach (var (pl, pt, pr, pb) in placed)
                {
                    if (!Intersects(left, top, right, bottom, pl, pt, pr, pb, BlockGapPx))
                        continue;
                    // Move our bottom to just above their top (screen-up).
                    var newBottom = pt - BlockGapPx;
                    var dy = newBottom - bottom;
                    top += dy;
                    bottom += dy;
                    moved = true;
                    break;
                }

                if (!moved)
                    break;
            }

            var suppressed = top < vp.Top + SafeMarginPx - 1f;
            if (!suppressed)
            {
                foreach (var (pl, pt, pr, pb) in placed)
                {
                    if (Intersects(left, top, right, bottom, pl, pt, pr, pb, BlockGapPx * 0.5f))
                    {
                        suppressed = true;
                        break;
                    }
                }
            }

            // Selected target keeps drawing even if crowded.
            if (suppressed && b.Priority)
                suppressed = false;

            b.Left = left;
            b.Top = top;
            b.Suppressed = suppressed;
            _blocks[i] = b;

            if (!suppressed)
                placed.Add((left, top, right, bottom));
        }
    }

    private static bool Intersects(
        float l, float t, float r, float b,
        float ol, float ot, float orr, float ob,
        float pad)
    {
        return l < orr + pad && r > ol - pad && t < ob + pad && b > ot - pad;
    }

    private Font FontFor(IResourceCache cache, int size)
    {
        if (_fonts.TryGetValue(size, out var font))
            return font;
        font = cache.GetFont("/Fonts/NotoSans/NotoSans-Bold.ttf", size);
        _fonts[size] = font;
        return font;
    }

    private static int FontSize(int letters, bool smaller)
    {
        var baseSize = smaller ? 12 : 15;
        var shrink = Math.Max(0, letters - 8) / 2;
        return Math.Clamp(baseSize - shrink, smaller ? 10 : 12, smaller ? 13 : 17);
    }

    private static string? ResolveCkey(IEntityManager ent, EntityUid uid)
    {
        if (ent.TryGetComponent(uid, out ActorComponent? actor) && actor.PlayerSession is { } session)
            return session.Name;

        return null;
    }

    private static string? ResolveIp(IEntityManager ent, EntityUid uid) => null;

    private readonly record struct LabelLine(string Text, int Size, Color Color, float Height, float Width);

    private struct LabelBlock
    {
        public EntityUid Uid;
        public List<LabelLine> Lines;
        public float Left;
        public float Top;
        public float Width;
        public float Height;
        public bool Priority;
        public bool Suppressed;

        public LabelBlock(EntityUid uid, List<LabelLine> lines, float left, float top, float width, float height, bool priority)
        {
            Uid = uid;
            Lines = lines;
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            Priority = priority;
            Suppressed = false;
        }
    }
}
