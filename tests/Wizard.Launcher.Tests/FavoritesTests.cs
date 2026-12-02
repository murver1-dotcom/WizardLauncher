// layer: test | responsibility: favorites store behaviour
using Xunit;

namespace Wizard.Launcher.Tests;

public class FavoritesTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-fav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Toggle_AddsAndRemoves_Address()
    {
        var dir = TempDir();
        var store = new FavoritesStore(dir);
        Assert.Empty(store.Load());

        var added = store.Toggle("ss14s://a.example:1234");
        Assert.Contains("ss14s://a.example:1234", added);

        var removed = store.Toggle("ss14s://a.example:1234");
        Assert.DoesNotContain("ss14s://a.example:1234", removed);
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Load_ReadsBack_WhatWasSaved()
    {
        var dir = TempDir();
        new FavoritesStore(dir).Toggle("one");
        new FavoritesStore(dir).Toggle("two");

        var list = new FavoritesStore(dir).Load();
        Assert.Equal(2, list.Count);
        Assert.Contains("one", list);
        Assert.Contains("two", list);
    }

    [Fact]
    public void Load_BrokenFile_ReturnsEmpty_NotThrow()
    {
        var dir = TempDir();
        File.WriteAllText(Path.Combine(dir, "favorites.json"), "это не json {");

        var store = new FavoritesStore(dir);
        Assert.Empty(store.Load());

        // Последующий Toggle не падает и перезаписывает битый файл.
        var after = store.Toggle("fresh");
        Assert.Contains("fresh", after);
        Assert.Contains("fresh", new FavoritesStore(dir).Load());
    }

    [Fact]
    public void Toggle_IsIdempotentPerAddress()
    {
        var dir = TempDir();
        var store = new FavoritesStore(dir);
        store.Toggle("x");
        store.Toggle("x");
        store.Toggle("x");
        Assert.Single(store.Load());
    }

    [Fact]
    public void Toggle_Normalizes_TrailingSlashAndCase()
    {
        var dir = TempDir();
        var store = new FavoritesStore(dir);
        store.Toggle("SS14S://Marine.Example:1212/");
        var list = store.Load();
        Assert.Single(list);
        Assert.Equal("ss14s://marine.example:1212", list[0]);

        store.Toggle("ss14s://marine.example:1212");
        Assert.Empty(store.Load());
    }
}
