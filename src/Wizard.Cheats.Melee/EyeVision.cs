// layer: game | responsibility: Eye — skip FOV occlusion; eyes+ = fullbright; suppress crit/death darkness
using System.Reflection;
using Content.Client.UserInterface.Systems.DamageOverlays.Overlays;
using Content.Shared.Mobs;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.IoC;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

internal static class EyeVision
{
    private static Hook? _hook;
    private static Hook? _damageOverlayHook;
    private static FieldInfo? _oldCritField;
    private static FieldInfo? _oldOxygenField;
    private static FieldInfo? _oldPainField;
    private static int _layer; // 0 off, 1 soft, 2 mid, 3 far
    private static bool _loggedMissing;
    private static bool _fullBrightOn;

    /// <summary>0 = off, 1..3 = Eyes+ layers (farther + thinner veil).</summary>
    public static int Layer
    {
        get => _layer;
        set
        {
            _layer = Math.Clamp(value, 0, 3);
            if (_layer > 0)
                EnsureHook();
            MeleeHost.Log(_layer == 0
                ? "eye: off"
                : $"eye: layer {_layer} (range {EspRange:0} veil {VeilAlpha:0.00})");
        }
    }

    public static bool Enabled
    {
        get => _layer > 0;
        set
        {
            if (value && _layer == 0)
                Layer = 1;
            else if (!value)
                Layer = 0;
        }
    }

    public static float EspRange => _layer switch
    {
        0 => Wizard.Cheats.Melee.Logic.MeleeTuning.EspRangeNear,
        1 => Wizard.Cheats.Melee.Logic.MeleeTuning.EspRangeMid,
        2 => Wizard.Cheats.Melee.Logic.MeleeTuning.EspRangeFar,
        _ => Wizard.Cheats.Melee.Logic.MeleeTuning.EspRangeFar
    };

    public static float VeilAlpha
    {
        get
        {
            // ICE / eyes+: zero veil — full bright wall vision.
            if (CheatFlags.Ice && _layer > 0)
                return 0f;
            var table = Wizard.Cheats.Melee.Logic.MeleeTuning.EyeVeilAlpha;
            return _layer >= 0 && _layer < table.Length ? table[_layer] : 0.28f;
        }
    }

    /// <summary>eyes = wall vision (occlusion skip + veil); eyes+ = same + fullbright (no lighting).</summary>
    public static void ApplyFromFlags()
    {
        if (!CheatFlags.Eyes)
        {
            Layer = 0;
            SetFullBright(false);
            return;
        }

        // eyes+ requires eyes; force layer 3 + night-vision style fullbright.
        Layer = CheatFlags.Ice ? 3 : 1;
        SetFullBright(CheatFlags.Ice);
    }

    /// <summary>Goob NightVision pattern: DrawLighting=false → full bright world.</summary>
    private static void SetFullBright(bool on)
    {
        if (_fullBrightOn == on)
            return;
        try
        {
            if (IoCManager.Instance is null)
                return;
            IoCManager.Resolve<ILightManager>().DrawLighting = !on;
            _fullBrightOn = on;
            MeleeHost.Log(on ? "eye: fullbright on (eyes+)" : "eye: fullbright off");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("eye-fullbright", ex);
        }
    }

    /// <summary>Cycle off → 1 → 2 → 3 → off (legacy).</summary>
    public static void CycleLayer()
    {
        Layer = _layer >= 3 ? 0 : _layer + 1;
    }

    public static void EnsureHook()
    {
        EnsureOcclusionHook();
        EnsureDamageOverlayHook();
    }

    /// <summary>
    /// When eyes are on, wipe crit/death circle darkness every frame (DamageOverlay forces
    /// full oxygen blackout while State==Critical even if CritLevel is 0).
    /// </summary>
    public static void TickSuppressCritDarkness()
    {
        if (!CheatFlags.Eyes || IoCManager.Instance is null)
            return;

        EnsureDamageOverlayHook();

        try
        {
            var overlays = IoCManager.Resolve<IOverlayManager>();
            if (!overlays.TryGetOverlay<DamageOverlay>(out var overlay))
                return;

            // Public targets the controller writes; private _old* drive the lerp that actually draws.
            overlay.State = MobState.Alive;
            overlay.CritLevel = 0f;
            overlay.DeadLevel = 0f;
            overlay.OxygenLevel = 0f;
            overlay.PainLevel = 0f;

            _oldCritField ??= typeof(DamageOverlay).GetField("_oldCritLevel", BindingFlags.Instance | BindingFlags.NonPublic);
            _oldOxygenField ??= typeof(DamageOverlay).GetField("_oldOxygenLevel", BindingFlags.Instance | BindingFlags.NonPublic);
            _oldPainField ??= typeof(DamageOverlay).GetField("_oldPainLevel", BindingFlags.Instance | BindingFlags.NonPublic);
            _oldCritField?.SetValue(overlay, 0f);
            _oldOxygenField?.SetValue(overlay, 0f);
            _oldPainField?.SetValue(overlay, 0f);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("eye-damage-clear", ex);
        }
    }

    private static void EnsureOcclusionHook()
    {
        if (_hook is not null)
            return;

        try
        {
            var client = typeof(IClyde).Assembly;
            var clyde = client.GetType("Robust.Client.Graphics.Clyde.Clyde", throwOnError: false)
                        ?? client.GetType("Robust.Client.Graphics.Clyde", throwOnError: false);
            if (clyde is null)
            {
                LogMissing("eye: seam missing type Clyde");
                return;
            }

            MethodInfo? method = null;
            foreach (var candidate in clyde.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (candidate.Name != "DrawOcclusionDepth")
                    continue;
                var ps = candidate.GetParameters();
                if (ps.Length == 4
                    && ps[1].ParameterType == typeof(int)
                    && ps[2].ParameterType == typeof(float)
                    && ps[3].ParameterType == typeof(int))
                {
                    method = candidate;
                    break;
                }
            }

            if (method is null)
            {
                LogMissing("eye: seam missing Clyde.DrawOcclusionDepth(Vector2,int,float,int)");
                return;
            }

            var vecType = method.GetParameters()[0].ParameterType;
            var original = typeof(Action<,,,,>).MakeGenericType(clyde, vecType, typeof(int), typeof(float), typeof(int));
            var detour = typeof(Action<,,,,,>).MakeGenericType(original, clyde, vecType, typeof(int), typeof(float), typeof(int));
            var body = typeof(EyeVision).GetMethod(nameof(OnDraw4), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(clyde, vecType);
            _hook = new Hook(method, Delegate.CreateDelegate(detour, body));
            MeleeHost.Log("eye: occlusion hook armed");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("eye-hook", ex);
        }
    }

    private static void EnsureDamageOverlayHook()
    {
        if (_damageOverlayHook is not null)
            return;

        try
        {
            MethodInfo? method = null;
            foreach (var candidate in typeof(DamageOverlay).GetMethods(
                         BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (candidate.Name != "Draw")
                    continue;
                var ps = candidate.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.Name.Contains("OverlayDrawArgs", StringComparison.Ordinal))
                {
                    method = candidate;
                    break;
                }
            }

            if (method is null)
            {
                LogMissing("eye: seam missing DamageOverlay.Draw");
                return;
            }

            // Detour: (orig, self, args) — OverlayDrawArgs may be by-ref (`in`).
            var argType = method.GetParameters()[0].ParameterType;
            var original = typeof(Action<,>).MakeGenericType(typeof(DamageOverlay), argType);
            var detour = typeof(Action<,,>).MakeGenericType(original, typeof(DamageOverlay), argType);
            var body = typeof(EyeVision).GetMethod(nameof(OnDamageDraw), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(argType);
            _damageOverlayHook = new Hook(method, Delegate.CreateDelegate(detour, body));
            MeleeHost.Log("eye: DamageOverlay.Draw hooked (crit/death clear)");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("eye-damage-hook", ex);
        }
    }

    private static void OnDamageDraw<TArgs>(Action<DamageOverlay, TArgs> orig, DamageOverlay self, TArgs args)
    {
        if (CheatFlags.Eyes || CheatFlags.NoOverlays)
            return;
        orig(self, args);
    }

    public static void Dispose()
    {
        SetFullBright(false);
        _hook?.Dispose();
        _hook = null;
        _damageOverlayHook?.Dispose();
        _damageOverlayHook = null;
        _layer = 0;
    }

    private static void OnDraw4<TClyde, TVec>(
        Action<TClyde, TVec, int, float, int> original,
        TClyde self,
        TVec lightPos,
        int width,
        float maxDist,
        int viewportY)
    {
        // eyes layers OR «Без Клайда» patch — same Clyde.DrawOcclusionDepth seam.
        if (_layer > 0 || CheatFlags.NoClyde)
            return;
        original(self, lightPos, width, maxDist, viewportY);
    }

    private static void LogMissing(string message)
    {
        if (_loggedMissing)
            return;
        _loggedMissing = true;
        MeleeHost.Log(message);
    }
}

/// <summary>
/// Soft cool dimming while Eye is on — readable wall vision without a white flood.
/// </summary>
internal sealed class EyeVeilOverlay : Overlay
{
    // DESIGN.md: bg-surface #0B0B0D — alpha from Eyes+ layer (thinner at higher layers).
    private static readonly Color Rim = new(0.91f, 0.93f, 0.98f, 0.04f);

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public EyeVeilOverlay() => ZIndex = 50;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!EyeVision.Enabled || EyeVision.VeilAlpha <= 0.001f)
            return;

        var veil = new Color(0.043f, 0.043f, 0.051f, EyeVision.VeilAlpha);
        var handle = args.ScreenHandle;
        var b = args.ViewportBounds;
        var rect = new UIBox2(b.Left, b.Bottom, b.Right, b.Top);
        handle.DrawRect(rect, veil, filled: true);

        // Thin inner rim so the veil reads as intentional glass, not a broken shader.
        const float inset = 3f;
        var left = b.Left + inset;
        var bottom = b.Bottom + inset;
        var right = b.Right - inset;
        var top = b.Top - inset;
        if (right <= left || top <= bottom)
            return;

        handle.DrawRect(new UIBox2(left, bottom, right, bottom + 1f), Rim, filled: true);
        handle.DrawRect(new UIBox2(left, top - 1f, right, top), Rim, filled: true);
        handle.DrawRect(new UIBox2(left, bottom, left + 1f, top), Rim, filled: true);
        handle.DrawRect(new UIBox2(right - 1f, bottom, right, top), Rim, filled: true);
    }
}
