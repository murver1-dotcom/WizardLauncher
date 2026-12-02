// layer: test | responsibility: per-profile patcher schema, cheat pins and settings migration

using System.Security.Cryptography;
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class PatcherSchemaTests : IDisposable
{
    private readonly string _dir;
    private readonly string _folder;
    private readonly string _settings;

    public PatcherSchemaTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-schema-" + Guid.NewGuid().ToString("N"));
        _folder = Path.Combine(_dir, "cheats");
        _settings = Path.Combine(_dir, "patcher.json");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private string CopyDll(string name = "sample.dll")
    {
        Directory.CreateDirectory(_folder);
        var target = Path.Combine(_folder, name);
        File.Copy(typeof(Wizard.PluginApi.IWizardPlugin).Assembly.Location, target, overwrite: true);
        return target;
    }

    private CheatCatalog NewCatalog() => new(_folder, _settings);

    [Fact]
    public void Patcher_defaults_true()
    {
        Assert.True(new Profile().Patcher);
    }

    // РЎС‚Р°СЂС‹Р№ РїСЂРѕС„РёР»СЊ РЅРµ Р·РЅР°РµС‚ РїРѕР»СЏ patcher: РѕРЅРѕ РѕР±СЏР·Р°РЅРѕ С‡РёС‚Р°С‚СЊСЃСЏ РІРєР»СЋС‡С‘РЅРЅС‹Рј, Р° РЅРµ РіР»СѓС€РёС‚СЊ Р·Р°РїСѓСЃРє.
    [Fact]
    public void Old_store_without_patcher_loads_enabled()
    {
        const string json = """
        {
          "profiles": [
            { "id": "11111111-1111-1111-1111-111111111111", "type": "guest", "username": "Ada" }
          ],
          "hubs": []
        }
        """;

        var model = JsonSerializer.Deserialize<StoreModel>(json, JsonOpts.Api);

        var profile = Assert.Single(model!.Profiles);
        Assert.True(profile.Patcher);
        Assert.Null(profile.Cheats);
    }

    [Fact]
    public void Cheats_round_trip()
    {
        var store = new ProfileStore(_dir);
        var profile = store.Add("guest", "Ada");
        store.SetCheats(profile.Id, ["alpha", "beta"]);

        var reopened = new ProfileStore(_dir);
        var loaded = reopened.Find(profile.Id);

        Assert.Equal(["alpha", "beta"], loaded!.Cheats!);
        Assert.True(loaded.Patcher);
    }

    [Fact]
    public void Settings_v1_pins_current_hashes_on_read()
    {
        var dll = CopyDll("alpha.dll");
        var expected = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(dll)));
        File.WriteAllText(_settings, """{ "selected": "alpha", "enabled": ["alpha"] }""");

        var settings = NewCatalog().Load();

        Assert.Equal(expected, settings.Pins!["alpha"]);
        Assert.Equal(["alpha"], settings.Enabled);
    }

    [Fact]
    public void Prune_drops_pins_of_vanished_files()
    {
        CopyDll("alpha.dll");
        CopyDll("beta.dll");
        var catalog = NewCatalog();
        var settings = catalog.Pin(catalog.Load(), "alpha");
        settings = catalog.Pin(settings, "beta");
        File.Delete(Path.Combine(_folder, "beta.dll"));

        var pruned = catalog.Prune(settings, catalog.Scan());

        Assert.True(pruned.Pins!.ContainsKey("alpha"));
        Assert.False(pruned.Pins.ContainsKey("beta"));
    }

    // Файл, занятый игрой или антивирусом, скан пропускает — пин при этом теряться не должен.
    [Fact]
    public void Prune_keeps_pin_of_a_temporarily_locked_file()
    {
        var dll = CopyDll("alpha.dll");
        var catalog = NewCatalog();
        var pinned = catalog.Pin(catalog.Load(), "alpha");

        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var pruned = catalog.Prune(pinned, catalog.Scan());

            Assert.True(pruned.Pins!.ContainsKey("alpha"));
        }
    }

    // Папка читов на корне диска не должна давать двойной разделитель.
    [Fact]
    public void Resolve_works_for_a_trailing_separator_folder()
    {
        CopyDll("alpha.dll");
        var catalog = new CheatCatalog(_folder + Path.DirectorySeparatorChar, _settings);

        Assert.NotNull(catalog.Resolve("alpha"));
    }

    [Fact]
    public void Pin_round_trip()
    {
        CopyDll("alpha.dll");
        var catalog = NewCatalog();
        var pinned = catalog.Pin(catalog.Load(), "alpha");
        catalog.Save(pinned);

        var loaded = NewCatalog().Load();

        Assert.Equal(pinned.Pins!["alpha"], loaded.Pins!["alpha"]);
        Assert.Equal(64, loaded.Pins!["alpha"].Length);
    }

    // v1 переписывается в v2 — миграция остаётся.
    [Fact]
    public void Settings_v1_is_rewritten_as_v2()
    {
        CopyDll("alpha.dll");
        File.WriteAllText(_settings, """{ "selected": "alpha", "enabled": ["alpha"] }""");

        NewCatalog().Load();

        using var doc = JsonDocument.Parse(File.ReadAllText(_settings));
        Assert.Equal(2, doc.RootElement.GetProperty("version").GetInt32());
    }

    // Битый файл — не повод перепиновать всё: ничего не доверяем и файл не перезаписываем.
    [Fact]
    public void Corrupt_settings_does_not_trust_a_swapped_file()
    {
        var dll = CopyDll("alpha.dll");
        var catalog = NewCatalog();
        catalog.Save(catalog.Pin(catalog.Load(), "alpha"));
        File.AppendAllText(dll, "tampered");

        const string corrupt = "{ not json";
        File.WriteAllText(_settings, corrupt);

        var settings = NewCatalog().Load();

        Assert.False(settings.Pins!.ContainsKey("alpha"));
        Assert.Equal(corrupt, File.ReadAllText(_settings));
    }

    // Пустая карта пинов у v2 — реальное состояние, а не повод перепиновать.
    [Fact]
    public void Empty_pin_map_stays_empty()
    {
        CopyDll("alpha.dll");
        const string json = """{ "version": 2, "master": true, "enabled": ["alpha"], "pins": {} }""";
        File.WriteAllText(_settings, json);

        var settings = NewCatalog().Load();

        Assert.Empty(settings.Pins!);
        Assert.Equal(json, File.ReadAllText(_settings));
    }

    // Разовый перенос глобального enabled в профили — и только раз: очищенное не возвращается.
    [Fact]
    public void Global_enabled_is_migrated_once_and_not_re_added_after_clearing()
    {
        CopyDll("alpha.dll");
        File.WriteAllText(_settings, """{ "version": 2, "enabled": ["alpha"], "pins": {} }""");

        var first = new ProfileStore(_dir);
        var ada = first.Add("guest", "Ada");
        var muted = first.Add("guest", "Muted");
        first.SetPatcher(muted.Id, false);

        var migrated = new ProfileStore(_dir);
        Assert.Equal(["alpha"], migrated.Find(ada.Id)!.Cheats!);
        Assert.Null(migrated.Find(muted.Id)!.Cheats);

        migrated.SetCheats(ada.Id, []);
        var again = new ProfileStore(_dir);
        Assert.Null(again.Find(ada.Id)!.Cheats);
    }
}
