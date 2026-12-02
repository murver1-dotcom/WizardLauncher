// layer: test | responsibility: HP-left display + hits-to-crit math
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Launcher.Tests;

public class HitToCritTests
{
    [Fact]
    public void Full_health_is_100_percent_left()
    {
        Assert.Equal(1f, HitToCrit.HpLeft(0f, 100f));
    }

    [Fact]
    public void At_crit_is_0_percent_left()
    {
        Assert.Equal(0f, HitToCrit.HpLeft(100f, 100f));
    }

    [Fact]
    public void Quarter_damage_is_75_percent_left()
    {
        Assert.Equal(0.75f, HitToCrit.HpLeft(25f, 100f));
    }

    [Fact]
    public void Hit_percent_of_crit_pool()
    {
        Assert.Equal(10f, HitToCrit.HitPercent(10f, 100f));
    }

    [Fact]
    public void Hits_remaining_ceil()
    {
        Assert.Equal(3, HitToCrit.HitsRemaining(25f, 10f));
        Assert.Equal(0, HitToCrit.HitsRemaining(0f, 10f));
        Assert.Null(HitToCrit.HitsRemaining(20f, 0f));
    }

    [Fact]
    public void Fresh_target_full_hp_with_20_damage_needs_5_hits()
    {
        // 100 crit pool, 0 damage taken, 20 estimated per hit → 5 hits.
        var remain = HitToCrit.DamageRemaining(totalDamage: 0f, critThreshold: 100f);
        Assert.Equal(5, HitToCrit.HitsRemaining(remain, lastHitDamage: 20f));
    }

    [Fact]
    public void Armor_halves_effective_then_ceil()
    {
        // 80 remaining, raw 30 × 0.5 armor = 15 → ceil(80/15)=6
        var effective = 30f * 0.5f;
        Assert.Equal(6, HitToCrit.HitsRemaining(80f, effective));
    }

    [Fact]
    public void Crit_body_blunt_300_needs_5_hits_of_20_to_gib_400()
    {
        // MobDamageable gib at Blunt 400; already 300 blunt → 100 left → 5×20.
        var remain = HitToCrit.DamageRemaining(totalDamage: 300f, critThreshold: 400f);
        Assert.Equal(5, HitToCrit.HitsRemaining(remain, lastHitDamage: 20f));
    }

    [Fact]
    public void Hits_from_bar_percent_not_absolute_hp()
    {
        // Full bar, each hit removes 9.6% → ceil(100/9.6)=11
        Assert.Equal(11, HitToCrit.HitsRemainingFromPercent(1f, 9.6f));
        // Half bar left, 12%/hit → ceil(50/12)=5
        Assert.Equal(5, HitToCrit.HitsRemainingFromPercent(0.5f, 12f));
    }
}
