// layer: test | responsibility: cheat loader id resolution and injection
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class CheatLoaderTests : IDisposable
{
    private readonly string _dir;
    private readonly List<string> _log = [];
    private readonly CheatCatalog _catalog;

    public CheatLoaderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-cheatload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _catalog = new CheatCatalog(_dir, Path.Combine(_dir, "patcher.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        // Загруженная сборка держит файл открытым до конца процесса — папка может остаться.
        catch (UnauthorizedAccessException) { }
    }

    private static string HelloDll => Path.Combine(AppContext.BaseDirectory, "HelloPlugin.dll");
    private static string ForeignDll => Path.Combine(AppContext.BaseDirectory, "ForeignInitCheat.dll");
    private static string NoEntryDll => Path.Combine(AppContext.BaseDirectory, "NoEntryCheat.dll");

    private string Place(string source, string name)
    {
        var target = Path.Combine(_dir, name);
        File.Copy(source, target, overwrite: true);
        return target;
    }

    // Тестовые DLL называются hello/alpha/… — не Wizard.*, поэтому явно открываем гейт.
    private CheatLoadResult Load(params string[] names) =>
        CheatLoader.Load(_catalog, names, Guid.Empty, "tester", typeof(CheatLoader).Assembly,
            _log.Add, null, allowThirdParty: true);

    [Fact]
    public void Load_GoodPlugin_LoadsAndLogs()
    {
        Place(HelloDll, "hello.dll");

        var result = Load("hello");

        Assert.Empty(result.Mounts);
        Assert.Equal(1, result.Loaded);
        Assert.Equal(0, result.Skipped);
        Assert.Equal("ok", result.Integrity);
        Assert.Null(result.Reason);
        Assert.Contains(_log, l => l.Contains("hello.dll") && l.Contains("loaded"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    [Fact]
    public void Load_BrokenFile_IsLoggedAndSkipped()
    {
        Place(HelloDll, "good.dll");
        File.WriteAllBytes(Path.Combine(_dir, "broken.dll"), [1, 2, 3, 4, 5]);

        var result = Load("broken", "good");

        Assert.Equal(1, result.Loaded);
        Assert.Equal(1, result.Skipped);
        Assert.Equal("changed", result.Integrity);
        Assert.Contains("ошибка загрузки", result.Reason);
        Assert.Contains(_log, l => l.Contains("broken.dll")
            && (l.Contains("error") || l.Contains("не .NET")));
        Assert.Contains(_log, l => l.Contains("good.dll") && l.Contains("loaded"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    [Fact]
    public void Load_MissingFile_IsLogged()
    {
        var result = Load("ghost");

        Assert.Equal("changed", result.Integrity);
        Assert.Contains("нет файла", result.Reason);
        Assert.Contains(_log, l => l.Contains("ghost") && l.Contains("нет файла"));
    }

    [Fact]
    public void Load_EmptyList_IsFine()
    {
        var result = Load();
        Assert.Empty(result.Mounts);
        Assert.Equal(0, result.Loaded);
        Assert.Equal("skipped", result.Integrity);
    }

    // Env несёт id, а файл может называться как угодно: имя из сайдкара важнее имени файла.
    [Fact]
    public void Loader_resolves_id_when_file_name_differs()
    {
        Place(HelloDll, "foreign.dll");
        File.WriteAllText(
            Path.Combine(_dir, "foreign.dll.cheat.json"),
            """{ "id": "hello", "name": "Hello" }""");

        Load("hello");

        Assert.Contains(_log, l => l.Contains("foreign.dll") && l.Contains("loaded"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    // Резолвер не выходит из папки читов: ни относительный, ни абсолютный путь не считаются id.
    // Два случая проверяем по отдельности — иначе непонятно, какая ветка сломалась.
    [Fact]
    public void Loader_rejects_relative_path_id()
    {
        var parent = Directory.GetParent(_dir)!.FullName;
        var evil = Path.Combine(parent, "evil-" + Guid.NewGuid().ToString("N") + ".dll");
        File.Copy(HelloDll, evil, overwrite: true);

        Load("..\\" + Path.GetFileName(evil));

        Assert.DoesNotContain(_log, l => l.Contains("loaded"));
        Assert.Contains(_log, l => l.StartsWith("cheat ..\\") && l.Contains("нет файла"));
        try { File.Delete(evil); } catch (IOException) { }
    }

    [Fact]
    public void Loader_rejects_absolute_path_id()
    {
        var parent = Directory.GetParent(_dir)!.FullName;
        var evil = Path.Combine(parent, "evil-abs-" + Guid.NewGuid().ToString("N") + ".dll");
        File.Copy(HelloDll, evil, overwrite: true);

        Load(evil);

        Assert.DoesNotContain(_log, l => l.Contains("loaded"));
        Assert.Contains(_log, l => l.StartsWith("cheat ") && l.EndsWith(".dll: нет файла"));
        try { File.Delete(evil); } catch (IOException) { }
    }

    // Конец в конец: чит не просто «числится загруженным», а реально отработал свой Load.
    [Fact]
    public void Cheat_with_sidecar_id_actually_loads()
    {
        Place(HelloDll, "renamed.dll");
        File.WriteAllText(
            Path.Combine(_dir, "renamed.dll.cheat.json"),
            """{ "id": "wiz-hello", "name": "Hello" }""");

        Load("wiz-hello");

        Assert.Contains(_log, l => l.StartsWith("hello: plugin loaded") && l.Contains("tester"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    private void Pin(params string[] ids)
    {
        var settings = _catalog.Load();
        foreach (var id in ids)
            settings = _catalog.Pin(settings, id);
        _catalog.Save(settings);
    }

    // Хеш больше не гейт: изменённый файл всё равно грузится, отличие видно только в логе.
    [Fact]
    public void Loader_loads_mismatched_hash()
    {
        var path = Place(HelloDll, "alpha.dll");
        Pin("alpha");
        File.AppendAllText(path, "tampered");

        var result = Load("alpha");

        Assert.Equal(1, result.Loaded);
        Assert.Equal("ok", result.Integrity);
        Assert.Contains(_log, l => l.Contains("alpha.dll") && l.Contains("hash changed — loading anyway"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    [Fact]
    public void Loader_loads_matching_hash()
    {
        Place(HelloDll, "alpha.dll");
        Pin("alpha");

        var result = Load("alpha");

        Assert.Equal(1, result.Loaded);
        Assert.Contains(_log, l => l.Contains("alpha.dll") && l.Contains("loaded"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    // Чужой DLL без IWizardPlugin: ModuleInitializer отрабатывает при GetTypes.
    [Fact]
    public void Loader_loads_foreign_dll_without_contract()
    {
        Place(ForeignDll, "foreign-init.dll");
        Pin("foreign-init");

        var result = Load("foreign-init");

        Assert.Equal(1, result.Loaded);
        Assert.Equal(0, result.Skipped);
        Assert.Equal("ok", result.Integrity);
        Assert.Contains(_log, l => l.Contains("foreign-init.dll")
            && (l.Contains("контракта нет") || l.Contains("ModuleInitializer")));
        CheatLoader.ShutdownAll(_log.Add);
    }

    // .NET DLL без контракта, Attach и ModuleInitializer — это не инжект, а мёртвый груз.
    [Fact]
    public void Loader_rejects_foreign_dll_with_no_entrypoint()
    {
        Place(NoEntryDll, "no-entry.dll");
        Pin("no-entry");

        var result = Load("no-entry");

        Assert.Equal(0, result.Loaded);
        Assert.True(result.Skipped >= 1);
        Assert.Contains(_log, l => l.Contains("no-entry.dll")
            && (l.Contains("нет точки входа") || l.Contains("error")));
    }

    // Свой stub EntryPoint : GameClient — только очередь InitMod, без ALC-загрузки и без «loaded».
    [Fact]
    public void Loader_queues_gameclient_module_without_counting_it_as_loaded()
    {
        ContentModuleSideload.Clear();
        Place(Fixture.Path("FakeGameClientModule.dll"), "gameclient-module.dll");

        var before = ContentModuleSideload.QueuedCount;
        var result = Load("gameclient-module");

        Assert.Equal(0, result.Loaded);
        Assert.True(ContentModuleSideload.QueuedCount > before);
        Assert.Contains(_log, l => l.Contains("gameclient-module.dll") && l.Contains("GameClient"));
    }

    [Fact]
    public void Loader_skips_non_first_party_flat_dll_without_opt_in()
    {
        Place(Fixture.Path("HelloPlugin.dll"), "foreign-flat.dll");

        var result = CheatLoader.Load(_catalog, ["foreign-flat"], Guid.Empty, "tester",
            typeof(CheatLoader).Assembly, _log.Add, null, allowThirdParty: false);

        Assert.Equal(0, result.Loaded);
        Assert.Contains(_log, l => l.Contains("foreign-flat.dll") && l.Contains("AllowThirdParty=false"));
    }

    [Fact]
    public void Loader_rejects_native_or_corrupt_as_not_dotnet()
    {
        File.WriteAllBytes(Path.Combine(_dir, "native.dll"), [0x4D, 0x5A, 0x00, 0x00, 0x01, 0x02, 0x03, 0x04]);
        Pin("native");

        var result = Load("native");

        Assert.Equal(0, result.Loaded);
        Assert.True(result.Skipped >= 1);
        Assert.Contains(_log, l => l.Contains("native.dll")
            && (l.Contains("не .NET") || l.Contains("error")));
    }

    // Файл без пина грузится так же, как закреплённый: выбор пользователя — закон.
    [Fact]
    public void Loader_loads_unpinned_file()
    {
        Place(HelloDll, "alpha.dll");
        Pin("alpha");
        Place(HelloDll, "beta.dll");

        var result = Load("beta");

        Assert.Equal(1, result.Loaded);
        Assert.Equal("ok", result.Integrity);
        Assert.Contains(_log, l => l.Contains("beta.dll") && l.Contains("loaded"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    [Fact]
    public void Loader_failure_of_one_cheat_does_not_stop_others()
    {
        // Битый (не .NET) файл рядом с рабочим: отказ виден, рабочий всё равно грузится.
        File.WriteAllBytes(Path.Combine(_dir, "broken.dll"), [0x4D, 0x5A, 0x00, 0x00, 0x01, 0x02, 0x03, 0x04]);
        Place(HelloDll, "good.dll");
        Pin("broken", "good");

        var result = Load("broken", "good");

        Assert.Equal(1, result.Loaded);
        Assert.Contains(_log, l => l.Contains("broken.dll") && l.Contains("не .NET"));
        Assert.Contains(_log, l => l.Contains("good.dll") && l.Contains("loaded"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    // Исчезнувший файл виден в прогрессе так же, как любой другой отказ.
    [Fact]
    public void Loader_missing_file_reaches_progress()
    {
        Place(HelloDll, "alpha.dll");
        Pin("alpha");
        File.Delete(Path.Combine(_dir, "alpha.dll"));

        Load("alpha");

        Assert.Contains(_log, l => l.Contains("alpha") && l.Contains("нет файла"));
    }

    // Профиль отбрасывает чит ещё до загрузчика — отказ обязан дойти до маркера, а не исчезнуть.
    [Fact]
    public void Dropped_by_planner_counts_as_a_refusal()
    {
        Place(HelloDll, "alpha.dll");
        Pin("alpha");

        var result = CheatLoader.Load(_catalog, ["alpha"], Guid.Empty, "tester",
            typeof(CheatLoader).Assembly, _log.Add, ["ghost:нет файла"], allowThirdParty: true);

        Assert.Equal("changed", result.Integrity);
        Assert.Equal(1, result.Skipped);
        Assert.Contains("нет файла", result.Reason);
        Assert.Contains(_log, l => l.Contains("ghost") && l.Contains("нет файла"));
        CheatLoader.ShutdownAll(_log.Add);
    }

    // Папку читов подменили файлом: и загрузка, и сборка плана деградируют, а не бросают.
    [Fact]
    public void Load_and_plan_survive_folder_replaced_by_file()
    {
        Directory.Delete(_dir, recursive: true);
        File.WriteAllText(_dir, "not a folder");

        var result = Load("alpha");

        Assert.Empty(result.Mounts);
        Assert.Contains(_log, l => l.Contains("alpha") && l.Contains("error"));

        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Folder",
            Hwid = Hwid.Generate(),
            Cheats = ["alpha"]
        };
        var plan = LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" },
            "ss14://alpha.example", DateTimeOffset.UtcNow, _catalog);

        Assert.Equal("", plan.Environment["WIZARD_CHEATS"]);
    }

    // Битый patcher.json не переписываем, но чит от этого больше не теряется: файл грузится.
    [Fact]
    public void Loader_corrupt_settings_still_loads_and_keeps_file()
    {
        var path = Place(HelloDll, "alpha.dll");
        Pin("alpha");
        File.AppendAllText(path, "tampered");
        var settingsPath = Path.Combine(_dir, "patcher.json");
        File.WriteAllText(settingsPath, "{ not json");

        var result = Load("alpha");

        Assert.Equal(1, result.Loaded);
        Assert.Contains(_log, l => l.Contains("alpha.dll") && l.Contains("loaded"));
        Assert.Equal("{ not json", File.ReadAllText(settingsPath));
        CheatLoader.ShutdownAll(_log.Add);
    }
}
