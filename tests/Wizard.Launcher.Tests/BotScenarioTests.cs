// layer: test | responsibility: bot scenario jitter and typo helpers
using Wizard.Launcher;
using Xunit;

namespace Wizard.Launcher.Tests;

public sealed class BotScenarioTests
{
    [Fact]
    public void WithJitter_keeps_non_negative()
    {
        for (var i = 0; i < 40; i++)
            Assert.True(BotScenario.WithJitter(100, 50) >= 0);
    }

    [Fact]
    public void MaybeTypo_can_return_same_when_chance_zero()
    {
        Assert.Equal("привет", BotScenario.MaybeTypo("привет", 0));
    }

    [Fact]
    public void DefaultIdle_has_join_step()
    {
        var s = BotScenario.DefaultIdle("idle");
        Assert.Contains(s.Steps, step => step.Op == "join");
    }

    [Fact]
    public void OrderSteps_keeps_required_join_first()
    {
        var ordered = BotScenario.OrderSteps(BotScenario.DefaultIdle("idle").Steps);
        Assert.Equal("join", ordered[0].Op);
    }
}
