// layer: test | responsibility: Private API license key + HWID + single-session rules
using Wizard.PrivateApi;

namespace Wizard.Launcher.Tests;

public class LicenseStoreTests
{
    [Fact]
    public void Claim_BindsHwid_AndRejectsOtherPc()
    {
        var path = Path.Combine(Path.GetTempPath(), "wizard-license-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new LicenseStore(path);
            store.UpsertKey("test-key-1");

            var a = store.Claim("test-key-1", "hwid-aaa");
            Assert.True(a.Success);
            Assert.False(string.IsNullOrWhiteSpace(a.Token));

            var b = store.Claim("test-key-1", "hwid-bbb");
            Assert.False(b.Success);
            Assert.Equal("hwid_mismatch", b.Error);
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Claim_SameKey_KicksPreviousSession()
    {
        var path = Path.Combine(Path.GetTempPath(), "wizard-license-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new LicenseStore(path);
            store.UpsertKey("test-key-2");

            var first = store.Claim("test-key-2", "hwid-same");
            Assert.True(first.Success);
            var firstToken = first.Token!;

            var second = store.Claim("test-key-2", "hwid-same");
            Assert.True(second.Success);
            Assert.NotEqual(firstToken, second.Token);

            Assert.Null(store.GetSession(firstToken));
            Assert.NotNull(store.GetSession(second.Token!));
            Assert.True(store.Heartbeat(second.Token!));
            Assert.False(store.Heartbeat(firstToken));
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }
}
