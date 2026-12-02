// layer: game | responsibility: medic-style HP tint (green → yellow → red) for ESP overlays
namespace Wizard.Cheats.Melee.Logic;

/// <summary>
/// Pure color math for ESP HP display — no Robust dependency so unit tests stay light.
/// </summary>
public static class EspHudColor
{
    /// <summary>
    /// Interpolate green → yellow → red by remaining HP fraction (1 = full, 0 = empty).
    /// Returns sRGB components in 0..1.
    /// </summary>
    public static (float R, float G, float B) FromHpLeft(float hpLeft)
    {
        var t = Math.Clamp(hpLeft, 0f, 1f);
        // Two segments: red←yellow (0..0.5), yellow←green (0.5..1).
        if (t >= 0.5f)
        {
            var u = (t - 0.5f) * 2f; // 0 at mid, 1 at full
            return (1f - u, 1f, 0.2f + 0.2f * u);
        }

        var v = t * 2f; // 0 at empty, 1 at mid
        return (1f, v, 0.2f);
    }

    public static string HexRgb(float hpLeft)
    {
        var (r, g, b) = FromHpLeft(hpLeft);
        return $"#{ToByte(r):X2}{ToByte(g):X2}{ToByte(b):X2}";
    }

    private static int ToByte(float c) => Math.Clamp((int)MathF.Round(c * 255f), 0, 255);
}
