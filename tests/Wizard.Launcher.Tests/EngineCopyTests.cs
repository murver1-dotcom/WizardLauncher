// layer: test | responsibility: engine copy survives a file the running window still holds

using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class EngineCopyTests : IDisposable
{
    private readonly string _dir;

    public EngineCopyTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private (string Source, string Target) Pair()
    {
        var source = Path.Combine(_dir, "cache");
        var target = Path.Combine(_dir, "profile");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(source, "Robust.Client.dll"), "new");
        File.WriteAllText(Path.Combine(target, "Robust.Client.dll"), "old");
        return (source, target);
    }

    // Второе окно того же профиля копирует движок под уже загруженными DLL:
    // занятый файл не повод валить запуск.
    [Fact]
    public void Locked_target_file_does_not_break_the_copy()
    {
        var (source, target) = Pair();
        var locked = Path.Combine(target, "Robust.Client.dll");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ContentCache.CopyEngine(source, target);
        }

        Assert.Equal("old", File.ReadAllText(locked));
    }

    [Fact]
    public void Locked_target_survives_when_hardlink_falls_back_to_copy()
    {
        // CreateHardLink на занятый путь не сработает → File.Copy(overwrite) тоже;
        // раньше это давало IOException и 500 на втором аккаунте.
        var (source, target) = Pair();
        File.WriteAllText(Path.Combine(source, "Extra.dll"), "extra");
        var locked = Path.Combine(target, "Robust.Client.dll");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ContentCache.CopyEngine(source, target);
        }

        Assert.Equal("old", File.ReadAllText(locked));
        Assert.True(File.Exists(Path.Combine(target, "Extra.dll")));
    }

    // Дев-режим: WIZARD_ENGINE_DIR подменяет манифест — движок берётся из локальной сборки.
    [Fact]
    public async Task Local_engine_dir_skips_the_manifest()
    {
        var (source, _) = Pair();
        var previous = Environment.GetEnvironmentVariable("WIZARD_ENGINE_DIR");
        Environment.SetEnvironmentVariable("WIZARD_ENGINE_DIR", source);
        try
        {
            var cache = new ContentCache(new HttpClient(), _dir);
            var dir = await cache.PrepareEngineAsync(new GameServerInfo(), Guid.NewGuid(), _ => { }, CancellationToken.None);

            Assert.True(File.Exists(Path.Combine(dir, "Robust.Client.dll")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_ENGINE_DIR", previous);
        }
    }

    [Fact]
    public void Free_target_file_is_replaced()
    {
        var (source, target) = Pair();

        ContentCache.CopyEngine(source, target);

        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "Robust.Client.dll")));
    }

    [Fact]
    public void Engine_version_normalize_keeps_patch()
    {
        Assert.Equal("293.0.0", ContentCache.NormalizeEngineVersion("293.0.0"));
        Assert.Equal("293.0.3", ContentCache.NormalizeEngineVersion("293.0.3.0"));
        Assert.False(string.Equals(
            ContentCache.NormalizeEngineVersion("293.0.3.0"),
            ContentCache.NormalizeEngineVersion("293.0.0"),
            StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Nested_directories_are_copied()
    {
        var (source, target) = Pair();
        Directory.CreateDirectory(Path.Combine(source, "Resources"));
        File.WriteAllText(Path.Combine(source, "Resources", "meta.yml"), "x");

        ContentCache.CopyEngine(source, target);

        Assert.True(File.Exists(Path.Combine(target, "Resources", "meta.yml")));
    }
}
