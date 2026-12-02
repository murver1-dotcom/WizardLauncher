// layer: game | responsibility: fixed top-center multi-target combat panel (Framer gergeg)
using System.Globalization;
using System.Numerics;
using Content.Client.Resources;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

/// <summary>
/// One compact list: one row per slotted target (01–04). Active row highlighted;
/// switching Active changes highlight only — row order follows stable slots.
/// Anchored top-center so it does not sit under vanilla action icons.
/// </summary>
internal sealed class NakiCombatHudOverlay : Overlay
{
    private static readonly Color PanelBg = new(0x11 / 255f, 0x1A / 255f, 0x22 / 255f, 0.92f);
    private static readonly Color RowBg = new(0x11 / 255f, 0x1A / 255f, 0x22 / 255f, 0.55f);
    private static readonly Color RowBgActive = new(0x16 / 255f, 0x24 / 255f, 0x2E / 255f, 0.92f);
    private static readonly Color Border = Color.FromHex("#42515C");
    private static readonly Color BorderActive = Color.FromHex("#70DCEB");
    private static readonly Color NameColor = Color.FromHex("#FFFFFF");
    private static readonly Color LabelMuted = Color.FromHex("#8A959E");
    private static readonly Color ValueLight = Color.FromHex("#D5DDE4");
    private static readonly Color HpFill = Color.FromHex("#83D99B");
    private static readonly Color HpTrack = new(0.15f, 0.20f, 0.24f, 0.9f);
    private static readonly Color CritHot = Color.FromHex("#F0C674");

    private const float PrefWidth = 300f;
    private const float SideMargin = 12f;
    private const float Pad = 9f;
    private const float RowGap = 5f;
    private const float BarH = 3f;
    private const float TopOffset = 48f;

    private Font? _fontName;
    private Font? _fontSmall;
    private readonly List<(EntityUid Uid, int Slot)> _ordered = new(4);

    public static UIBox2? LastPanelScreen { get; private set; }

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public NakiCombatHudOverlay() => ZIndex = 9_500;

    protected override void Draw(in OverlayDrawArgs args)
    {
        LastPanelScreen = null;

        // Show whenever захват has a lock — hit counter must appear even if Melee toggle lags.
        if (!MeleeHost.State.HasActive || IoCManager.Instance is null)
            return;

        // Slots are normally synced from the combat tick. Draw path syncs too, so a missed
        // PushOverlayRanks (hud not installed yet) does not hide the panel.
        TargetSlotMap.Sync(MeleeHost.State.Selection);
        TargetSlotMap.FillOrdered(_ordered);
        if (_ordered.Count == 0)
            _ordered.Add((MeleeHost.State.Active, 1));

        var ent = IoCManager.Resolve<IEntityManager>();
        var active = MeleeHost.State.Active;

        // Screen panel, not a world marker — a map mismatch was dropping every row and hiding the counter.
        for (var i = _ordered.Count - 1; i >= 0; i--)
        {
            if (!ent.EntityExists(_ordered[i].Uid))
                _ordered.RemoveAt(i);
        }

        if (_ordered.Count == 0)
            return;

        var cache = IoCManager.Resolve<IResourceCache>();
        _fontName ??= cache.GetFont("/Fonts/NotoSans/NotoSans-Bold.ttf", 13);
        _fontSmall ??= cache.GetFont("/Fonts/NotoSans/NotoSans-Bold.ttf", 11);

        var vp = args.ViewportBounds;
        var panelW = Math.Max(180f, Math.Min(PrefWidth, vp.Width - SideMargin * 2f));
        var panelX = vp.Left + (vp.Width - panelW) * 0.5f;
        var panelY = vp.Top + TopOffset;

        // Two meta lines so "До крита / уд." is never covered by the damage label.
        var rowInnerH = 18f + RowGap + BarH + RowGap + 28f;
        var panelH = Pad + _ordered.Count * rowInnerH + (_ordered.Count - 1) * RowGap + Pad;

        var handle = args.ScreenHandle;
        var panel = new UIBox2(panelX, panelY, panelX + panelW, panelY + panelH);
        LastPanelScreen = panel;

        handle.DrawRect(panel, PanelBg, filled: true);
        handle.DrawRect(panel, Border, filled: false);

        var y = panelY + Pad;
        var innerW = panelW - Pad * 2f;
        var ru = CultureInfo.GetCultureInfo("ru-RU");

        foreach (var (uid, slot) in _ordered)
        {
            var isActive = uid.Equals(active);
            if (!TargetCombatStore.TryGet(uid, out var snap))
            {
                snap = new TargetHitFeedback.CombatSnapshot(
                    MeleeWorld.NameOf(uid),
                    MeleeWorld.HpLeft(uid),
                    false,
                    null,
                    null,
                    false,
                    true);
            }

            var row = new UIBox2(panelX + 2f, y - 2f, panelX + panelW - 2f, y + rowInnerH + 2f);
            handle.DrawRect(row, isActive ? RowBgActive : RowBg, filled: true);
            handle.DrawRect(row, isActive ? BorderActive : Border, filled: false);

            var x0 = panelX + Pad;
            var slotStr = TargetSlotMap.Format(slot);
            var hpText = $"{Math.Clamp(snap.HpFraction, 0f, 1f) * 100f:0.#}%";
            var hpW = NakiTheme.EstimateWidth(hpText, 13);
            var slotW = NakiTheme.EstimateWidth(slotStr, 13) + 8f;
            var nameBudget = Math.Max(32f, innerW - slotW - hpW - 16f);
            var name = NakiTheme.Truncate(snap.Name, 13, nameBudget);

            _ = NakiTheme.DrawOutlinedLabelLeft(handle, new Vector2(x0, y), slotStr, 13, _fontName!, BorderActive);
            // Thin cyan underline under the slot numeral.
            var underlineW = Math.Max(10f, NakiTheme.EstimateWidth(slotStr, 13) - 2f);
            handle.DrawRect(
                new UIBox2(x0, y + 14f, x0 + underlineW, y + 15.5f),
                BorderActive,
                filled: true);
            _ = NakiTheme.DrawOutlinedLabelLeft(handle, new Vector2(x0 + slotW, y), name, 13, _fontName!, NameColor);
            _ = NakiTheme.DrawOutlinedLabelLeft(
                handle,
                new Vector2(panelX + panelW - Pad - hpW, y),
                hpText,
                13,
                _fontName!,
                ValueLight);

            var barY = y + 18f + RowGap;
            var bar = new UIBox2(x0, barY, x0 + innerW, barY + BarH);
            handle.DrawRect(bar, HpTrack, filled: true);
            var fillW = innerW * Math.Clamp(snap.HpFraction, 0f, 1f);
            if (fillW > 0.5f)
                handle.DrawRect(new UIBox2(bar.Left, bar.Top, bar.Left + fillW, bar.Bottom), HpFill, filled: true);

            var metaY = barY + BarH + RowGap;
            var dmgLabel = "Урон/удар";
            var critLabel = snap.GibMode ? "До гиба" : "До крита";
            string dmgValue = snap.DamagePerHitPercent is { } pct
                ? (snap.Approximate ? "≈" : "") + pct.ToString("0.#", ru) + "%"
                : "—";
            string critValue;
            var emphasize = false;
            if (snap.CritReady)
            {
                critValue = "КРИТ ГОТОВ";
                emphasize = true;
            }
            else if (snap.HitsRemaining is { } hits)
            {
                critValue = (snap.Approximate ? "≈" : "") + hits + " уд.";
                emphasize = hits <= 5;
            }
            else
                critValue = "—";

            var leftText = NakiTheme.Truncate($"{dmgLabel} {dmgValue}", 11, innerW);
            var rightText = NakiTheme.Truncate($"{critLabel} {critValue}", 11, innerW);
            var critColor = emphasize ? CritHot : ValueLight;
            _ = NakiTheme.DrawOutlinedLabelLeft(handle, new Vector2(x0, metaY), leftText, 11, _fontSmall!, LabelMuted);
            _ = NakiTheme.DrawOutlinedLabelLeft(handle, new Vector2(x0, metaY + 13f), rightText, 11, _fontSmall!, critColor);

            y += rowInnerH + RowGap;
        }
    }
}
