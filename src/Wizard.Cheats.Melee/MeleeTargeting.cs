// layer: game | responsibility: Shitmed targeting via reflection (no hard _Shitmed compile dep on Vanilla)
using System.Reflection;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Wizard.Cheats.Melee.Logic;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

internal static class MeleeTargeting
{
    private static Type? _targetingComp;
    private static Type? _changeEvent;
    private static PropertyInfo? _targetProp;
    private static bool _resolved;

    public static void SetPart(EntityUid player, MimBodyCycle cycle) =>
        SetBodyPart(player, CycleToPartName(cycle), MimBodyCycleUtil.Label(cycle));

    public static void EnsureHead(EntityUid player)
    {
        if (!ForkCaps.ShitmedTarget)
            return;
        try
        {
            SetBodyPart(player, "Head", "Head");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("targeting-head", ex);
        }
    }

    private static string CycleToPartName(MimBodyCycle cycle) => cycle switch
    {
        MimBodyCycle.Hands => "LeftHand",
        MimBodyCycle.Legs => "LeftLeg",
        MimBodyCycle.Head => "Head",
        MimBodyCycle.Arms => "LeftArm",
        _ => "LeftHand",
    };

    private static void SetBodyPart(EntityUid player, string partName, string logLabel)
    {
        if (!ForkCaps.ShitmedTarget)
            return;
        EnsureTypes();
        if (_targetingComp is null || _targetProp is null)
            return;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!ent.TryGetComponent(player, _targetingComp, out var box) || box is null)
            return;

        var current = _targetProp.GetValue(box)?.ToString();
        if (string.Equals(current, partName, StringComparison.OrdinalIgnoreCase))
            return;

        // Enum field on TargetingComponent.Target
        var enumType = _targetProp.PropertyType;
        if (!enumType.IsEnum)
            return;
        object? partVal = null;
        foreach (var name in Enum.GetNames(enumType))
        {
            if (string.Equals(name, partName, StringComparison.OrdinalIgnoreCase))
            {
                partVal = Enum.Parse(enumType, name);
                break;
            }
        }

        if (partVal is null)
            return;

        _targetProp.SetValue(box, partVal);

        // Best-effort network message when TargetChangeEvent exists.
        if (_changeEvent is not null)
        {
            try
            {
                var net = IoCManager.Resolve<IEntityNetworkManager>();
                var netEntity = ent.GetNetEntity(player);
                var ctor = _changeEvent.GetConstructors().FirstOrDefault(c => c.GetParameters().Length >= 2);
                if (ctor is not null)
                {
                    var args = ctor.GetParameters();
                    var a0 = args[0].ParameterType.IsInstanceOfType(netEntity)
                        ? (object)netEntity
                        : Convert.ChangeType(netEntity, args[0].ParameterType);
                    var ev = ctor.Invoke([a0, partVal]);
                    var send = net.GetType().GetMethod("SendSystemNetworkMessage", [ev.GetType()])
                               ?? net.GetType().GetMethods().FirstOrDefault(m =>
                                   m.Name == "SendSystemNetworkMessage" && m.GetParameters().Length == 1);
                    send?.Invoke(net, [ev]);
                }
            }
            catch (Exception ex)
            {
                MeleeHost.ReportOnce("targeting-net", ex);
            }
        }

        MeleeHost.Log($"melee: target {logLabel}");
    }

    private static void EnsureTypes()
    {
        if (_resolved)
            return;
        _resolved = true;
        _targetingComp = LiveSeam.Type("Content.Shared._Shitmed.Targeting.TargetingComponent");
        _changeEvent = LiveSeam.Type("Content.Shared._Shitmed.Targeting.Events.TargetChangeEvent");
        _targetProp = _targetingComp?.GetProperty("Target", BindingFlags.Instance | BindingFlags.Public);
    }
}
