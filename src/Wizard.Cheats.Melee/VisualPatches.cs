// layer: game | responsibility: recoil patch + ensure EyeVision seams for Clyde/overlays
using System.Numerics;
using System.Reflection;
using MonoMod.RuntimeDetour;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Patches: recoil via KickCamera hook; Clyde/overlays reuse EyeVision hooks + CheatFlags.
/// </summary>
internal static class VisualPatches
{
    private static Hook? _recoilHook;

    public static void Tick()
    {
        EyeVision.EnsureHook();
        EnsureRecoil();
    }

    public static void Dispose()
    {
        _recoilHook?.Dispose();
        _recoilHook = null;
    }

    private static void EnsureRecoil()
    {
        if (_recoilHook is not null)
            return;
        if (!ForkCaps.NoRecoil)
            return;

        try
        {
            var sys = LiveSeam.Type("Content.Client.Camera.CameraRecoilSystem")
                      ?? LiveSeam.Type("Content.Shared.Camera.CameraRecoilSystem");
            if (sys is null)
                return;

            MethodInfo? method = null;
            foreach (var m in sys.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != "KickCamera")
                    continue;
                if (m.GetParameters().Length >= 2)
                {
                    method = m;
                    break;
                }
            }

            if (method is null)
                return;

            var ps = method.GetParameters();
            if (ps.Length >= 3)
            {
                var uidType = ps[0].ParameterType;
                var vecType = ps[1].ParameterType;
                var compType = ps[2].ParameterType;
                var original = typeof(Action<,,,>).MakeGenericType(sys, uidType, vecType, compType);
                var detour = typeof(Action<,,,,>).MakeGenericType(original, sys, uidType, vecType, compType);
                var body = typeof(VisualPatches).GetMethod(nameof(OnKick3), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(sys, uidType, vecType, compType);
                _recoilHook = new Hook(method, Delegate.CreateDelegate(detour, body));
                MeleeHost.Log("patch: recoil armed");
            }
            else if (ps.Length == 2)
            {
                var uidType = ps[0].ParameterType;
                var original = typeof(Action<,,>).MakeGenericType(sys, uidType, typeof(Vector2));
                var detour = typeof(Action<,,,>).MakeGenericType(original, sys, uidType, typeof(Vector2));
                var body = typeof(VisualPatches).GetMethod(nameof(OnKick2), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(sys, uidType);
                _recoilHook = new Hook(method, Delegate.CreateDelegate(detour, body));
                MeleeHost.Log("patch: recoil armed (2-arg)");
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("patch-recoil", ex);
        }
    }

    private static void OnKick3<TSys, TUid, TVec, TComp>(
        Action<TSys, TUid, TVec, TComp> original,
        TSys self,
        TUid uid,
        TVec recoil,
        TComp component)
    {
        if (CheatFlags.NoRecoil)
            return;
        original(self, uid, recoil, component);
    }

    private static void OnKick2<TSys, TUid>(
        Action<TSys, TUid, Vector2> original,
        TSys self,
        TUid uid,
        Vector2 recoil)
    {
        if (CheatFlags.NoRecoil)
            return;
        original(self, uid, recoil);
    }
}
