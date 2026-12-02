// layer: game | responsibility: NAKI menu toggles + default F-key binds (single source of truth)
using Robust.Client.Input;
using static Robust.Client.Input.Keyboard;

namespace Wizard.Cheats.Melee;

/// <summary>All cheat panel flags. Hotkeys and UI both mutate through here.</summary>
internal static class CheatFlags
{
    public static bool MenuOpen { get; set; }

    public static bool Esp { get; set; }
    public static bool Nick { get; set; }
    public static bool Ckey { get; set; }
    public static bool Ip { get; set; }
    public static bool EspPlus { get; set; }
    public static bool FoodWater { get; set; } = true;
    public static bool Eyes { get; set; }
    /// <summary>eyes+ / ICE — full bright when eyes are on.</summary>
    public static bool Ice { get; set; }

    /// <summary>Melee aim master: auto-swing at shared capture while holding a melee weapon.</summary>
    public static bool Melee { get; set; }

    /// <summary>Анти-мыло: edge Walk у slippery StepTrigger (как Церберус).</summary>
    public static bool AntiSoap { get; set; }

    // Patches (Cerberus Patches tab)
    public static bool NoClyde { get; set; }
    public static bool NoSmoke { get; set; }
    public static bool NoOverlays { get; set; }
    public static bool NoRecoil { get; set; }

    // Eye zoom
    public static bool ZoomEnabled { get; set; }
    public static float Zoom { get; set; } = 1f;

    // Info HUD
    public static bool InfoHud { get; set; }
    public static bool InfoFps { get; set; } = true;
    public static bool InfoPing { get; set; } = true;
    public static bool InfoOnline { get; set; } = true;
    public static bool InfoCoords { get; set; } = true;
    public static bool InfoTps { get; set; } = true;

    // Misc
    public static bool AntiAfk { get; set; }

    /// <summary>
    /// Silent aim master (F11): magnetize gun shots at shared capture.
    /// Always silent — never turns the body for aim.
    /// </summary>
    public static bool SilentAim { get; set; }

    /// <summary>Legacy alias used by older configs / F11 — maps to <see cref="SilentAim"/>.</summary>
    public static bool Aim
    {
        get => SilentAim;
        set => SilentAim = value;
    }

    /// <summary>With Active + gun: shoot without holding fire key. Off = LMB still silent-magnetizes.</summary>
    public static bool AutoFire { get; set; } = true;

    /// <summary>
    /// Before a gun shot: if selected body part is not Head, switch to Head then fire.
    /// Melee still faces the body when this is on.
    /// </summary>
    public static bool FaceTarget { get; set; } = true;

    /// <summary>
    /// Firearm: when false, hold fire if another living/crit mob stands on the
    /// player→Active segment. When true, shoot into crowds.
    /// </summary>
    public static bool AllowCollateral { get; set; } = true;

    public static Key MenuKey { get; set; } = Key.F8;
    public static Key EspKey { get; set; } = Key.F1;
    public static Key NickKey { get; set; } = Key.F2;
    public static Key CkeyKey { get; set; } = Key.F3;
    public static Key IpKey { get; set; } = Key.F4;
    public static Key EspPlusKey { get; set; } = Key.F5;
    public static Key FoodWaterKey { get; set; } = Key.F6;
    public static Key EyesKey { get; set; } = Key.F7;
    public static Key IceKey { get; set; } = Key.F9;
    public static Key MeleeKey { get; set; } = Key.F10;
    public static Key AimKey { get; set; } = Key.F11;

    /// <summary>Shared target capture bind (melee + silent aim).</summary>
    public static Key TargetBind { get; set; } = Key.MouseMiddle;
    public static bool TargetBindIsWheel { get; set; }
    public static bool ListeningForTargetBind { get; set; }

    public static event Action? Changed;

    public static void Notify() => Changed?.Invoke();

    public static string FormatKey(Key key) => key switch
    {
        Key.MouseLeft => "ЛКМ",
        Key.MouseMiddle => "СКМ",
        Key.MouseRight => "ПКМ",
        _ => key.ToString(),
    };

    public static string TargetBindLabel =>
        TargetBindIsWheel ? "Колесо" : FormatKey(TargetBind);

    /// <summary>True when either aim system can use the shared capture.</summary>
    public static bool CaptureEnabled => Melee || SilentAim;
}
