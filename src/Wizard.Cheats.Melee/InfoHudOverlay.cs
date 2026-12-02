// layer: game | responsibility: FPS/Ping/Online/Coords/TPS overlay (Cerberus info HUD)
using System.Globalization;
using System.Numerics;
using Content.Client.Resources;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Network;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Wizard.Cheats.Melee;

internal sealed class InfoHudOverlay : Overlay
{
    private Font? _font;
    private int _frames;
    private long _fpsWindowStart;
    private int _fps;

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public InfoHudOverlay() => ZIndex = 9_000;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!CheatFlags.InfoHud || IoCManager.Instance is null)
            return;

        _frames++;
        var now = Environment.TickCount64;
        if (_fpsWindowStart == 0)
            _fpsWindowStart = now;
        if (now - _fpsWindowStart >= 1000)
        {
            _fps = _frames;
            _frames = 0;
            _fpsWindowStart = now;
        }

        var cache = IoCManager.Resolve<IResourceCache>();
        _font ??= cache.GetFont("/Fonts/NotoSans/NotoSans-Regular.ttf", 13);
        var handle = args.ScreenHandle;
        var inv = CultureInfo.InvariantCulture;
        var vp = args.ViewportBounds;
        // Right edge of this viewport. Chat sits on the left; do not let a wide estimate drag the block over there.
        const float rightPad = 12f;
        const float lineH = 16f;
        var y = vp.Top + 12f;
        var rightLimit = vp.Right - rightPad;
        var leftLimit = vp.Left + vp.Width * 0.58f;

        void Line(string text)
        {
            var w = NakiTheme.EstimateWidth(text, 13);
            var x = MathF.Max(leftLimit, rightLimit - w);
            _ = NakiTheme.DrawOutlinedLabelLeft(handle, new Vector2(x, y), text, 13, _font!, Color.White);
            y += lineH;
        }

        if (CheatFlags.InfoFps)
            Line($"FPS: {_fps}");

        if (CheatFlags.InfoPing)
        {
            var ping = "?";
            try
            {
                var net = IoCManager.Resolve<IClientNetManager>();
                if (net.IsConnected)
                {
                    var ch = net.ServerChannel;
                    if (ch is not null)
                    {
                        var p = ch.GetType().GetProperty("Ping")?.GetValue(ch);
                        ping = p?.ToString() ?? "?";
                    }
                }
            }
            catch { /* ignore */ }
            Line($"PING: {ping} ms");
        }

        if (CheatFlags.InfoOnline)
        {
            var online = 0;
            try
            {
                online = IoCManager.Resolve<IPlayerManager>().PlayerCount;
            }
            catch { /* ignore */ }
            Line($"ONLINE: {online}");
        }

        if (CheatFlags.InfoCoords && MeleeWorld.TryGetLocalPlayer(out var player))
        {
            try
            {
                var ent = IoCManager.Resolve<IEntityManager>();
                var pos = ent.System<SharedTransformSystem>().GetWorldPosition(player);
                Line($"COORDS: {pos.X.ToString("0", inv)}, {pos.Y.ToString("0", inv)}");
            }
            catch { /* ignore */ }
        }

        if (CheatFlags.InfoTps)
        {
            var tps = "?";
            try
            {
                tps = IoCManager.Resolve<IGameTiming>().TickRate.ToString("0.0", inv);
            }
            catch { /* ignore */ }
            Line($"TPS: {tps}");
        }
    }
}
