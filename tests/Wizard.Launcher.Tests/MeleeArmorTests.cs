// layer: test | responsibility: armor class ladder and coefficient monotonicity
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Launcher.Tests;

public sealed class MeleeArmorTests
{
    [Theory]
    [InlineData(1.0f, ArmorTier.Naked)]
    [InlineData(0.95f, ArmorTier.Clothes)]
    [InlineData(0.8f, ArmorTier.Vest)]
    [InlineData(0.6f, ArmorTier.Rig)]
    [InlineData(0.4f, ArmorTier.Spacesuit)]
    [InlineData(0.2f, ArmorTier.Heavy)]
    public void Armor_maps_coefficient_to_class(float coeff, ArmorTier expected)
    {
        Assert.Equal(expected, ArmorClass.From(coeff));
    }

    [Fact]
    public void Armor_class_is_monotonic_in_coefficient()
    {
        ArmorTier? prev = null;
        for (var c = 1.0f; c >= 0.0f; c -= 0.05f)
        {
            var tier = ArmorClass.From(c);
            if (prev is { } last)
                Assert.True((int)tier >= (int)last, $"coeff {c}: {tier} vs {last}");
            prev = tier;
        }
    }

    [Fact]
    public void Armor_tag_tiebreak_hardsuit()
    {
        Assert.Equal(ArmorTier.Spacesuit, ArmorClass.From(0.6f, ["HardsuitEngineering"]));
    }
}
