// layer: game | responsibility: eye zoom slider (Cerberus Eye.Zoom) — portable via IEyeManager
using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.IoC;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

internal static class EyeZoom
{
    private static float _applied = 1f;

    public static void Tick()
    {
        if (!ForkCaps.EyeZoom || IoCManager.Instance is null)
            return;

        var want = CheatFlags.ZoomEnabled ? Math.Clamp(CheatFlags.Zoom, 0.5f, 8f) : 1f;
        if (MathF.Abs(want - _applied) < 0.001f && !CheatFlags.ZoomEnabled)
            return;

        try
        {
            var eyeManager = IoCManager.Resolve<IEyeManager>();
            var eye = eyeManager.CurrentEye;
            if (eye is null)
                return;

            // Zoom: larger value = more zoomed out in SS14 (eye.Zoom is scale).
            eye.Zoom = new Vector2(want, want);
            _applied = want;
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("eye-zoom", ex);
        }
    }

    public static void Reset()
    {
        CheatFlags.Zoom = 1f;
        CheatFlags.ZoomEnabled = false;
        _applied = 1f;
        try
        {
            if (IoCManager.Instance is null)
                return;
            var eye = IoCManager.Resolve<IEyeManager>().CurrentEye;
            if (eye is not null)
                eye.Zoom = Vector2.One;
        }
        catch
        {
            // ignore
        }
    }
}
