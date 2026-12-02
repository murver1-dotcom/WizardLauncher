// layer: test | responsibility: cheat catalog scan, hashes and sidecar settings
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class CheatCatalogTests : IDisposable
{
    private readonly string _dir;
    private readonly string _folder;
    private readonly string _settings;

    public CheatCatalogTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-cheats-" + Guid.NewGuid().ToString("N"));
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
    public void Scan_MissingFolder_ReturnsEmptyAndCreatesIt()
    {
        var catalog = NewCatalog();

        var entries = catalog.Scan();

        Assert.Empty(entries);
        Assert.True(Directory.Exists(_folder));
    }

    [Fact]
    public void Scan_ReturnsOnlyDlls_WithIdSizeAndHash()
    {
        CopyDll("Alpha.dll");
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "x");
        File.WriteAllBytes(Path.Combine(_folder, "empty.dll"), []);

        var entries = NewCatalog().Scan();

        var entry = Assert.Single(entries);
        Assert.Equal("alpha", entry.Id);
        Assert.Equal("Alpha.dll", entry.FileName);
        Assert.True(entry.Size > 0);
        Assert.Equal(64, entry.Sha256.Length);
    }

    [Fact]
    public void Scan_SortsByName()
    {
        CopyDll("b.dll");
        CopyDll("a.dll");

        var entries = NewCatalog().Scan();

        Assert.Equal(["a.dll", "b.dll"], entries.Select(e => e.FileName));
    }

    [Fact]
    public void Scan_WritesSidecarOnce_AndReusesTheStoredId()
    {
        var path = CopyDll();
        var catalog = NewCatalog();

        var first = Assert.Single(catalog.Scan());
        var sidecar = path + ".cheat.json";
        Assert.True(File.Exists(sidecar));

        File.WriteAllText(sidecar, "{\"id\":\"custom-id\",\"name\":\"Custom\"}");
        var second = Assert.Single(catalog.Scan());

        Assert.Equal("custom-id", second.Id);
        Assert.Equal("Custom", second.Name);
    }

    [Fact]
    public void Scan_CorruptSidecar_FallsBackToSynthesis()
    {
        var path = CopyDll();
        File.WriteAllText(path + ".cheat.json", "{ not json");
        File.SetLastWriteTimeUtc(path + ".cheat.json", DateTime.UtcNow.AddMinutes(5));

        var entry = Assert.Single(NewCatalog().Scan());

        Assert.Equal("sample", entry.Id);
        Assert.Equal("sample", entry.Name);
    }

    // Пин и мастер-флаг — два писателя: без общей критической секции поздняя запись
    // затирает раннюю (в реальном UI это «пин пропал» при ответе 200).
    [Fact]
    public async Task Concurrent_pin_and_master_toggle_do_not_lose_updates()
    {
        CopyDll("alpha.dll");
        var catalog = NewCatalog();
        catalog.Save(new CheatSettings(null, [], true, new Dictionary<string, string>()));

        for (var round = 0; round < 20; round++)
        {
            var pin = Task.Run(() => catalog.Update(s => catalog.Pin(s, "alpha")));
            var master = Task.Run(() => catalog.Update(s => s with { Master = false }));
            await Task.WhenAll(pin, master);

            var loaded = catalog.Load();
            Assert.True(loaded.Pins!.ContainsKey("alpha"), $"round {round}: пин потерян");
            Assert.False(loaded.Master, $"round {round}: мастер-флаг потерян");
        }
    }

    [Fact]
    public void Settings_RoundTrip()    {
        var catalog = NewCatalog();
        catalog.Save(new CheatSettings("alpha", ["alpha", "beta"]));

        var loaded = NewCatalog().Load();

        Assert.Equal("alpha", loaded.Selected);
        Assert.Equal(["alpha", "beta"], loaded.Enabled);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var loaded = NewCatalog().Load();

        Assert.Null(loaded.Selected);
        Assert.Empty(loaded.Enabled);
    }

    [Fact]
    public void Prune_DropsVanished_KeepsTheRest()
    {
        CopyDll("kept.dll");
        var catalog = NewCatalog();
        var scan = catalog.Scan();

        var pruned = catalog.Prune(new CheatSettings("gone", ["gone", "kept"]), scan);

        Assert.Equal(["kept"], pruned.Enabled);
        Assert.Null(pruned.Selected);
    }

    // Пин исчезнувшего файла не должен пережить его самого.
    [Fact]
    public void Prune_drops_pins_of_vanished_ids()
    {
        CopyDll("kept.dll");
        var catalog = NewCatalog();
        var settings = new CheatSettings(null, [],
            Pins: new Dictionary<string, string> { ["gone"] = "aa", ["kept"] = "bb" });

        var pruned = catalog.Prune(settings, catalog.Scan());

        Assert.True(pruned.Pins!.ContainsKey("kept"));
        Assert.False(pruned.Pins.ContainsKey("gone"));
    }

    [Fact]
    public void Scan_ReportsSignedAndContract()
    {
        CopyDll();
        var defining = Assert.Single(NewCatalog().Scan());
        // Wizard.PluginApi сам интерфейс объявляет, но не реализует — контракта быть не должно.
        Assert.False(defining.HasContract);

        var hello = Path.Combine(AppContext.BaseDirectory, "HelloPlugin.dll");
        Assert.True(File.Exists(hello), "нет собранного HelloPlugin.dll: " + hello);
        File.Copy(hello, Path.Combine(_folder, "hello.dll"), overwrite: true);

        var implementing = NewCatalog().Scan().Single(e => e.FileName == "hello.dll");
        Assert.True(implementing.HasContract);
        Assert.False(implementing.Signed);
    }

    [Fact]
    public void Scan_LockedFile_IsSkippedNotThrown()
    {
        var path = CopyDll();
        CopyDll("other.dll");

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var entries = NewCatalog().Scan();
            Assert.Equal(["other.dll"], entries.Select(e => e.FileName));
        }
    }

    // Папка с хвостовым разделителем не должна обнулять резолв.
    [Fact]
    public void Resolve_works_with_trailing_separator_folder()
    {
        CopyDll("alpha.dll");
        var catalog = new CheatCatalog(_folder + Path.DirectorySeparatorChar, _settings);

        Assert.NotNull(catalog.Resolve("alpha"));
    }

    // id приходят от пользователя: сравнение и пины нечувствительны к регистру, как и проверка корня.
    [Fact]
    public void Ids_match_case_insensitively()
    {
        CopyDll("alpha.dll");
        var catalog = NewCatalog();

        Assert.NotNull(catalog.Find("Alpha"));
        Assert.NotNull(catalog.Resolve("ALPHA"));

        var pinned = catalog.Pin(catalog.Load(), "ALPHA");
        Assert.True(pinned.Pins!.ContainsKey("alpha"));
        Assert.True(pinned.Pins.ContainsKey("ALPHA"));
    }

    // Slug склеивает разные имена в один id: первый по имени оставляет id, дубль получает суффикс.
    [Fact]
    public void Scan_duplicate_ids_get_a_suffix_and_a_log_line()
    {
        CopyDll("a b.dll");
        CopyDll("a-b.dll");
        var log = new List<string>();
        var catalog = NewCatalog();
        catalog.Log = log.Add;

        var entries = catalog.Scan();

        Assert.Equal(["a b.dll", "a-b.dll"], entries.Select(e => e.FileName));
        Assert.Equal(["a-b", "a-b-2"], entries.Select(e => e.Id));
        Assert.Contains(log, l => l.Contains("a-b.dll") && l.Contains("a-b-2"));
    }

    // Запись на чтении идёт из нескольких контекстов: параллельные Load/Save не бросают.
    [Fact]
    public void Concurrent_saves_and_loads_do_not_throw()
    {
        CopyDll("alpha.dll");
        var catalog = NewCatalog();
        var errors = new List<Exception>();

        Parallel.For(0, 24, i =>
        {
            try
            {
                if (i % 2 == 0)
                    new CheatCatalog(_folder, _settings).Load();
                else
                    catalog.Save(catalog.Load() with { Selected = "alpha" });
            }
            catch (Exception ex)
            {
                lock (errors)
                    errors.Add(ex);
            }
        });

        Assert.Empty(errors);
    }
}
