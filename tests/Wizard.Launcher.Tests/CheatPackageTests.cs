// layer: test | responsibility: cheat package discovery, dependency probing and the third-party gate
using System.Reflection;
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class CheatPackageTests : IDisposable
{
    private readonly string _root;
    private readonly List<string> _log = [];

    public CheatPackageTests()
    {
        _root = Temp.CheatRoot();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private CheatCatalog Catalog() => new(_root, Path.Combine(_root, "patcher.json"));

    private static byte[] FakeDllBytes() => [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];

    private static class Temp
    {
        public static string CheatRoot() =>
            Path.Combine(Path.GetTempPath(), "wizard-pkg-" + Guid.NewGuid().ToString("N"));

        public static string MakePackage(
            string root, string id, string entry,
            string kind = "managed", bool trusted = false, string? manifestEntry = null)
        {
            var dir = Path.Combine(root, id);
            Directory.CreateDirectory(dir);
            var manifest = new
            {
                id,
                name = id,
                entry = manifestEntry ?? entry,
                kind,
                trusted,
                minEngine = "0.0"
            };
            File.WriteAllText(
                Path.Combine(dir, "cheat.json"),
                JsonSerializer.Serialize(manifest, JsonOpts.Api));
            return dir;
        }

        public static void Write(string dir, string name, byte[] bytes)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, name), bytes);
        }
    }

    [Fact]
    public void Scan_folder_with_manifest_is_one_entry()
    {
        var pkg = Temp.MakePackage(_root, "kaban-cc", "Kaban.cc.dll", kind: "gameclient");
        Temp.Write(pkg, "Kaban.cc.dll", FakeDllBytes());
        // Sibling dependencies must not become cheats in the flat list.
        Temp.Write(pkg, "Dep.dll", FakeDllBytes());

        var entries = Catalog().Scan();

        Assert.Single(entries);
        Assert.Equal("kaban-cc", entries[0].Id);
        Assert.Equal("Kaban.cc.dll", Path.GetFileName(entries[0].FullPath));
        Assert.Equal("gameclient", entries[0].GetType()
            .GetProperty("PackageKind")!.GetValue(entries[0]));
    }

    [Fact]
    public void Scan_missing_manifest_entry_logs_and_skips()
    {
        Temp.MakePackage(_root, "broken", "Missing.dll");

        var catalog = Catalog();
        catalog.Log = _log.Add;

        Assert.Empty(catalog.Scan());
        Assert.Contains(_log, s => s.Contains("Missing.dll"));
    }

    [Fact]
    public void Scan_flat_dll_still_works_without_manifest()
    {
        Temp.Write(_root, "Wizard.Cheats.Melee.dll", FakeDllBytes());

        var entries = Catalog().Scan();

        Assert.Single(entries);
        Assert.Equal("wizard-cheats-melee", entries[0].Id);
    }

    [Fact]
    public void Scan_folder_without_manifest_is_ignored()
    {
        var dir = Path.Combine(_root, "random-folder");
        Temp.Write(dir, "Entry.dll", FakeDllBytes());

        Assert.Empty(Catalog().Scan());
    }

    [Fact]
    public void Scan_duplicate_id_gets_stable_suffix()
    {
        Temp.Write(_root, "a b.dll", FakeDllBytes());
        Temp.Write(_root, "a-b.dll", FakeDllBytes());

        var first = Catalog().Scan().Select(e => e.Id).OrderBy(id => id).ToArray();
        var second = Catalog().Scan().Select(e => e.Id).OrderBy(id => id).ToArray();

        Assert.Equal(new[] { "a-b", "a-b-2" }, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Scan_folder_and_flat_id_collision_gets_stable_suffix()
    {
        Temp.Write(_root, "a-b.dll", FakeDllBytes());
        var pkg = Temp.MakePackage(_root, "a-b", "a-b.dll", kind: "gameclient");
        Temp.Write(pkg, "a-b.dll", FakeDllBytes());

        var ids = Catalog().Scan().Select(e => e.Id).OrderBy(id => id).ToArray();

        Assert.Equal(new[] { "a-b", "a-b-2" }, ids);
    }

    [Fact]
    public void ResolvePackage_returns_root_kind_and_trust()
    {
        var pkg = Temp.MakePackage(_root, "foreign", "Entry.dll", kind: "gameclient");
        Temp.Write(pkg, "Entry.dll", FakeDllBytes());

        var resolved = Catalog().ResolvePackage("foreign");

        Assert.NotNull(resolved);
        Assert.Equal("gameclient", resolved.Kind);
        Assert.Equal(Path.GetFullPath(pkg), resolved.Root);
        Assert.False(resolved.Trusted);

        Temp.Write(_root, "Wizard.Cheats.Melee.dll", FakeDllBytes());
        Assert.True(Catalog().ResolvePackage("wizard-cheats-melee")!.Trusted);
    }

    [Fact]
    public void IsGameClientModule_accepts_engine_namespace()
        => Assert.True(ContentModuleSideload.IsGameClientModule(Fixture.Path("FakeGameClientModule.dll")));

    [Fact]
    public void IsGameClientModule_rejects_other_namespace()
        => Assert.False(ContentModuleSideload.IsGameClientModule(Fixture.Path("WrongNamespaceModule.dll")));

    [Theory]
    [InlineData("dep.dll")]
    [InlineData("Dep.DLL")]
    public void ProbeManaged_finds_sibling_case_insensitively(string fileName)
    {
        var root = Temp.CheatRoot();
        try
        {
            Temp.Write(root, fileName, [1]);

            Assert.NotNull(CheatPackageResolver.ProbeManaged(root, new System.Reflection.AssemblyName("Dep")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ProbeManaged_looks_in_lib_subfolder()
    {
        var root = Temp.CheatRoot();
        try
        {
            var lib = Path.Combine(root, "lib");
            Temp.Write(lib, "Dep.dll", [1]);

            Assert.NotNull(CheatPackageResolver.ProbeManaged(root, new System.Reflection.AssemblyName("Dep")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ProbeManaged_never_returns_engine_or_contract_assemblies()
    {
        var root = Temp.CheatRoot();
        try
        {
            Temp.Write(root, "Robust.Client.dll", [1]);
            Temp.Write(root, "Wizard.PluginApi.dll", [1]);
            Temp.Write(root, "0Harmony.dll", [1]);

            Assert.Null(CheatPackageResolver.ProbeManaged(root, new System.Reflection.AssemblyName("Robust.Client")));
            Assert.Null(CheatPackageResolver.ProbeManaged(root, new System.Reflection.AssemblyName("Wizard.PluginApi")));
            Assert.Null(CheatPackageResolver.ProbeManaged(root, new System.Reflection.AssemblyName("0Harmony")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ProbeNative_checks_runtimes_folder_then_root()
    {
        var root = Temp.CheatRoot();
        try
        {
            var native = Path.Combine(root, "runtimes", "win-x64", "native");
            Temp.Write(native, "cimgui.dll", [1]);

            Assert.NotNull(CheatPackageResolver.ProbeNative(root, "cimgui.dll"));
            Assert.NotNull(CheatPackageResolver.ProbeNative(root, "cimgui"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class FakeInstaller(Func<Assembly, bool> action) : IModuleInstaller
    {
        public bool Install(Assembly assembly) => action(assembly);
    }

    private sealed class CompositeInstaller(
        (string AssemblyName, IModuleInstaller Installer)[] installers) : IModuleInstaller
    {
        public bool Install(Assembly assembly)
        {
            var name = assembly.GetName().Name;
            var entry = installers.FirstOrDefault(i =>
                string.Equals(i.AssemblyName, name, StringComparison.OrdinalIgnoreCase));
            return entry.Installer is not null && entry.Installer.Install(assembly);
        }
    }

    [Fact]
    public void InstallModules_counts_only_successful_installs()
    {
        var good = new FakeInstaller(_ => true);
        var bad = new FakeInstaller(_ => throw new InvalidOperationException("boom"));
        ContentModuleSideload.Clear();
        ContentModuleSideload.Queue(new CheatPackage(
            "good", Fixture.Path("FakeGameClientModule.dll"), Fixture.Dir, "gameclient", true, null));
        ContentModuleSideload.Queue(new CheatPackage(
            "bad", Fixture.Path("WrongNamespaceModule.dll"), Fixture.Dir, "gameclient", true, null));

        var log = new List<string>();
        ContentModuleSideload.InstallModules(
            new CompositeInstaller([("FakeGameClientModule", good), ("WrongNamespaceModule", bad)]), log.Add);

        Assert.Contains(log, s => s.Contains("boom"));
        Assert.Contains(log, s => s.Contains("успешно 1 из 2"));
        Assert.Equal(1, ContentModuleSideload.LoadedCount);
    }

    [Fact]
    public void Loader_skips_third_party_folder_package_without_opt_in()
    {
        var pkg = Temp.MakePackage(_root, "foreign", "Entry.dll");
        Temp.Write(pkg, "Entry.dll", Fixture.Bytes("HelloPlugin.dll"));

        var result = CheatLoader.Load(Catalog(), ["foreign"], Guid.NewGuid(), "test",
            typeof(CheatPackageTests).Assembly, _log.Add, null, allowThirdParty: false);

        Assert.Equal(0, result.Loaded);
        Assert.Contains(_log, s => s.Contains("AllowThirdParty=false"));
    }

    [Fact]
    public void Scan_manifest_entry_outside_folder_is_rejected()
    {
        var outside = Path.Combine(_root, "Outside.dll");
        Temp.Write(_root, "Outside.dll", FakeDllBytes());
        Temp.MakePackage(_root, "escape", "entry.dll", manifestEntry: "..\\Outside.dll");

        var catalog = Catalog();
        catalog.Log = _log.Add;

        var entries = catalog.Scan();

        Assert.DoesNotContain(entries, e => e.Id == "escape");
        Assert.Contains(_log, s => s.Contains("вне папки") || s.Contains("нет файла"));
    }
}
