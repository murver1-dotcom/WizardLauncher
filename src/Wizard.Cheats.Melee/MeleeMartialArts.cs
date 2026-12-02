// layer: game | responsibility: Goob martial combos via LiveSeam — same types on Corvax/Reserve/Mini/GoobLRP
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Timing;
using Wizard.Cheats.Melee.Logic;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Client combo driver. Real knowledge component is
/// <c>Content.Goobstation.Common.MartialArts.MartialArtsKnowledgeComponent</c>
/// (not the fictional MartialArtsComponent). Present on Corvax, Reserve, Mini, GoobLRP.
/// </summary>
internal static class MeleeMartialArts
{
    private const string Knowledge =
        "Content.Goobstation.Common.MartialArts.MartialArtsKnowledgeComponent";
    private const string Combo =
        "Content.Goobstation.Shared.MartialArts.Components.CanPerformComboComponent";
    private const string GrantKnowledge =
        "Content.Goobstation.Shared.MartialArts.Components.GrantMartialArtKnowledgeComponent";
    private const string GrantMime =
        "Content.Goobstation.Shared._CorvaxGoob.MartialArts.Components.GrantMimejutsuComponent";

    private static readonly ComboPlan Plan = new();
    private static EntityUid? _planTarget;
    private static string? _planStyle;
    private static long _nextStandMs;

    public static bool TryTick(EntityUid player, EntityUid target, WeaponSnapshot weapon, out bool succeeded)
    {
        succeeded = false;
        if (!ForkCaps.GoobMartial)
            return false;

        var ent = IoCManager.Resolve<IEntityManager>();
        if (!HasKnowledge(ent, player, out var knowledge))
            return false;

        // Prone / knockdown → stand up (Capoeira KickUp + generic recovery).
        if (NeedsSelfRecovery(player))
        {
            succeeded = TryForceStand(player);
            return true;
        }

        if (knowledge is not null && LiveSeam.GetProp(knowledge, "Blocked", false))
            return false;

        var style = ResolveStyle(ent, player, knowledge);
        EnsurePlan(ent, player, target, style, weapon);

        if (Plan.Current is not { } intent)
            return false;

        succeeded = ExecuteIntent(player, target, weapon, intent);
        if (succeeded)
            Plan.Advance();
        return true;
    }

    public static bool NeedsSelfRecovery(EntityUid player)
    {
        if (!ForkCaps.GoobMartial)
            return false;
        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            if (!HasKnowledge(ent, player, out _))
                return false;
            if (ent.HasComponent<KnockedDownComponent>(player))
                return true;
            if (ent.TryGetComponent(player, out StandingStateComponent? stand) && !stand.Standing)
                return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static void Abort()
    {
        Plan.Restart();
        _planTarget = null;
        _planStyle = null;
    }

    private static bool HasKnowledge(IEntityManager ent, EntityUid player, out object? knowledge)
    {
        if (LiveSeam.TryGetComponent(ent, player, Knowledge, out knowledge) && knowledge is not null)
            return true;
        knowledge = null;
        // Grant comps may exist before knowledge replicates — still treat as martial-capable.
        return LiveSeam.HasComponent(ent, player, GrantKnowledge)
               || LiveSeam.HasComponent(ent, player, GrantMime);
    }

    private static string ResolveStyle(IEntityManager ent, EntityUid player, object? knowledge)
    {
        var form = knowledge is null ? "" : LiveSeam.GetProp(knowledge, "MartialArtsForm")?.ToString() ?? "";
        if (LiveSeam.HasComponent(ent, player, GrantMime)
            || form.Contains("Mime", StringComparison.OrdinalIgnoreCase))
            return "Mimejutsu";
        if (form.Contains("Carp", StringComparison.OrdinalIgnoreCase))
            return "SleepingCarp";
        if (form.Contains("Capoeira", StringComparison.OrdinalIgnoreCase))
            return "Capoeira";
        if (form.Contains("CQC", StringComparison.OrdinalIgnoreCase)
            || form.Contains("CloseQuarter", StringComparison.OrdinalIgnoreCase))
            return "CQC";
        if (form.Contains("Judo", StringComparison.OrdinalIgnoreCase))
            return "Judo";
        if (form.Contains("Twilight", StringComparison.OrdinalIgnoreCase))
            return "CQC"; // Mini extra style — reuse CQC pressure/restrain cadence
        if (form.Contains("Boxing", StringComparison.OrdinalIgnoreCase)
            || form.Contains("HosBox", StringComparison.OrdinalIgnoreCase))
            return "CQC";
        return string.IsNullOrWhiteSpace(form) ? "CQC" : form;
    }

    private static void EnsurePlan(
        IEntityManager ent,
        EntityUid player,
        EntityUid target,
        string style,
        WeaponSnapshot weapon)
    {
        var targetChanged = _planTarget is not { } prev || !prev.Equals(target);
        var styleChanged = !string.Equals(_planStyle, style, StringComparison.Ordinal);
        if (targetChanged || styleChanged || Plan.Complete)
        {
            _planTarget = target;
            _planStyle = style;
            Plan.Set(PickSteps(ent, player, target, style, weapon));
        }

        // Resync from networked LastAttacks when present.
        if (LiveSeam.TryGetComponent(ent, player, Combo, out var combo) && combo is not null)
        {
            var last = ReadLastAttacks(combo);
            if (last.Count > 0)
                Plan.SyncFromLastAttacks(last);
        }
    }

    private static IReadOnlyList<MeleeIntent> PickSteps(
        IEntityManager ent,
        EntityUid player,
        EntityUid target,
        string style,
        WeaponSnapshot weapon)
    {
        var targetDown = MeleeWorld.ReadMobState(target) is Content.Shared.Mobs.MobState.Critical
                         or Content.Shared.Mobs.MobState.Dead
                         || (ent.TryGetComponent(target, out StandingStateComponent? stand) && !stand.Standing);

        return style switch
        {
            "SleepingCarp" => targetDown ? ComboPlan.CarpGnashing() : ComboPlan.CarpWaves(),
            "Capoeira" => targetDown ? ComboPlan.CapoeiraCircleKick() : ComboPlan.CapoeiraSpinKick(),
            "Mimejutsu" => ComboPlan.MimeSilentExecution(),
            "Judo" => ComboPlan.DefaultStanding(),
            _ => CqcPlan.Steps(CqcPlan.Pick(
                hasWeapon: !weapon.IsFirearmHeld && weapon.Proto is not (null or "" or "hands"),
                stamCrit: false,
                hardCrit: targetDown)),
        };
    }

    private static List<MeleeIntent> ReadLastAttacks(object combo)
    {
        var list = new List<MeleeIntent>();
        try
        {
            var raw = LiveSeam.GetProp(combo, "LastAttacks");
            if (raw is not System.Collections.IEnumerable en)
                return list;
            foreach (var item in en)
            {
                var name = item?.ToString() ?? "";
                if (name.Contains("Grab", StringComparison.OrdinalIgnoreCase))
                    list.Add(MeleeIntent.Grab);
                else if (name.Contains("Disarm", StringComparison.OrdinalIgnoreCase))
                    list.Add(MeleeIntent.Disarm);
                else if (name.Contains("Hug", StringComparison.OrdinalIgnoreCase))
                    list.Add(MeleeIntent.Hug);
                else if (name.Contains("HarmLight", StringComparison.OrdinalIgnoreCase))
                    list.Add(MeleeIntent.HarmLight);
                else if (name.Contains("Harm", StringComparison.OrdinalIgnoreCase))
                    list.Add(MeleeIntent.Harm);
            }
        }
        catch
        {
            // ignore
        }

        return list;
    }

    private static bool ExecuteIntent(EntityUid player, EntityUid target, WeaponSnapshot weapon, MeleeIntent intent)
    {
        return intent switch
        {
            MeleeIntent.Disarm => MeleeAttack.TryDisarmAttack(player, weapon, target),
            MeleeIntent.Grab => MeleeAttack.TryGrabAttack(player, target),
            MeleeIntent.Hug => MeleeAttack.TryLightAttack(player, weapon, target),
            MeleeIntent.HarmLight => MeleeAttack.TryLightAttack(player, weapon, target),
            _ => MeleeAttack.TryLightAttack(player, weapon, target),
        };
    }

    private static bool TryForceStand(EntityUid player)
    {
        var now = Environment.TickCount64;
        if (now < _nextStandMs)
            return false;

        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted)
            return false;

        _nextStandMs = now + 250;
        try
        {
            var ent = IoCManager.Resolve<IEntityManager>();
            ent.RaisePredictiveEvent(new ForceStandUpEvent());
            return true;
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("martial-stand", ex);
            return false;
        }
    }
}
