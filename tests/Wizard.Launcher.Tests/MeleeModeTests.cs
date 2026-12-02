// layer: test | responsibility: ModeState selection, pause, and crit-advance behaviour
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Launcher.Tests;

public sealed class MeleeModeTests
{
    [Fact]
    public void ModeState_pauses_out_of_range()
    {
        var state = new ModeState<int>();
        Assert.True(state.Toggle(7));
        state.NotifyOutOfRange(7, 0);
        Assert.True(state.HasActive);
        state.NotifyOutOfRange(7, MeleeTuning.OutOfRangeDropMs - 1);
        Assert.True(state.HasActive);
        state.NotifyOutOfRange(7, MeleeTuning.OutOfRangeDropMs);
        Assert.False(state.Armed);
    }

    [Fact]
    public void ModeState_resumes_on_cooldown_elapsed()
    {
        var state = new ModeState<int>();
        state.Toggle(3);
        state.OnAttackResult(3, success: false, nowMs: 0);
        state.OnAttackResult(3, success: false, nowMs: 1);
        state.OnAttackResult(3, success: false, nowMs: 2);
        Assert.True(state.IsPaused(3, 2));
        Assert.False(state.CanAttempt(3, 2, cadenceReady: true, inRange: true));
        Assert.True(state.CanAttempt(3, 2 + MeleeTuning.RetryPauseMs, cadenceReady: true, inRange: true));
    }

    [Fact]
    public void ModeState_stops_on_crit()
    {
        var state = new ModeState<int>();
        state.Toggle(1);
        state.NotifyCritOrDead(1);
        Assert.False(state.Armed);
    }

    [Fact]
    public void ModeState_stops_on_dead()
    {
        var state = new ModeState<int>();
        state.Toggle(2);
        state.Toggle(9);
        state.NotifyCritOrDead(2);
        Assert.True(state.Armed);
        Assert.Equal(9, state.Active);
        state.NotifyCritOrDead(9);
        Assert.False(state.Armed);
    }

    [Fact]
    public void ModeState_ignores_crit_target()
    {
        var state = new ModeState<int>();
        state.Toggle(4);
        state.NotifyCritOrDead(4);
        Assert.False(state.CanAttempt(4, 0, true, true));
    }

    [Fact]
    public void ModeState_advances_immediately_on_crit()
    {
        var state = new ModeState<int>();
        state.Toggle(1);
        state.Toggle(2);
        Assert.Equal(1, state.Active);
        state.NotifyCritOrDead(1);
        Assert.Equal(2, state.Active);
    }

    [Fact]
    public void Selection_toggles_member()
    {
        var state = new ModeState<int>();
        Assert.True(state.Toggle(5));
        Assert.False(state.Toggle(5));
        Assert.False(state.Armed);
    }

    [Fact]
    public void Selection_promotes_on_remove()
    {
        var state = new ModeState<int>();
        state.Toggle(1);
        state.Toggle(2);
        state.Toggle(3);
        state.Toggle(1);
        Assert.Equal(2, state.Active);
    }

    [Fact]
    public void Selection_caps_at_eight()
    {
        var state = new ModeState<int>();
        for (var i = 0; i < MeleeTuning.MaxSelection; i++)
            Assert.True(state.Toggle(i));
        Assert.False(state.Toggle(99));
        Assert.Equal(MeleeTuning.MaxSelection, state.Selection.Count);
    }

    [Fact]
    public void PreferInRange_promotes_peer_when_active_is_out()
    {
        var state = new ModeState<int>();
        state.Toggle(1);
        state.Toggle(2);
        Assert.Equal(1, state.Active);
        Assert.True(state.PreferInRange(id => id == 2));
        Assert.Equal(2, state.Active);
    }

    [Fact]
    public void PreferInRange_keeps_active_when_already_in()
    {
        var state = new ModeState<int>();
        state.Toggle(1);
        state.Toggle(2);
        Assert.False(state.PreferInRange(id => id == 1 || id == 2));
        Assert.Equal(1, state.Active);
    }

    [Fact]
    public void Finish_mark_keeps_crit_target()
    {
        var state = new ModeState<int>();
        Assert.True(state.Toggle(7, markFinish: true));
        Assert.True(state.IsFinishMarked(7));
        state.NotifyCritOrDead(7);
        Assert.True(state.HasActive);
        Assert.Equal(7, state.Active);
    }

    [Fact]
    public void PreferStanding_switches_off_finish_marked_when_living_peer_exists()
    {
        var state = new ModeState<int>();
        state.Toggle(1, markFinish: true); // crit finish mark first
        state.Toggle(2); // living
        Assert.Equal(1, state.Active);
        Assert.True(state.PreferStanding(id => id == 2, _ => true));
        Assert.Equal(2, state.Active);
        Assert.True(state.IsFinishMarked(1)); // mark kept for later gib
    }

    [Fact]
    public void PreferStanding_switches_off_unmarked_downed()
    {
        var state = new ModeState<int>();
        state.Toggle(1); // downed, no finish mark
        state.Toggle(2);
        Assert.Equal(1, state.Active);
        Assert.True(state.PreferStanding(id => id == 2, _ => true));
        Assert.Equal(2, state.Active);
    }

    [Fact]
    public void PreferStanding_keeps_finish_marked_when_alone()
    {
        var state = new ModeState<int>();
        state.Toggle(7, markFinish: true);
        Assert.False(state.PreferStanding(_ => false, _ => true));
        Assert.Equal(7, state.Active);
    }

    [Fact]
    public void PreferCloserLowerHp_picks_near_low_hp()
    {
        var state = new ModeState<int>();
        state.Toggle(1); // far, full hp
        state.Toggle(2); // near, low hp
        Assert.Equal(1, state.Active);
        Assert.True(state.PreferCloserLowerHp(
            id => id == 1 ? 10f : 2f,
            id => id == 1 ? 1f : 0.2f));
        Assert.Equal(2, state.Active);
    }

    [Fact]
    public void PreferInRange_prefers_standing_over_downed()
    {
        var state = new ModeState<int>();
        state.Toggle(1); // active, out of range
        state.Toggle(2, markFinish: true); // crit in range
        state.Toggle(3); // living in range
        Assert.Equal(1, state.Active);
        Assert.True(state.PreferInRange(id => id is 2 or 3, id => id == 3));
        Assert.Equal(3, state.Active);
    }

    [Fact]
    public void Capturing_crit_while_living_selected_does_not_steal_active()
    {
        var state = new ModeState<int>();
        state.Toggle(10); // living
        Assert.Equal(10, state.Active);
        state.Toggle(20, markFinish: true); // crit added later
        Assert.Equal(10, state.Active);
        Assert.True(state.PreferStanding(id => id == 10, _ => true) is false
                    || state.Active.Equals(10));
        Assert.Equal(10, state.Active);
    }

    [Fact]
    public void SetOrder_snaps_active_to_best_ranked()
    {
        var state = new ModeState<int>();
        state.Toggle(1);
        state.Toggle(2);
        Assert.Equal(1, state.Active);
        state.SetOrder(new[] { 2, 1 });
        Assert.Equal(2, state.Active);
    }

    [Fact]
    public void SetOrder_does_not_pin_finish_mark_over_living()
    {
        var state = new ModeState<int>();
        state.Toggle(1, markFinish: true);
        state.Toggle(2);
        Assert.Equal(1, state.Active);
        // Ranker-style order: living first, downed second.
        state.SetOrder(new[] { 2, 1 });
        Assert.Equal(2, state.Active);
        Assert.True(state.IsFinishMarked(1));
    }
}
