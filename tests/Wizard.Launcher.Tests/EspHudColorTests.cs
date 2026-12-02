// layer: test | responsibility: medic HP gradient for ESP labels
using Wizard.Cheats.Melee.Logic;
using Xunit;

namespace Wizard.Launcher.Tests;

public sealed class EspHudColorTests
{
    [Fact]
    public void Full_hp_is_greenish()
    {
        var (r, g, b) = EspHudColor.FromHpLeft(1f);
        Assert.True(g > r);
        Assert.True(g > 0.8f);
    }

    [Fact]
    public void Empty_hp_is_reddish()
    {
        var (r, g, b) = EspHudColor.FromHpLeft(0f);
        Assert.True(r > g);
        Assert.True(r > 0.9f);
    }

    [Fact]
    public void Mid_hp_is_yellowish()
    {
        var (r, g, b) = EspHudColor.FromHpLeft(0.5f);
        Assert.InRange(r, 0.9f, 1.01f);
        Assert.InRange(g, 0.9f, 1.01f);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(2f)]
    public void Clamps_out_of_range(float raw)
    {
        var (r, g, b) = EspHudColor.FromHpLeft(raw);
        Assert.InRange(r, 0f, 1f);
        Assert.InRange(g, 0f, 1f);
        Assert.InRange(b, 0f, 1f);
    }
}
