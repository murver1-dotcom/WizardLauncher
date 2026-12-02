// layer: game | responsibility: map held-item tags and gun presence to a threat rank
namespace Wizard.Cheats.Melee.Logic;

public static class WeaponClass
{
    public static int Rank(float damageTotal, bool canWideSwing, bool isFirearm, IEnumerable<string>? tags)
    {
        if (isFirearm)
            return BaseFromTags(damageTotal, canWideSwing, tags) + 2;

        return BaseFromTags(damageTotal, canWideSwing, tags);
    }

    private static int BaseFromTags(float damageTotal, bool canWideSwing, IEnumerable<string>? tags)
    {
        if (tags is not null)
        {
            foreach (var tag in tags)
            {
                if (ContainsAny(tag, "Axe", "Sledge", "Sabre"))
                    return 3;
                if (ContainsAny(tag, "Knife", "Toolbox"))
                    return 2;
            }
        }

        if (damageTotal <= 0.01f)
            return 0;
        if (canWideSwing || damageTotal >= 15f)
            return 3;
        if (damageTotal >= 8f)
            return 2;
        return 1;
    }

    private static bool ContainsAny(string tag, params string[] needles)
    {
        foreach (var n in needles)
        {
            if (tag.Contains(n, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
