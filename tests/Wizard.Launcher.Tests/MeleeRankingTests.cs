// layer: test | responsibility: pure-logic melee ranking and tuning checks
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Launcher.Tests;

public sealed class MeleeRankingTests
{
    [Fact]
    public void Tuning_weights_are_non_negative()
    {
        Assert.True(MeleeTuning.WHp >= 0);
        Assert.True(MeleeTuning.WThreat >= 0);
        Assert.True(MeleeTuning.WArmor >= 0);
        Assert.True(MeleeTuning.WDistance >= 0);
        Assert.True(MeleeTuning.MaxSelection > 0);
        Assert.True(MeleeTuning.RetryFailThreshold > 0);
    }

    [Fact]
    public void Same_hp_firearm_before_axe()
    {
        var fist = new TargetSnapshot(0.5f, 0, (int)ArmorTier.Naked, false, false, 1f);
        var axe = new TargetSnapshot(0.5f, 3, (int)ArmorTier.Naked, false, false, 1f);
        var gun = new TargetSnapshot(0.5f, 5, (int)ArmorTier.Naked, true, false, 1f);
        var order = Ranker.Order(new[] { (1, fist), (2, axe), (3, gun) });
        Assert.Equal(3, order[0].Id);
    }

    [Fact]
    public void Standing_always_before_downed()
    {
        var standingFull = new TargetSnapshot(1f, 0, (int)ArmorTier.Heavy, false, false, 1f, Downed: false);
        var downed = new TargetSnapshot(0f, 0, (int)ArmorTier.Naked, false, false, 1f, Downed: true);
        var order = Ranker.Order(new[] { (1, downed), (2, standingFull) });
        Assert.Equal(2, order[0].Id);
        Assert.Equal(1, order[1].Id);
    }

    [Fact]
    public void Low_hp_before_tank_before_downed()
    {
        // 10% left → 50%+gun → full armor tank → crit body last
        var tenHp = new TargetSnapshot(0.10f, 0, (int)ArmorTier.Naked, false, false, 1f);
        var fiftyGun = new TargetSnapshot(0.50f, 5, (int)ArmorTier.Naked, true, false, 1f);
        var tank = new TargetSnapshot(1.0f, 0, (int)ArmorTier.Heavy, false, false, 1f);
        var crit = new TargetSnapshot(0f, 0, (int)ArmorTier.Naked, false, false, 1f, Downed: true);

        var order = Ranker.Order(new[]
        {
            (1, tank),
            (2, crit),
            (3, fiftyGun),
            (4, tenHp),
        });

        Assert.Equal(4, order[0].Id); // 10 hp
        Assert.Equal(3, order[1].Id); // gun mid
        Assert.Equal(1, order[2].Id); // tank
        Assert.Equal(2, order[3].Id); // crit last
    }

    [Fact]
    public void Ranking_scenarios_match_owner_rules()
    {
        var weak = new TargetSnapshot(0.2f, 0, (int)ArmorTier.Naked, false, false, 1f); // low HP left
        var armoredUnarmed = new TargetSnapshot(0.8f, 0, (int)ArmorTier.Heavy, false, false, 1f);
        var knife = new TargetSnapshot(0.7f, 2, (int)ArmorTier.Naked, false, false, 1f);
        var axe = new TargetSnapshot(0.7f, 3, (int)ArmorTier.Naked, false, false, 1f);
        var oneHit = new TargetSnapshot(0.05f, 0, (int)ArmorTier.Naked, false, true, 1f);
        var gun = new TargetSnapshot(0.9f, 5, (int)ArmorTier.Vest, true, false, 2f);

        var order = Ranker.Order(new[]
        {
            (10, armoredUnarmed),
            (11, knife),
            (12, axe),
            (13, weak),
            (14, oneHit),
            (15, gun),
        });

        // One-hit (5% left) first; gun before full tanks; armored last among standing.
        Assert.Equal(14, order[0].Id);
        Assert.True(Array.FindIndex(order.ToArray(), x => x.Id == 15) <
                    Array.FindIndex(order.ToArray(), x => x.Id == 10));
    }

    [Fact]
    public void WeaponClass_axe_beats_knife_beats_fists()
    {
        Assert.True(WeaponClass.Rank(20, true, false, ["Axe"]) >
                    WeaponClass.Rank(10, false, false, ["Knife"]));
        Assert.True(WeaponClass.Rank(10, false, false, ["Knife"]) >
                    WeaponClass.Rank(0, false, false, null));
    }
}
