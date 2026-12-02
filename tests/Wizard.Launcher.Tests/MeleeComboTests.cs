// layer: test | responsibility: martial combo plan and style-vs-weapon rules
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Launcher.Tests;

public sealed class MeleeComboTests
{
    [Fact]
    public void Martial_intent_maps_buttons()
    {
        Assert.Equal(MeleeIntent.Harm, Map(lmb: true, rmb: false, ctrl: false));
        Assert.Equal(MeleeIntent.Disarm, Map(lmb: false, rmb: true, ctrl: false));
        Assert.Equal(MeleeIntent.Grab, Map(lmb: false, rmb: true, ctrl: true));
    }

    [Fact]
    public void Style_outranks_kitchen_knife()
    {
        Assert.True(ComboPlan.StyleOutranksHeldWeapon(weaponRank: 2, styleKnown: true));
    }

    [Fact]
    public void Style_does_not_outrank_axe()
    {
        Assert.False(ComboPlan.StyleOutranksHeldWeapon(weaponRank: 3, styleKnown: true));
    }

    [Fact]
    public void Blocked_style_falls_back_to_weapon()
    {
        Assert.False(ComboPlan.StyleOutranksHeldWeapon(weaponRank: 1, styleKnown: false));
    }

    [Fact]
    public void Plan_restarts_on_divergence()
    {
        var plan = new ComboPlan();
        plan.Set(ComboPlan.DefaultStanding());
        plan.Advance();
        plan.SyncFromLastAttacks([MeleeIntent.Disarm]);
        Assert.Equal(0, plan.Index);
    }

    [Fact]
    public void Carp_phase_plans_match_goob_combos()
    {
        Assert.Equal(ComboPlan.CarpWaves(), [MeleeIntent.Harm, MeleeIntent.Disarm]);
        Assert.Equal(ComboPlan.CarpKneeHaul(), [MeleeIntent.Harm, MeleeIntent.Grab]);
        Assert.Equal(ComboPlan.CarpGnashing(), [MeleeIntent.Harm, MeleeIntent.Harm]);
        Assert.Equal(ComboPlan.CarpStanding(), ComboPlan.CarpWaves());
        Assert.Equal(ComboPlan.CarpProne(), ComboPlan.CarpGnashing());
    }

    [Fact]
    public void Capoeira_phase_plans_match_goob_combos()
    {
        Assert.Equal(ComboPlan.CapoeiraSpinKick(),
            [MeleeIntent.Grab, MeleeIntent.Harm, MeleeIntent.Disarm, MeleeIntent.Harm]);
        Assert.Equal(ComboPlan.CapoeiraCircleKick(),
            [MeleeIntent.Disarm, MeleeIntent.Disarm, MeleeIntent.Harm]);
        Assert.Equal(ComboPlan.CapoeiraKickUp(),
            [MeleeIntent.Disarm, MeleeIntent.Disarm]);
    }

    [Fact]
    public void Mime_silent_execution_is_harm_grab_harm_disarm()
    {
        Assert.Equal(ComboPlan.MimeSilentExecution(),
            [MeleeIntent.Harm, MeleeIntent.Grab, MeleeIntent.Harm, MeleeIntent.Disarm]);
    }

    [Fact]
    public void Mim_body_cycle_hands_legs_head_arms()
    {
        Assert.Equal(MimBodyCycle.Legs, MimBodyCycleUtil.Next(MimBodyCycle.Hands));
        Assert.Equal(MimBodyCycle.Head, MimBodyCycleUtil.Next(MimBodyCycle.Legs));
        Assert.Equal(MimBodyCycle.Arms, MimBodyCycleUtil.Next(MimBodyCycle.Head));
        Assert.Equal(MimBodyCycle.Hands, MimBodyCycleUtil.Next(MimBodyCycle.Arms));
    }

    [Fact]
    public void Cqc_plans_match_goob_yml()
    {
        Assert.Equal(ComboPlan.CqcPressure(), [MeleeIntent.Disarm, MeleeIntent.Grab]);
        Assert.Equal(ComboPlan.CqcRestrain(), [MeleeIntent.Grab, MeleeIntent.Grab]);
        Assert.Equal(ComboPlan.CqcKick(), [MeleeIntent.Harm, MeleeIntent.Harm]);
    }

    [Theory]
    [InlineData(true, false, false, CqcPhase.Pressure)]
    [InlineData(false, false, false, CqcPhase.Restrain)]
    [InlineData(false, true, false, CqcPhase.Kick)]
    [InlineData(false, false, true, CqcPhase.Kick)]
    [InlineData(false, true, true, CqcPhase.Kick)]
    [InlineData(true, true, false, CqcPhase.Pressure)]
    public void Cqc_phase_script(bool weapon, bool stamCrit, bool hardCrit, CqcPhase expected)
    {
        Assert.Equal(expected, CqcPlan.Pick(weapon, stamCrit, hardCrit));
    }

    private static MeleeIntent Map(bool lmb, bool rmb, bool ctrl)
    {
        if (rmb && ctrl)
            return MeleeIntent.Grab;
        if (rmb)
            return MeleeIntent.Disarm;
        return MeleeIntent.Harm;
    }
}
