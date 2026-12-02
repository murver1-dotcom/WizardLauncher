// layer: test | responsibility: window patch marker round-trip, off state and atomic write

using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class PatchStatusTests
{
    [Fact]
    public void Marker_round_trips_the_off_state()
    {
        var windowId = Guid.NewGuid();
        try
        {
            PatchStatus.Write(windowId, "off", 0, "skipped");

            var marker = PatchStatus.Read(windowId);

            Assert.NotNull(marker);
            Assert.Equal("off", marker!.Hooks);
            Assert.Equal("skipped", marker.Integrity);
            Assert.Equal(0, marker.Cheats);
            Assert.False(File.Exists(PatchStatus.Path(windowId) + ".tmp"));
        }
        finally
        {
            File.Delete(PatchStatus.Path(windowId));
        }
    }

    [Fact]
    public void Old_profile_without_allow_third_party_defaults_false()
        => Assert.False(JsonSerializer.Deserialize<Profile>("{}", JsonOpts.Api)!.AllowThirdParty);

    [Fact]
    public void Marker_distinguishes_queued_from_loaded()
    {
        var windowId = Guid.NewGuid();
        try
        {
            PatchStatus.Write(windowId, "4/4", 0, "changed", 0, "InitMod error", queued: 2);

            var marker = PatchStatus.Read(windowId);

            Assert.NotNull(marker);
            Assert.Equal(2, marker!.Queued);
            Assert.Equal(0, marker.Cheats);
        }
        finally
        {
            File.Delete(PatchStatus.Path(windowId));
        }
    }

    [Fact]
    public void Marker_keeps_skipped_cheats_and_reason()
    {
        var windowId = Guid.NewGuid();
        try
        {
            PatchStatus.Write(windowId, 4, 4, 1, "changed", 2, "пропущено 2: нет файла (1), unpinned (1)");

            var marker = PatchStatus.Read(windowId);

            Assert.NotNull(marker);
            Assert.Equal("4/4", marker!.Hooks);
            Assert.Equal("changed", marker.Integrity);
            Assert.Equal(2, marker.Skipped);
            Assert.Equal("пропущено 2: нет файла (1), unpinned (1)", marker.Reason);
        }
        finally
        {
            File.Delete(PatchStatus.Path(windowId));
        }
    }
}
