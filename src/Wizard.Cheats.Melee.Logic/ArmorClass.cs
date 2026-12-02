// layer: game | responsibility: map armor coefficients and tags to a discrete armor class
namespace Wizard.Cheats.Melee.Logic;

public enum ArmorTier
{
    Naked = 0,
    Clothes = 1,
    Vest = 2,
    Rig = 3,
    Spacesuit = 4,
    Heavy = 5,
}

public static class ArmorClass
{
    public static ArmorTier From(float coefficient, IEnumerable<string>? prototypeTags = null)
    {
        var tier = coefficient >= 0.999f ? ArmorTier.Naked
            : coefficient > 0.9f ? ArmorTier.Clothes
            : coefficient > 0.75f ? ArmorTier.Vest
            : coefficient > 0.55f ? ArmorTier.Rig
            : coefficient > 0.35f ? ArmorTier.Spacesuit
            : ArmorTier.Heavy;

        if (prototypeTags is null)
            return tier;

        foreach (var tag in prototypeTags)
        {
            if (tag.Contains("VestWeb", StringComparison.OrdinalIgnoreCase) && tier is ArmorTier.Clothes or ArmorTier.Vest)
                return ArmorTier.Vest;
            if (tag.Contains("Hardsuit", StringComparison.OrdinalIgnoreCase) && tier is ArmorTier.Rig or ArmorTier.Spacesuit)
                return ArmorTier.Spacesuit;
            if ((tag.Contains("ArmorRiot", StringComparison.OrdinalIgnoreCase) ||
                 tag.Contains("ArmorBulletproof", StringComparison.OrdinalIgnoreCase)) &&
                tier is ArmorTier.Spacesuit or ArmorTier.Heavy)
                return ArmorTier.Heavy;
        }

        return tier;
    }

    public static float Weight(ArmorTier tier) => (int)tier;
}
