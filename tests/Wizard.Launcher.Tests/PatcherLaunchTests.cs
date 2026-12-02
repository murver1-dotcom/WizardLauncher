// layer: test | responsibility: the launch env takes cheats from the profile and only the master mutes

using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class PatcherLaunchTests : IDisposable
{
    private readonly string _dir;
    private readonly string _folder;
    private readonly CheatCatalog _catalog;

    public PatcherLaunchTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-launch-" + Guid.NewGuid().ToString("N"));
        _folder = Path.Combine(_dir, "cheats");
        Directory.CreateDirectory(_folder);
        _catalog = new CheatCatalog(_folder, Path.Combine(_dir, "patcher.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Place(string id)
    {
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "HelloPlugin.dll"),
            Path.Combine(_folder, id + ".dll"),
            overwrite: true);
    }

    private static Profile NewProfile(params string[] cheats) => new()
    {
        Id = Guid.NewGuid(),
        Type = ProfileTypes.Guest,
        Username = "Cheat",
        Hwid = Hwid.Generate(),
        Cheats = cheats
    };

    private LaunchPlan Build(Profile profile) =>
        LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" }, "ss14://alpha.example",
            DateTimeOffset.UtcNow, _catalog);

    [Fact]
    public void LaunchPlan_passes_third_party_gate()
    {
        Assert.Equal("0", Build(NewProfile()).Environment["WIZARD_ALLOW_THIRD_PARTY"]);

        var profile = NewProfile("alpha");
        profile.AllowThirdParty = true;
        Assert.Equal("1", Build(profile).Environment["WIZARD_ALLOW_THIRD_PARTY"]);
    }

    [Fact]
    public void LaunchPlan_uses_profile_cheats()
    {
        Place("alpha");
        Place("beta");

        var plan = Build(NewProfile("beta"));

        Assert.Equal("beta", plan.Environment["WIZARD_CHEATS"]);
    }

    // Несколько DLL в профиле уезжают в env через ';' — Melee + Cypher вместе.
    [Fact]
    public void LaunchPlan_joins_multiple_cheats_with_semicolon()
    {
        Place("alpha");
        Place("beta");

        var plan = Build(NewProfile("alpha", "beta"));

        Assert.Equal("alpha;beta", plan.Environment["WIZARD_CHEATS"]);
    }

    [Fact]
    public void LaunchPlan_master_off_empties_env()
    {
        Place("alpha");
        _catalog.Save(_catalog.Load() with { Master = false });

        var plan = Build(NewProfile("alpha"));

        Assert.Equal("", plan.Environment["WIZARD_CHEATS"]);
    }

    [Fact]
    public void LaunchPlan_without_patcher_sends_empty_list()
    {
        Place("alpha");
        var profile = NewProfile("alpha");
        profile.Patcher = false;

        var plan = Build(profile);

        Assert.Equal("", plan.Environment["WIZARD_CHEATS"]);
    }

    [Fact]
    public void LaunchPlan_drops_vanished_cheat()
    {
        Place("alpha");

        var plan = Build(NewProfile("alpha", "ghost"));

        Assert.Equal("alpha", plan.Environment["WIZARD_CHEATS"]);
        Assert.Contains("ghost:нет файла", plan.Environment["WIZARD_CHEATS_DROPPED"]);
    }

    // Файл есть, но эталона нет — всё равно едет: пин больше не гейт.
    [Fact]
    public void LaunchPlan_keeps_unpinned_cheat()
    {
        Place("alpha");
        _catalog.Save(new CheatSettings(null, [], Pins: new Dictionary<string, string>()));

        var plan = Build(NewProfile("alpha"));

        Assert.Equal("alpha", plan.Environment["WIZARD_CHEATS"]);
        Assert.Equal("", plan.Environment["WIZARD_CHEATS_DROPPED"]);
    }

    // Подменённый файл едет тоже: загрузчик берёт то, что лежит в папке.
    [Fact]
    public void LaunchPlan_keeps_mismatched_cheat()
    {
        Place("alpha");
        var path = Path.Combine(_folder, "alpha.dll");
        _catalog.Save(_catalog.Pin(_catalog.Load(), "alpha"));
        File.AppendAllText(path, "tampered");

        var plan = Build(NewProfile("alpha"));

        Assert.Equal("alpha", plan.Environment["WIZARD_CHEATS"]);
        Assert.Equal("", plan.Environment["WIZARD_CHEATS_DROPPED"]);
    }

    [Fact]
    public void LaunchPlan_keeps_no_proxy_on_local_loopback()
    {
        var profile = NewProfile();
        profile.Proxy = new ProxySettings { Type = "socks5", Host = "10.0.0.1", Port = 1080, Enabled = true };

        var plan = Build(profile);

        Assert.Equal("127.0.0.1,localhost", plan.Environment["NO_PROXY"]);
        Assert.StartsWith("socks5://", plan.Environment["ALL_PROXY"]);
    }

}
