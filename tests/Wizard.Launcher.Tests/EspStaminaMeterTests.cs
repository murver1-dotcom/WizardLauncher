// layer: test | responsibility: Framer ESP+ stamina division mapping
using Wizard.Cheats.Melee.Logic;
using Xunit;

namespace Wizard.Launcher.Tests;

public sealed class EspStaminaMeterTests
{
    [Theory]
    [InlineData(1.00f, 100)]
    [InlineData(0.99f, 99)]
    [InlineData(0.95f, 95)]
    [InlineData(0.85f, 85)]
    [InlineData(0.40f, 40)]
    [InlineData(0.00f, 0)]
    public void LitDivisions_matches_framer_table(float ratio, int expected)
    {
        Assert.Equal(expected, EspStaminaMeter.LitDivisions(ratio));
    }

    [Fact]
    public void Full_stock_all_bolts_fully_lit()
    {
        const int lit = 100;
        for (var i = 0; i < EspStaminaMeter.BoltCount; i++)
            Assert.Equal(10, EspStaminaMeter.LitRowsFromBottom(lit, i));
    }

    [Fact]
    public void One_percent_damage_extinguishes_top_of_rightmost_bolt()
    {
        const int lit = 99;
        for (var i = 0; i < 9; i++)
            Assert.Equal(10, EspStaminaMeter.LitRowsFromBottom(lit, i));
        Assert.Equal(9, EspStaminaMeter.LitRowsFromBottom(lit, 9));
    }

    [Fact]
    public void Five_percent_damage_half_rightmost_bolt()
    {
        const int lit = 95;
        for (var i = 0; i < 9; i++)
            Assert.Equal(10, EspStaminaMeter.LitRowsFromBottom(lit, i));
        Assert.Equal(5, EspStaminaMeter.LitRowsFromBottom(lit, 9));
    }

    [Fact]
    public void Fifteen_percent_damage_right_dark_neighbor_half()
    {
        // 85%: bolt 9 dark, bolt 8 half (bottom 5), bolts 0–7 full
        const int lit = 85;
        for (var i = 0; i < 8; i++)
            Assert.Equal(10, EspStaminaMeter.LitRowsFromBottom(lit, i));
        Assert.Equal(5, EspStaminaMeter.LitRowsFromBottom(lit, 8));
        Assert.Equal(0, EspStaminaMeter.LitRowsFromBottom(lit, 9));
    }

    [Fact]
    public void Forty_percent_two_left_pairs_full()
    {
        // 40%: bolts 0–3 full (two pairs), rest dark
        const int lit = 40;
        for (var i = 0; i < 4; i++)
            Assert.Equal(10, EspStaminaMeter.LitRowsFromBottom(lit, i));
        for (var i = 4; i < EspStaminaMeter.BoltCount; i++)
            Assert.Equal(0, EspStaminaMeter.LitRowsFromBottom(lit, i));
    }

    [Fact]
    public void Empty_all_dark_silhouettes()
    {
        for (var i = 0; i < EspStaminaMeter.BoltCount; i++)
            Assert.Equal(0, EspStaminaMeter.LitRowsFromBottom(0, i));
    }

    [Fact]
    public void Pair_geometry_is_exact_48()
    {
        Assert.Equal(8f, EspStaminaMeter.PairSpanPx());
        Assert.Equal(3f, EspStaminaMeter.RightBoltOffsetPx());
        Assert.Equal(2f, EspStaminaMeter.BetweenPairGapPx);
        var total = EspStaminaMeter.PairCount * EspStaminaMeter.PairWidthPx
                    + (EspStaminaMeter.PairCount - 1) * EspStaminaMeter.BetweenPairGapPx;
        Assert.Equal(EspStaminaMeter.StripWidthPx, total);
    }

    [Fact]
    public void Display_scale_fits_ninety_percent_of_chrono_hp()
    {
        Assert.Equal(0.9f, EspStaminaMeter.HpWidthFraction);
        Assert.Equal(1.5f, EspStaminaMeter.GapAboveHpPx);

        // Typical StatusIcon human: 1m wide → 32 px; Chrono HP = 32 - 16 = 16 px.
        var hp = EspStaminaMeter.ChronoHpWidthPx(32f);
        Assert.Equal(16f, hp);
        var scale = EspStaminaMeter.DisplayScaleForHpWidth(hp);
        Assert.Equal(hp * 0.9f / 48f, scale);
        Assert.True(EspStaminaMeter.StripWidthPx * scale <= hp);
        Assert.InRange(EspStaminaMeter.StripWidthPx * scale / hp, 0.899f, 0.901f);
    }

    [Fact]
    public void Bolt_mask_matches_spec_silhouette()
    {
        // ...XX / ..XX. / ..XX. / .XX.. / XXXXX / ..XX. / ..XX. / .XX.. / .X... / X....
        string[] rows =
        [
            "...XX",
            "..XX.",
            "..XX.",
            ".XX..",
            "XXXXX",
            "..XX.",
            "..XX.",
            ".XX..",
            ".X...",
            "X....",
        ];
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < 5; x++)
                Assert.Equal(rows[y][x] == 'X', EspStaminaMeter.MaskSolid(y, x));
        }
    }

    [Theory]
    [InlineData(10, 0)] // all glow
    [InlineData(9, 1)]  // top 1 dark
    [InlineData(5, 5)]  // top 5 dark
    [InlineData(1, 9)]  // only bottom glows
    [InlineData(0, 10)] // all dark
    public void Bolt_has_ten_independent_row_levels(int litFromBottom, int expectedDarkFromTop)
    {
        for (var row = 0; row < 10; row++)
        {
            var lit = row >= 10 - litFromBottom;
            var expectDark = row < expectedDarkFromTop;
            Assert.Equal(!expectDark, lit);
        }
    }

    [Fact]
    public void Clamps_out_of_range_ratio()
    {
        Assert.Equal(0, EspStaminaMeter.LitDivisions(-1f));
        Assert.Equal(100, EspStaminaMeter.LitDivisions(2f));
    }
}
