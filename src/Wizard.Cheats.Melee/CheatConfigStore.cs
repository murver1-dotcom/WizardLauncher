// layer: game | responsibility: persist NAKI toggles and target binds beside the cheat DLL
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Robust.Client.Input;
using static Robust.Client.Input.Keyboard;

namespace Wizard.Cheats.Melee;

internal static class CheatConfigStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string? _path;
    private static bool _dirty;

    public static void Initialize()
    {
        try
        {
            var dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(dir))
                return;
            _path = Path.Combine(dir, "Wizard.Cheats.Melee.user.json");
            if (!File.Exists(_path))
                return;

            var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(_path), Json);
            if (dto is null)
                return;
            Apply(dto);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("config-load", ex);
        }
    }

    public static void MarkDirty() => _dirty = true;

    public static void SaveIfDirty()
    {
        if (!_dirty || string.IsNullOrEmpty(_path))
            return;
        _dirty = false;
        try
        {
            var dto = Capture();
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dto, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("config-save", ex);
            _dirty = true;
        }
    }

    public static void SaveBindMelee()
    {
        MarkDirty();
        SaveIfDirty();
    }

    public static void SaveBindAim() => SaveBindMelee();

    public static void SaveMasters()
    {
        MarkDirty();
        SaveIfDirty();
    }

    private static void Apply(Dto dto)
    {
        if (dto.MeleeTargetBind is { } mk)
            CheatFlags.TargetBind = (Key)mk;
        CheatFlags.TargetBindIsWheel = dto.MeleeTargetBindIsWheel;
        if (dto.MeleeMaster is { } mm)
            CheatFlags.Melee = mm;
        // Prefer SilentAim; fall back to legacy AimMaster / SilentAim fields.
        if (dto.SilentAim is { } sa)
            CheatFlags.SilentAim = sa;
        else if (dto.AimMaster is { } am)
            CheatFlags.SilentAim = am;
        if (dto.AllowCollateral is { } ac)
            CheatFlags.AllowCollateral = ac;
        if (dto.AutoFire is { } af)
            CheatFlags.AutoFire = af;
        if (dto.FaceTarget is { } ft)
            CheatFlags.FaceTarget = ft;
        if (dto.AntiSoap is { } soap)
            CheatFlags.AntiSoap = soap;
        if (dto.NoClyde is { } noClyde) CheatFlags.NoClyde = noClyde;
        if (dto.NoSmoke is { } noSmoke) CheatFlags.NoSmoke = noSmoke;
        if (dto.NoOverlays is { } noOverlays) CheatFlags.NoOverlays = noOverlays;
        if (dto.NoRecoil is { } noRecoil) CheatFlags.NoRecoil = noRecoil;
        if (dto.ZoomEnabled is { } zoomOn) CheatFlags.ZoomEnabled = zoomOn;
        if (dto.Zoom is { } z) CheatFlags.Zoom = z;
        if (dto.InfoHud is { } infoHud) CheatFlags.InfoHud = infoHud;
        if (dto.AntiAfk is { } antiAfk) CheatFlags.AntiAfk = antiAfk;
        if (dto.Friends is { } friends)
        {
            PlayerListStore.Friends.Clear();
            foreach (var f in friends)
                PlayerListStore.Friends.Add(f);
        }
        if (dto.Priority is { } priority)
        {
            PlayerListStore.Priority.Clear();
            foreach (var p in priority)
                PlayerListStore.Priority.Add(p);
        }
    }

    private static Dto Capture() => new(
        (int)CheatFlags.TargetBind,
        CheatFlags.TargetBindIsWheel,
        CheatFlags.Melee,
        CheatFlags.SilentAim,
        CheatFlags.AllowCollateral,
        CheatFlags.AutoFire,
        CheatFlags.FaceTarget,
        CheatFlags.AntiSoap,
        CheatFlags.NoClyde,
        CheatFlags.NoSmoke,
        CheatFlags.NoOverlays,
        CheatFlags.NoRecoil,
        CheatFlags.ZoomEnabled,
        CheatFlags.Zoom,
        CheatFlags.InfoHud,
        CheatFlags.AntiAfk,
        PlayerListStore.Friends.ToList(),
        PlayerListStore.Priority.ToList());

    private sealed record Dto(
        int? MeleeTargetBind,
        bool MeleeTargetBindIsWheel,
        bool? MeleeMaster,
        bool? SilentAim,
        bool? AllowCollateral,
        bool? AutoFire,
        bool? FaceTarget,
        bool? AntiSoap = null,
        bool? NoClyde = null,
        bool? NoSmoke = null,
        bool? NoOverlays = null,
        bool? NoRecoil = null,
        bool? ZoomEnabled = null,
        float? Zoom = null,
        bool? InfoHud = null,
        bool? AntiAfk = null,
        List<string>? Friends = null,
        List<string>? Priority = null,
        // Legacy fields still deserialized when present:
        int? AimTargetBind = null,
        bool AimTargetBindIsWheel = false,
        bool? AimMaster = null,
        bool? AimAssist = null);
}
