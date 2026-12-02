// layer: game | responsibility: detect which fork capabilities exist on the live client
namespace Wizard.Cheats.Melee.Seams;

/// <summary>Cached capability flags for UI gates and soft-disable.</summary>
internal static class ForkCaps
{
    private static bool _probed;
    private static long _nextReprobeMs;
    private static bool _antiSoap;
    private static bool _noClyde;
    private static bool _noSmoke;
    private static bool _noRecoil;
    private static bool _eyeZoom;
    private static bool _shitmed;
    private static bool _goobMartial;
    private static bool _goobAntags;
    private static bool _goobstationAsm;

    public static bool AntiSoap { get { Ensure(); return _antiSoap; } }
    public static bool NoClyde { get { Ensure(); return _noClyde; } }
    public static bool NoSmoke { get { Ensure(); return _noSmoke; } }
    public static bool NoRecoil { get { Ensure(); return _noRecoil; } }
    public static bool EyeZoom { get { Ensure(); return _eyeZoom; } }
    public static bool ShitmedTarget { get { Ensure(); return _shitmed; } }
    public static bool GoobMartial { get { Ensure(); return _goobMartial; } }
    public static bool GoobAntags { get { Ensure(); return _goobAntags; } }
    public static bool Goobstation { get { Ensure(); return _goobstationAsm; } }

    public static bool Available(string id) => id switch
    {
        "anti-soap" => AntiSoap,
        "no-clyde" => NoClyde,
        "no-smoke" => NoSmoke,
        "no-recoil" => NoRecoil,
        "no-overlays" => true, // Overlay.Draw always exists on Robust
        "eye-zoom" => EyeZoom,
        "info-hud" => true,
        "shitmed-target" => ShitmedTarget,
        "goob-martial" => GoobMartial,
        "goob-antags" => GoobAntags,
        _ => false,
    };

    public static void Invalidate()
    {
        _probed = false;
        LiveSeam.Invalidate();
    }

    private static void Ensure()
    {
        // Content.zip types often load after the first Install probe — re-check misses.
        if (_probed)
        {
            var missCore = !_antiSoap || !_eyeZoom;
            if (!missCore)
                return;
            var now = Environment.TickCount64;
            if (now < _nextReprobeMs)
                return;
            _nextReprobeMs = now + 2_000;
            LiveSeam.Invalidate();
        }

        _antiSoap = LiveSeam.Type("Content.Shared.Slippery.SlipperyComponent") is not null
                    && LiveSeam.Type("Content.Shared.StepTrigger.Components.StepTriggerComponent") is not null;
        _noClyde = LiveSeam.Method("Robust.Client.Graphics.Clyde.Clyde", "DrawOcclusionDepth") is not null
                   || LiveSeam.Type("Robust.Client.Graphics.Clyde.Clyde") is not null;
        // Corvax/Reserve/Mini/GoobLRP ship Chemistry.Visualizers; older trees used Fluids.
        _noSmoke = LiveSeam.Type("Content.Client.Chemistry.Visualizers.SmokeVisualizerSystem") is not null
                   || LiveSeam.Type("Content.Client.Fluids.SmokeVisualizerSystem") is not null;
        _noRecoil = LiveSeam.Method("Content.Shared.Camera.CameraRecoilSystem", "KickCamera") is not null
                    || LiveSeam.Method("Content.Client.Camera.CameraRecoilSystem", "KickCamera") is not null
                    || LiveSeam.Type("Content.Shared.Camera.CameraRecoilSystem") is not null
                    || LiveSeam.Type("Content.Client.Camera.CameraRecoilSystem") is not null;
        // IEye lives in the engine assembly (not content.zip) — also accept IEyeManager.
        _eyeZoom = LiveSeam.Type("Robust.Shared.Graphics.IEye") is not null
                   || LiveSeam.Type("Robust.Client.Graphics.IEye") is not null
                   || LiveSeam.Type("Robust.Client.Graphics.IEyeManager") is not null;
        _shitmed = LiveSeam.Type("Content.Shared._Shitmed.Targeting.TargetingComponent") is not null;
        // Real type on Corvax + Reserve + Mini + GoobLRP. MartialArtsComponent does not exist.
        _goobMartial = LiveSeam.Type("Content.Goobstation.Common.MartialArts.MartialArtsKnowledgeComponent") is not null
                       || LiveSeam.Type("Content.Goobstation.Shared.MartialArts.Components.CanPerformComboComponent") is not null
                       || LiveSeam.Type("Content.Goobstation.Shared.MartialArts.Components.GrantMartialArtKnowledgeComponent") is not null;
        _goobAntags = LiveSeam.Type("Content.Goobstation.Shared.Gangwars.Components.GangMemberComponent") is not null
                       || LiveSeam.Type("Content.Shared._Goobstation.Wizard.Components.WizardComponent") is not null
                       || AppDomain.CurrentDomain.GetAssemblies()
                           .Any(a => a.GetName().Name?.Contains("Goobstation", StringComparison.OrdinalIgnoreCase) == true);
        _goobstationAsm = _goobMartial || _goobAntags
                          || LiveSeam.Type("Content.Goobstation.Shared.MartialArts.SharedMartialArtsSystem") is not null
                          || AppDomain.CurrentDomain.GetAssemblies()
                              .Any(a => string.Equals(a.GetName().Name, "Content.Goobstation.Shared", StringComparison.Ordinal)
                                        || string.Equals(a.GetName().Name, "Content.Goobstation.Common", StringComparison.Ordinal));

        _probed = true;
        MeleeHost.Log(
            $"seams: anti-soap={_antiSoap} clyde={_noClyde} smoke={_noSmoke} recoil={_noRecoil} " +
            $"zoom={_eyeZoom} shitmed={_shitmed} martial={_goobMartial} goob={_goobstationAsm}");
    }
}
