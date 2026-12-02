// layer: test | responsibility: CheatPipe JSON command/snapshot contract
using System.Text.Json;
using Wizard.Launcher;
using Xunit;

namespace Wizard.Launcher.Tests;

public sealed class CheatPipeProtocolTests
{
    [Fact]
    public void Serialize_command_is_single_json_line()
    {
        var text = CheatPipe.Serialize(new CheatPipe.Command("get"));
        Assert.EndsWith("\n", text);
        using var doc = JsonDocument.Parse(text.TrimEnd());
        Assert.Equal("get", doc.RootElement.GetProperty("op").GetString());
    }

    [Fact]
    public void Snapshot_roundtrips_camel_case()
    {
        var snap = new CheatPipe.Snapshot(
            MeleeArmed: true,
            EspEnabled: true,
            EspDetails: false,
            EyeLayer: 2,
            FaceTarget: true,
            EspRange: 96f,
            AimAssist: true,
            SilentAim: true,
            AutoSlipWalk: false);
        var json = JsonSerializer.Serialize(snap, JsonOpts.Api);
        var back = JsonSerializer.Deserialize<CheatPipe.Snapshot>(json, JsonOpts.Api);
        Assert.NotNull(back);
        Assert.True(back!.MeleeArmed);
        Assert.Equal(2, back.EyeLayer);
        Assert.Equal(96f, back.EspRange);
        Assert.True(back.FaceTarget);
        Assert.True(back.AimAssist);
        Assert.True(back.SilentAim);
        Assert.False(back.AutoSlipWalk);
    }

    [Fact]
    public void ShortName_includes_profile_and_pid()
    {
        var id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var name = CheatPipe.ShortName(id, 4242);
        Assert.Contains("aaaaaaaa", name, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("4242", name);
        Assert.StartsWith("WizardCheat-", name);
    }

    [Fact]
    public void Serialize_say_command_includes_text()
    {
        var text = CheatPipe.Serialize(new CheatPipe.Command("say", Text: "привет"));
        using var doc = JsonDocument.Parse(text.TrimEnd());
        Assert.Equal("say", doc.RootElement.GetProperty("op").GetString());
        Assert.Equal("привет", doc.RootElement.GetProperty("text").GetString());
    }
}
