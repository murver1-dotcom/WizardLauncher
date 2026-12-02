// layer: test | responsibility: gate that every labellable source file carries a layer header

using System.Text.RegularExpressions;

namespace Wizard.Launcher.Tests;

/// <summary>
/// The P0 convention is falsifiable only if something fails when a file loses its header.
/// This is a gate, not a unit test: it walks the repo and asserts the first lines of every
/// labellable file match the header format.
/// </summary>
public sealed class LayerHeaderTests
{
    static readonly Regex Header = new(
        @"layer\W{0,4}\s*(frontend|backend|proxy|design|game|test|tool|doc|ops|debug)\s*\|\s*responsibility:\s*\S");

    [Fact]
    public void Every_source_file_has_a_layer_header()
    {
        var root = FindRepoRoot();
        var exts = new[] { ".cs", ".js", ".css", ".html", ".py", ".ps1", ".md" };
        var bad = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => exts.Contains(Path.GetExtension(p)))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}.opencode")
                     && !p.Contains($"{Path.DirectorySeparatorChar}.planning")
                     && !p.Contains($"{Path.DirectorySeparatorChar}.superpowers")
                     && !p.Contains($"{Path.DirectorySeparatorChar}artifacts")
                     && !p.Contains($"{Path.DirectorySeparatorChar}dist")
                     && !p.Contains($"{Path.DirectorySeparatorChar}tools{Path.DirectorySeparatorChar}pentest")
                     && !p.Contains($"{Path.DirectorySeparatorChar}tools{Path.DirectorySeparatorChar}scanner")
                     && !p.Contains($"{Path.DirectorySeparatorChar}tools{Path.DirectorySeparatorChar}wizard-scanner")
                     && !p.Contains($"{Path.DirectorySeparatorChar}docs{Path.DirectorySeparatorChar}vault")
                     && !p.Contains($"{Path.DirectorySeparatorChar}docs{Path.DirectorySeparatorChar}prompts")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin")
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj"))
            .Where(p => !Header.IsMatch(string.Join("\n", File.ReadLines(p).Take(400))))
            .Select(p => Path.GetRelativePath(root, p));
        Assert.Empty(bad);
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wizard.Launcher.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
