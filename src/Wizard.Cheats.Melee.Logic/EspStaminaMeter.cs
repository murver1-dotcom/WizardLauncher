// layer: game | responsibility: Framer ESP+ stamina strip math (5 pairs × 10 divisions)
namespace Wizard.Cheats.Melee.Logic;

/// <summary>
/// Pure geometry + fill for the ESP+ stamina strip above Chrono HP.
/// Spec: 5×8 pairs + 4×2 gaps = 48 px; each bolt 5×10 zigzag; right bolt +3 px.
/// </summary>
public static class EspStaminaMeter
{
    public const int PairCount = 5;
    public const int BoltsPerPair = 2;
    public const int BoltCount = PairCount * BoltsPerPair;
    public const int DivisionsPerBolt = 10;
    public const int TotalDivisions = BoltCount * DivisionsPerBolt;

    /// <summary>Logical source strip width (mask space). Drawn scaled to fit Chrono HP.</summary>
    public const float StripWidthPx = 48f;
    public const float BoltHeightPx = 10f;
    public const float HpBarHeightPx = 3f;

    /// <summary>Gap between HP top and stamina bottom (screen px).</summary>
    public const float GapAboveHpPx = 1.5f;

    /// <summary>Same pad Chrono uses: HP runs from 8 .. widthOfMob-8.</summary>
    public const float ChronoHpPadPx = 8f;

    /// <summary>Stamina row width as a fraction of the green HP bar (not including side icons).</summary>
    public const float HpWidthFraction = 0.9f;

    /// <summary>
    /// Uniform scale for the 48×10 source so the drawn strip is
    /// <c>hpWidthPx * HpWidthFraction</c> wide (and height scales with it).
    /// </summary>
    public static float DisplayScaleForHpWidth(float hpWidthPx)
    {
        if (hpWidthPx <= 0f || StripWidthPx <= 0f)
            return 0f;
        return hpWidthPx * HpWidthFraction / StripWidthPx;
    }

    public static float ChronoHpWidthPx(float widthOfMobPx) =>
        Math.Max(1f, widthOfMobPx - 2f * ChronoHpPadPx);

    /// <summary>Pixel width of one lightning silhouette.</summary>
    public const float BoltWidthPx = 5f;

    /// <summary>Pair bounding box width (5 + 3 shift overlap).</summary>
    public const float PairWidthPx = 8f;

    /// <summary>Right bolt identical copy shifted exactly 3 px (2 px overlap).</summary>
    public const float RightBoltShiftPx = 3f;

    /// <summary>Gap between consecutive pairs. 5×8 + 4×2 = 48.</summary>
    public const float BetweenPairGapPx = 2f;

    /// <summary>
    /// Exact 5×10 lightning mask (top→bottom). bit0 = leftmost column.
    /// <c>...XX / ..XX. / ..XX. / .XX.. / XXXXX / ..XX. / ..XX. / .XX.. / .X... / X....</c>
    /// </summary>
    public static readonly byte[] BoltMask =
    [
        0b11000, // ...XX
        0b01100, // ..XX.
        0b01100, // ..XX.
        0b00110, // .XX..
        0b11111, // XXXXX
        0b01100, // ..XX.
        0b01100, // ..XX.
        0b00110, // .XX..
        0b00010, // .X...
        0b00001, // X....
    ];

    public const int MaskWidth = 5;

    /// <summary>Remaining stamina fraction → lit 1% divisions (0..100).</summary>
    public static int LitDivisions(float remainingRatio)
    {
        var t = Math.Clamp(remainingRatio, 0f, 1f);
        return (int)MathF.Round(t * TotalDivisions);
    }

    /// <summary>
    /// How many of the 10 rows in bolt <paramref name="boltIndex"/> (0=left … 9=right)
    /// are lit, counting from the bottom.
    /// </summary>
    public static int LitRowsFromBottom(int litDivisions, int boltIndex)
    {
        if ((uint)boltIndex >= BoltCount)
            return 0;
        var clamped = Math.Clamp(litDivisions, 0, TotalDivisions);
        var start = boltIndex * DivisionsPerBolt;
        return Math.Clamp(clamped - start, 0, DivisionsPerBolt);
    }

    /// <summary>True if mask row <paramref name="rowFromTop"/> (0=top) column <paramref name="x"/> is solid.</summary>
    public static bool MaskSolid(int rowFromTop, int x)
    {
        if ((uint)rowFromTop >= DivisionsPerBolt || (uint)x >= MaskWidth)
            return false;
        return (BoltMask[rowFromTop] & (1 << x)) != 0;
    }

    /// <summary>Left edge of pair <paramref name="pairIndex"/> within the 48 px strip.</summary>
    public static float PairLeftPx(int pairIndex) =>
        pairIndex * (PairWidthPx + BetweenPairGapPx);

    public static float PairSpanPx() => PairWidthPx;

    public static float RightBoltOffsetPx() => RightBoltShiftPx;

    /// <summary>
    /// Local Y of stamina strip bottom in the same pixel space as Chrono HP
    /// (HP occupies 0..3 px above the bar position origin).
    /// </summary>
    public static float StripBottomPx() => HpBarHeightPx + GapAboveHpPx;

    public static float StripTopPx() => StripBottomPx() + BoltHeightPx;
}
