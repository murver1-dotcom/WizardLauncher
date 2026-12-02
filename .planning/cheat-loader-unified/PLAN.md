# Unified Cheat Loader Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** make the patcher load both a single self-contained DLL and a folder-style cheat package (main DLL + sibling managed/native dependencies, including `GameClient`/`InitMod` modules), while keeping our own `Wizard.*` DLLs working and never running untrusted binaries on the developer's machine.

**Architecture:** keep `LoaderHost` as the only seam (spawn self with `--loader`, patch before `Main`). Introduce a *package* abstraction in `CheatCatalog` (single file or folder with `cheat.json`) and a package-rooted dependency resolver. Route all three standards — `IWizardPlugin`, Marsey-style Harmony mod, `GameClient`/`InitMod` module — through that abstraction. Count a module as loaded only after `InitMod` returns.

**Tech Stack:** C# / .NET 10, `System.Runtime.Loader`, `System.Reflection.Metadata`, MonoMod.RuntimeDetour (unchanged), xUnit-style tests in `tests/Wizard.Launcher.Tests`, Node test for the UI formatter.

**Spec:** [`.planning/cheat-loader-unified/ANALYSIS.md`](ANALYSIS.md) — read it first; it carries the evidence, the rejected options and the threat review.

## Global Constraints

- **C0** Keep `Assembly.LoadFrom(entry)` for the `GameClient` route. In .NET it registers an
  `AppDomain.AssemblyResolve` handler that resolves managed dependencies from the entry's own
  directory — this is exactly how Musya loads a folder of DLLs, and our code already has it. Never
  replace it with `LoadFromAssemblyPath`, which loses that behaviour. `CheatPackageResolver` is a
  **fallback** for nested folders and native DLLs, not a replacement.
- **C1** No native injector, no `CreateRemoteThread`, no `hostfxr`, no `DOTNET_STARTUP_HOOKS`. `LoaderHost` remains the seam.
- **C2** A single `.dll` in `cheats\` with no manifest behaves exactly as before. `WIZARD_CHEATS` stays a `;`-separated id list. `IWizardPlugin` stays the primary contract. All existing tests stay green.
- **C3** `Loaded` increments only after the install call succeeds; queued-but-failed modules appear in the marker and `patcher.log`.
- **C4** Share one identity for `Wizard.PluginApi`, `MonoMod*`, `0Harmony`/`HarmonyLib`, `Robust.*`, `Content.*`. Never bundle a second copy in a package.
- **C5** No AGPL source is copied from MusyaLoader. Ideas only; cite Marsey/Musya commits in `NOTICE` if a new note is added.
- **C6** Non-first-party packages are skipped unless `WIZARD_ALLOW_THIRD_PARTY=1` comes from an explicit per-profile `AllowThirdParty` flag (default `false`).
- **C7** Never execute, load or inject `CypherClient (1).dll` or anything in `Kaban.cc full\` on this machine; no tests may reference their paths.
- **C8** The Patcher UI change is one isolated task; do not mix UI and loader internals in one commit.
- **C9** Commit after every working step (repo rule).

## Decisions locked after builder review

1. The third-party gate applies to **every** non-first-party package, in the common loop of
   `CheatLoader.LoadFiles` — not only to `GameClient` modules. First-party `Wizard.*` packages
   are exempt by name/id.
2. A folder is a package **only with an explicit `cheat.json`**. Auto-detecting a manifest-less
   folder is rejected: it would execute arbitrary DLLs without an opt-in. Task 5's
   "Добавить папку как чит" button writes the manifest after choosing the entry.
3. The marker is written twice: before `Main` (`Cheats` = ordinary loaded, `Queued` = pending
   modules) and again from the `TryLoadModules` postfix via the `onInstalled` callback, with the
   real `Loaded` count. `Queued > 0, Cheats == 0` is a distinct UI state.
4. Full Marsey `MarseyPatch`/`SubverterPatch` global-type + `Entry(0/1/2 args)` + `MarseyConf`
   transport is **out of scope**. Our Harmony standard is `[HarmonyPatch]` + `PatchAll` +
   `Bootstrap.*` / `[ModuleInitializer]` only.
5. Synthetic fixtures stub `Robust.Shared.ContentPack.GameClient` in their own namespace. No real
   engine DLL and no Desktop artefact is referenced by tests.
6. Musya's apparent "folder dependency support" is the built-in behaviour of `Assembly.LoadFrom`
   (`Subverse.cs:73` + MS Learn: it adds an `AppDomain.AssemblyResolve` handler that probes the
   entry's directory). We reuse that, and add only what it lacks: folder discovery via manifest,
   nested `lib\`/native probing and honest status. This was corrected after the user challenged an
   earlier, too-strong claim that Musya has no dependency support.

## Review Focus

| Input / condition | Expected behaviour | Owned by |
|---|---|---|
| Folder with `cheat.json` whose entry is missing | Folder produces no cheat entry; `patcher.log` names the missing entry; no launch failure | Task 1 |
| Two DLLs with the same id (folder + flat file) | Deterministic id suffix, no shared pin/toggle | Task 1 |
| `GameClient` base from a *different* namespace | Not treated as a content module; falls through to normal contract detection | Task 3 |
| `InitMod` throws for one of two queued modules | `Loaded` counts only the successful one; `Reason` names the failed file | Task 3 |
| Sibling dependency with different filename case / in `lib/` | Resolved from package root, case-insensitively | Task 2 |
| Native dependency in `runtimes/win-x64/native/` | Resolved by `ResolvingUnmanagedDll` when the package is enabled | Task 2 |
| Third-party package on a profile with `AllowThirdParty=false` | Skipped with a clear log line, game still starts | Task 3 (gate) + Task 4 (test) |
| Old profile JSON without `AllowThirdParty` | Deserializes as `false` | Task 4 |
| UI `patchStatus()` with `Queued > 0` and `Cheats = 0` | Shows a distinct "в очереди, не загружен" state, not a green zero | Task 5 |

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Wizard.Launcher.Core/CheatCatalog.cs` | Add `CheatPackage`, folder/manifest discovery, `ResolvePackage` |
| `src/Wizard.Launcher.Core/CheatPackageResolver.cs` | **New.** Pure managed/native probing + process-wide handler installation |
| `src/Wizard.Launcher.Core/CheatLoader.cs` | Consume packages, pass root to ALC, gate third-party, honest counts |
| `src/Wizard.Launcher.Core/ContentModuleSideload.cs` | Namespace-safe detection, `IModuleInstaller` seam, queue descriptors |
| `src/Wizard.Launcher.Core/LoaderHost.cs` | Wire package descriptors + env gate into the loader |
| `src/Wizard.Launcher.Core/LaunchPlan.cs` | Emit `WIZARD_ALLOW_THIRD_PARTY` |
| `src/Wizard.Launcher.Core/Models.cs` | `Profile.AllowThirdParty`, `PatchSummary.Queued` |
| `wwwroot/app.js` + `wwwroot/patch-status.js` | Folder packages + third-party opt-in + queued status (Task 5 only) |
| `tests/Wizard.Launcher.Tests/CheatPackageTests.cs` | **New.** Catalog/resolver/gate/seam tests |
| `tests/fixtures/FakeGameClientModule/**` | **New.** Synthetic `EntryPoint : Robust.Shared.ContentPack.GameClient`, a wrong-namespace twin and a `Dep.dll` |
| `tests/ui/patch-status.test.mjs` | Extend for queued state |

---

### Task 1: Package discovery in `CheatCatalog`

**Files:**
- Modify: `src/Wizard.Launcher.Core/CheatCatalog.cs:17-29` (`CheatEntry`), `:72-147` (`Scan`), `:358-394` (`Resolve`)
- Test: `tests/Wizard.Launcher.Tests/CheatPackageTests.cs`

**Interfaces:**
- Consumes: nothing new.
- Produces:
```csharp
public sealed record CheatPackage(
    string Id,
    string EntryPath,
    string Root,          // folder for a folder package, file's dir for a single DLL
    string Kind,          // "managed" | "gameclient" | "harmony"
    bool Trusted,
    string? MinEngine);

public CheatPackage? ResolvePackage(string? id);

// in CheatPackage
public static CheatPackage FromSingleFile(string path, bool trusted) => new(
    Path.GetFileNameWithoutExtension(path), Path.GetFullPath(path),
    Path.GetDirectoryName(Path.GetFullPath(path))!, "managed", trusted, null);
```

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Scan_folder_with_manifest_is_one_entry()
{
    var dir = Temp.CheatRoot();
    var pkg = Temp.MakePackage(dir, "kaban-cc", "Kaban.cc.dll", kind: "gameclient");
    Temp.Write(pkg, "Kaban.cc.dll", FakeDllBytes());
    Temp.Write(pkg, "Dep.dll", FakeDllBytes());          // sibling must NOT become a cheat
    var entries = new CheatCatalog(dir, Path.Combine(dir, "patcher.json")).Scan();
    Assert.Single(entries);
    Assert.Equal("kaban-cc", entries[0].Id);
    Assert.Equal("Kaban.cc.dll", Path.GetFileName(entries[0].FullPath));
}

[Fact]
public void Scan_missing_manifest_entry_logs_and_skips()
{
    var dir = Temp.CheatRoot();
    var pkg = Temp.MakePackage(dir, "broken", "Missing.dll", kind: "managed");
    var log = new List<string>();
    var catalog = new CheatCatalog(dir, Path.Combine(dir, "patcher.json")) { Log = log.Add };
    Assert.Empty(catalog.Scan());
    Assert.Contains(log, s => s.Contains("Missing.dll"));
}

[Fact]
public void Scan_flat_dll_still_works_without_manifest()
{
    var dir = Temp.CheatRoot();
    Temp.Write(dir, "Wizard.Cheats.Melee.dll", FakeDllBytes());
    var entries = new CheatCatalog(dir, Path.Combine(dir, "patcher.json")).Scan();
    Assert.Single(entries);
    Assert.Equal("wizard-cheats-melee", entries[0].Id);
}

[Fact]
public void Scan_duplicate_id_gets_stable_suffix()
{
    var dir = Temp.CheatRoot();
    Temp.Write(dir, "a b.dll", FakeDllBytes());
    Temp.Write(dir, "a-b.dll", FakeDllBytes());
    var entries = new CheatCatalog(dir, Path.Combine(dir, "patcher.json")).Scan();
    Assert.Equal(2, entries.Count);
    Assert.Equal(new[] { "a-b", "a-b-2" }, entries.Select(e => e.Id).OrderBy(id => id));
    Assert.Equal(entries.Select(e => e.Id).OrderBy(id => id),
        new CheatCatalog(dir, Path.Combine(dir, "patcher.json")).Scan().Select(e => e.Id).OrderBy(id => id));
}
```

`FakeDllBytes()` may be any non-empty byte array — `Scan` must not load the assembly (it only hashes and reads PE flags, which tolerate junk). If `ReadPeFlags` throws for junk, it already degrades to `(false, false)`.

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~CheatPackage"`
Expected: FAIL — `CheatPackage`/folder scan does not exist.

- [ ] **Step 3: Add the manifest model and package record**

In `CheatCatalog.cs` add:

```csharp
private sealed record PackageManifest(
    string Id,
    string Name,
    string Entry,
    string? Kind = "managed",
    bool Trusted = false,
    string? MinEngine = null);

public sealed record CheatPackage(
    string Id, string EntryPath, string Root, string Kind, bool Trusted, string? MinEngine);
```

Extend `CheatEntry` with optional trailing params so existing construction sites stay valid:

```csharp
string PackageRoot = "", string PackageKind = "managed", bool Trusted = false);
```

`Trusted` = manifest `Trusted || entry assembly name starts with "Wizard." || id starts with "wizard-"`.

- [ ] **Step 4: Extend `Scan`**

Keep the existing flat-file loop untouched. After it, before `list.Sort`, add:

```csharp
foreach (var dirPath in Directory.EnumerateDirectories(_folder))
{
    var manifestPath = Path.Combine(dirPath, "cheat.json");
    if (!File.Exists(manifestPath)) continue;
    PackageManifest? manifest;
    try { manifest = JsonSerializer.Deserialize<PackageManifest>(File.ReadAllText(manifestPath), JsonOpts.Api); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
    { Log?.Invoke($"cheat {Path.GetFileName(dirPath)}: битый cheat.json — папка пропущена"); continue; }

    if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Entry)) continue;
    var entryPath = Path.GetFullPath(Path.Combine(dirPath, manifest.Entry));
    var rootFull = Path.GetFullPath(dirPath);
    if (!entryPath.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || !File.Exists(entryPath))
    { Log?.Invoke($"cheat {manifest.Id}: нет файла {manifest.Entry}"); continue; }
    // The same containment guard as Resolve(): a symlink/junction must not escape the root.
    var target = new FileInfo(entryPath).ResolveLinkTarget(returnFinalTarget: true);
    var resolved = target is null ? entryPath : Path.GetFullPath(target.FullName);
    if (!resolved.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    { Log?.Invoke($"cheat {manifest.Id}: файл вне папки пакета"); continue; }
    list.Add(new CheatEntry(manifest.Id, manifest.Name ?? manifest.Id, manifest.Entry, entryPath,
        new FileInfo(entryPath).Length, null, Hash(entryPath), false, false, null, manifest.MinEngine,
        StateOf(pins, manifest.Id, Hash(entryPath)), rootFull, manifest.Kind ?? "managed", IsTrusted(manifest, entryPath)));
}
```

Note: call `Hash(entryPath)` once, not twice.

- [ ] **Step 5: Add `ResolvePackage` and keep `Resolve`**

```csharp
public CheatPackage? ResolvePackage(string? id)
{
    var entry = Find(id);
    if (entry is null) return null;
    var path = Resolve(id);                 // reuses the existing symlink/containment guard
    if (path is null) return null;
    return new CheatPackage(entry.Id, path, entry.PackageRoot.Length > 0
        ? entry.PackageRoot : Path.GetDirectoryName(path)!,
        entry.PackageKind, entry.Trusted, entry.MinEngine);
}
```

- [ ] **Step 6: Run tests, then commit**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~CheatPackage"`
Expected: PASS.
Commit: `git add src/Wizard.Launcher.Core/CheatCatalog.cs tests/Wizard.Launcher.Tests/CheatPackageTests.cs && git commit -m "feat(patcher): discover folder cheat packages via cheat.json"`

---

### Task 2: Package dependency resolver (fallback for what `LoadFrom` does not cover)

Root-level managed siblings are already resolved by `Assembly.LoadFrom`'s built-in handler (C0).
This task adds `lib\`, case-insensitive/nested probing, native DLL probing and a testable pure
function; it must not replace `LoadFrom`.

**Files:**
- Create: `src/Wizard.Launcher.Core/CheatPackageResolver.cs`
- Test: `tests/Wizard.Launcher.Tests/CheatPackageTests.cs`

**Interfaces:**
- Consumes: `CheatPackage` (Task 1).
- Produces:
```csharp
public static class CheatPackageResolver
{
    public static string? ProbeManaged(string root, AssemblyName name);
    public static string? ProbeNative(string root, string name);
    public static void Install(CheatPackage package, Action<string> log);
}
```

- [ ] **Step 1: Write failing tests**

```csharp
[Theory]
[InlineData("dep.dll")]
[InlineData("Dep.DLL")]
public void ProbeManaged_finds_sibling_case_insensitively(string fileName)
{
    var root = Temp.PackageRoot();
    Temp.Write(root, fileName, new byte[] { 1 });
    Assert.NotNull(CheatPackageResolver.ProbeManaged(root, new AssemblyName("Dep")));
}

[Fact]
public void ProbeManaged_looks_in_lib_subfolder()
{
    var root = Temp.PackageRoot();
    Directory.CreateDirectory(Path.Combine(root, "lib"));
    Temp.Write(Path.Combine(root, "lib"), "Dep.dll", new byte[] { 1 });
    Assert.NotNull(CheatPackageResolver.ProbeManaged(root, new AssemblyName("Dep")));
}

[Fact]
public void ProbeManaged_never_returns_engine_or_contract_assemblies()
{
    var root = Temp.PackageRoot();
    Temp.Write(root, "Robust.Client.dll", new byte[] { 1 });
    Temp.Write(root, "Wizard.PluginApi.dll", new byte[] { 1 });
    Assert.Null(CheatPackageResolver.ProbeManaged(root, new AssemblyName("Robust.Client")));
    Assert.Null(CheatPackageResolver.ProbeManaged(root, new AssemblyName("Wizard.PluginApi")));
}

[Fact]
public void ProbeNative_checks_runtimes_folder_then_root()
{
    var root = Temp.PackageRoot();
    var native = Path.Combine(root, "runtimes", "win-x64", "native");
    Directory.CreateDirectory(native);
    Temp.Write(native, "cimgui.dll", new byte[] { 1 });
    Assert.NotNull(CheatPackageResolver.ProbeNative(root, "cimgui.dll"));
    Assert.NotNull(CheatPackageResolver.ProbeNative(root, "cimgui"));
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~CheatPackageResolver"`
Expected: FAIL — type does not exist.

- [ ] **Step 3: Implement pure probing**

```csharp
private static readonly string[] ManagedDirs = ["", "lib"];
private static readonly string[] NativeDirs = ["", "runtimes", "runtimes/win-x64/native"];
private static readonly string[] SharedPrefixes = ["Robust.", "Content.", "MonoMod", "Wizard.PluginApi", "0Harmony", "HarmonyLib"];

public static string? ProbeManaged(string root, AssemblyName name)
{
    var simple = name.Name;
    if (string.IsNullOrWhiteSpace(simple) || SharedPrefixes.Any(p =>
            simple.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        return null;
    foreach (var rel in ManagedDirs)
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, rel), "*.dll"))
            if (string.Equals(Path.GetFileNameWithoutExtension(file), simple, StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(file);
    return null;
}

public static string? ProbeNative(string root, string name)
{
    var file = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
    foreach (var rel in NativeDirs)
    {
        var candidate = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar), file);
        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
    }
    return null;
}
```

All probes must be wrapped in `try/catch (IOException or UnauthorizedAccessException or ArgumentException)` returning `null` — a locked or removed package must not kill the game.

- [ ] **Step 4: Implement handler installation**

```csharp
private static readonly HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase);

public static void Install(CheatPackage package, Action<string> log)
{
    lock (Installed)
    {
        if (!Installed.Add(package.Root)) return;
    }
    AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
    {
        var path = ProbeManaged(package.Root, new AssemblyName(args.Name));
        if (path is null) return null;
        log($"package {package.Id}: managed ← {Path.GetFileName(path)}");
        return Assembly.LoadFrom(path);
    };
    AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
    {
        var path = ProbeNative(package.Root, name);
        if (path is null) return IntPtr.Zero;
        log($"package {package.Id}: native ← {Path.GetFileName(path)}");
        return NativeLibrary.TryLoad(path, out var handle) ? handle : IntPtr.Zero;
    };
}
```

Handlers stay installed for the process lifetime — dependencies can be resolved lazily at JIT time, long after `InitMod` returns. First-loaded-wins is documented in `ANALYSIS.md` §6.

- [ ] **Step 5: Run tests, then commit**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~CheatPackageResolver"`
Expected: PASS.
Commit: `git commit -am "feat(patcher): package-rooted managed and native dependency probing"`

---

### Task 3: Repair the `GameClient` / `InitMod` route

**Files:**
- Modify: `src/Wizard.Launcher.Core/ContentModuleSideload.cs:22-51`, `:53-66`, `:177-241`
- Modify: `src/Wizard.Launcher.Core/CheatLoader.cs:171-269`
- Test: `tests/Wizard.Launcher.Tests/CheatPackageTests.cs`, fixtures in `tests/fixtures/`

**Interfaces:**
- Consumes: `CheatPackage`, `CheatPackageResolver.Install` (Tasks 1–2).
- Produces:
```csharp
public interface IModuleInstaller { bool Install(Assembly assembly); }
internal sealed record QueuedModule(string EntryPath, string Root, string Id);
public static void Queue(CheatPackage package);
public static void InstallModules(IModuleInstaller installer, Action<string> log);  // testable seam
public static void Install(Assembly client, Action<string> log, Action<int>? onInstalled = null);
```

- [ ] **Step 1: Create synthetic fixtures**

`tests/fixtures/FakeGameClientModule/FakeGameClientModule.csproj` (`net10.0`):

```csharp
namespace Robust.Shared.ContentPack { public abstract class GameClient { } }
public class EntryPoint : Robust.Shared.ContentPack.GameClient { }
```

`tests/fixtures/WrongNamespaceModule/WrongNamespaceModule.csproj`:

```csharp
namespace Other { public abstract class GameClient { } }
public class EntryPoint : Other.GameClient { }
```

`tests/fixtures/Dep/Dep.csproj`: empty `net10.0` class library.

Reference both projects from `tests/Wizard.Launcher.Tests/Wizard.Launcher.Tests.csproj` with
`ReferenceOutputAssembly="false"` plus `CopyToOutputDirectory="PreserveNewest"` so the DLLs land in
the test output directory. **Do not copy or reference any DLL from the Desktop.**

- [ ] **Step 2: Write failing tests**

```csharp
[Fact]
public void IsGameClientModule_accepts_engine_namespace()
    => Assert.True(ContentModuleSideload.IsGameClientModule(Fixture.Path("FakeGameClientModule.dll")));

[Fact]
public void IsGameClientModule_rejects_other_namespace()
    => Assert.False(ContentModuleSideload.IsGameClientModule(Fixture.Path("WrongNamespaceModule.dll")));

[Fact]
public void InstallModules_counts_only_successful_installs()
{
    var good = new FakeInstaller(_ => true);
    var bad = new FakeInstaller(_ => throw new InvalidOperationException("boom"));
    ContentModuleSideload.Queue(new CheatPackage("good", Fixture.Path("FakeGameClientModule.dll"), Fixture.Dir, "gameclient", true, null));
    ContentModuleSideload.Queue(new CheatPackage("bad", Fixture.Path("WrongNamespaceModule.dll"), Fixture.Dir, "gameclient", true, null));
    var log = new List<string>();
    ContentModuleSideload.InstallModules(new CompositeInstaller([("good", good), ("bad", bad)]), log.Add);
    Assert.Contains(log, s => s.Contains("boom"));
    Assert.Contains(log, s => s.Contains("успешно 1 из 2"));
}
```

`FakeInstaller` / `CompositeInstaller` are tiny test doubles in `CheatPackageTests.cs`.

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~IsGameClientModule|InstallModules"`
Expected: FAIL.

- [ ] **Step 4: Make detection namespace-safe**

Replace the base-name comparison in `IsGameClientModule` (`:36-43`) with the full type reference:

```csharp
var baseType = reader.GetTypeDefinition(handle).BaseType;
if (baseType.Kind != HandleKind.TypeReference) continue;
var tr = reader.GetTypeReference((TypeReferenceHandle)baseType);
if (reader.GetString(tr.Namespace) == "Robust.Shared.ContentPack" && reader.GetString(tr.Name) == "GameClient")
    return true;
```

Keep `catch (Exception) => false`. Also accept `TypeDefinition` bases whose namespace is
`Robust.Shared.ContentPack` (for in-assembly twins) — not needed for the fixtures but cheap.
The real engine type is confirmed at `RobustToolbox/Robust.Shared/ContentPack/GameClient.cs:1-8`.

- [ ] **Step 5: Introduce the installer seam**

```csharp
public interface IModuleInstaller { bool Install(Assembly assembly); }

internal sealed class RobustModuleInstaller : IModuleInstaller
{
    private readonly object _instance;
    private readonly MethodInfo _initMod;
    public RobustModuleInstaller(object instance, MethodInfo initMod) { _instance = instance; _initMod = initMod; }
    public bool Install(Assembly assembly)
    {
        _initMod.Invoke(_instance, [assembly]);
        return true;
    }
}
```

Refactor `Sideload(object modLoaderInstance)` to find `InitMod` exactly as today, wrap it in
`RobustModuleInstaller`, then call `InstallModules(installer, _log ?? (_ => { }))`. Extend
`Install` with an optional `Action<int>? onInstalled` callback, stored in a static field and
invoked by `InstallModules` with the number of successful installs. That callback is how the
marker gets rewritten *after* `TryLoadModules` (i.e. after `Main` has started) instead of lying
at the pre-`Main` write.

`InstallModules` loops a snapshot of `Queued`, calls `CheatPackageResolver.Install(package, log)`
**once per package before loading**, then `Assembly.LoadFrom(package.EntryPath)`, then
`installer.Install(assembly)`. Per module:

```csharp
try { ... ok++; log($"content-module {file}: InitMod ok"); }
catch (Exception ex) { log($"content-module {file}: InitMod error: {Trim(ex)}"); }
log($"content-module: успешно {ok} из {total}");
```

- [ ] **Step 6: Gate every package once, and stop counting queued modules as loaded**

At the **top of the per-file loop** in `CheatLoader.LoadFiles` (`:171`), before any dispatch:

```csharp
var pkg = package ?? CheatPackage.FromSingleFile(path, /* trusted = */ false);
if (!pkg.Trusted && !allowThirdParty)
{
    log($"cheat {fileName}: сторонний пакет пропущен (AllowThirdParty=false)");
    errors.Add(fileName);
    continue;                          // applies to ALL standards, not just GameClient
}
```

Then change the `GameClient` branch (`:176-183`) to queue the package and **not** increment:

```csharp
if (ContentModuleSideload.IsGameClientModule(path))
{
    ContentModuleSideload.Queue(pkg with { Kind = "gameclient" });
    // CheatPackageResolver.Install is called by InstallModules right before LoadFrom (Task 3,
    // Step 5) — do not duplicate it here.
    log($"cheat {fileName}: GameClient-модуль — в очередь InitMod");
    continue;                          // NO loaded++ here
}
```

Use `package` (a parallel `CheatPackage?` from `Load`) rather than a path-only list; keep the
existing `LoadFiles(IEnumerable<string>, …)` overload with `package = null` and
`allowThirdParty = false` defaults so all current callers compile unchanged. Note that a
single-file package's `Trusted` comes from the entry assembly name/id (`Wizard.*` /
`wizard-*`), so first-party DLLs pass the gate without the env flag.
The real `loaded` count for content modules comes from `InstallModules` and is merged into
`CheatLoadResult.Loaded` after `ContentModuleSideload.Install` runs (Task 4).

- [ ] **Step 7: Run tests, then commit**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~CheatPackage|FullyQualifiedName~CheatLoader"`
Expected: PASS (existing `CheatLoaderTests` still green).
Commit: `git commit -am "fix(patcher): namespace-safe GameClient detection and honest InitMod accounting"`

---

### Task 4: Wire packages, third-party gate and status through the launch plan

**Files:**
- Modify: `src/Wizard.Launcher.Core/Models.cs:48-86` (`Profile`), `:161-166` (`PatchSummary`)
- Modify: `src/Wizard.Launcher.Core/LaunchPlan.cs:69-84`
- Modify: `src/Wizard.Launcher.Core/LoaderHost.cs:214-240`
- Modify: `src/Wizard.Launcher.Core/CheatLoader.cs:60-146` (`Load`)
- Test: `tests/Wizard.Launcher.Tests/CheatPackageTests.cs`, `PatcherLaunchTests.cs`, `PatchStatusTests.cs`

**Interfaces:**
- Consumes: Tasks 1–3.
- Produces: `Profile.AllowThirdParty`, `PatchSummary.Queued`, env `WIZARD_ALLOW_THIRD_PARTY`,
  `CheatLoader.Load(..., bool allowThirdParty = false)`,
  `LoaderHost.WriteMarker(..., int queued = 0)`.

- [ ] **Step 1: Write failing tests**

```csharp
[Fact]
public void Old_profile_without_allow_third_party_defaults_false()
    => Assert.False(JsonSerializer.Deserialize<Profile>("{}", JsonOpts.Api)!.AllowThirdParty);

[Fact]
public void LaunchPlan_passes_third_party_gate()
{
    var profile = ProfileFor("wizard-melee") with { AllowThirdParty = true }; // or mutate a new Profile
    var plan = BuildPlan(profile);
    Assert.Equal("1", plan.Environment["WIZARD_ALLOW_THIRD_PARTY"]);
}

[Fact]
public void Loader_skips_third_party_package_without_opt_in()
{
    var dir = Temp.PackageRoot();
    var pkg = Temp.MakePackage(dir, "foreign", "Entry.dll", kind: "managed", trusted: false);
    Temp.Write(pkg, "Entry.dll", Fixture.Bytes("Wizard.Cheats.Melee.dll")); // real fixture, never a Desktop DLL
    var log = new List<string>();
    var catalog = new CheatCatalog(dir, Path.Combine(dir, "patcher.json"));
    var result = CheatLoader.Load(catalog, ["foreign"], Guid.NewGuid(), "test",
        typeof(CheatPackageTests).Assembly, log.Add, [], allowThirdParty: false);
    Assert.Equal(0, result.Loaded);
    Assert.Contains(log, s => s.Contains("AllowThirdParty=false"));
}
```
[Fact]
public void Marker_distinguishes_queued_from_loaded()
{
    PatchStatus.Write(Guid.NewGuid(), "4/4", 0, "changed", 2, "InitMod error", queued: 2);
    // read back and assert Queued == 2
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~third_party|FullyQualifiedName~Marker_distinguishes"`
Expected: FAIL.

- [ ] **Step 3: Add the model fields**

```csharp
// Profile
public bool AllowThirdParty { get; set; }   // default false; old JSON deserializes as false

// PatchSummary — optional trailing param keeps all existing calls/tests valid
public sealed record PatchSummary(
    string Hooks, int Cheats, string Integrity, DateTimeOffset? At,
    int Skipped = 0, string? Reason = null, int Queued = 0);
```

In `PatchStatus.Write`, add `int queued = 0` as the last parameter of both overloads and pass it into `PatchSummary`.

- [ ] **Step 4: Emit the env gate**

In `LaunchPlan.cs` right after `WIZARD_CHEATS_DROPPED` (`:83`):

```csharp
env["WIZARD_ALLOW_THIRD_PARTY"] = profile.AllowThirdParty ? "1" : "0";
```

- [ ] **Step 5: Resolve packages in the loader**

In `CheatLoader.Load`, change `catalog.Resolve(id)` (`:109`) to `catalog.ResolvePackage(id)` and pass the resulting `CheatPackage` into `LoadFiles`. Keep `paths` for logging. For a null package, keep the existing "нет файла" problem path.

In `LoaderHost.Run`:

```csharp
var allowThirdParty = string.Equals(
    Environment.GetEnvironmentVariable("WIZARD_ALLOW_THIRD_PARTY"), "1", StringComparison.Ordinal);
var cheats = CheatLoader.Load(cheatCatalog, enabledCheats, profileId, profileName, client,
    PatchLog, droppedCheats, allowThirdParty);
...
// First marker: honest about what is queued but not yet installed.
WriteMarker(windowId, patch, !PatchEnabled, cheats, ContentModuleSideload.QueuedCount);
// Second marker: written from the TryLoadModules postfix via the callback, once InitMod
// has actually run. Cheats count then includes successful content modules.
ContentModuleSideload.Install(client, PatchLog,
    loaded => WriteMarker(windowId, patch, !PatchEnabled,
        cheats with { Loaded = cheats.Loaded + loaded },
        ContentModuleSideload.QueuedCount));
```

`LoadedCount` is set by `InstallModules` to the number of successful installs; `QueuedCount` is the existing property. Reset both at the start of `Install`.

- [ ] **Step 6: Run the full .NET test suite and commit**

Run: `dotnet test tests/Wizard.Launcher.Tests -c Release`
Expected: PASS, no regressions.
Commit: `git commit -am "feat(patcher): explicit third-party opt-in and honest queued/loaded status"`

---

### Task 5: Patcher UI — folder packages and the opt-in (isolated commit)

**Files:**
- Modify: `wwwroot/app.js` (`renderPatcher` / `patcherBlock` / handler wiring)
- Modify: `wwwroot/patch-status.js` (`patchStatus`)
- Modify: `tests/ui/patch-status.test.mjs`
- Backend if needed: `src/Wizard.Launcher.Core/LauncherServer.cs` handlers near `:955-1095` (add one route to write `cheat.json` when the user picks a folder; keep `/v1/patcher/dlls` response shape and append packages)

**Interfaces:**
- Consumes: `CheatEntry.PackageKind`, `CheatEntry.Trusted`, `PatchSummary.Queued`, `Profile.AllowThirdParty`.
- Produces: UI state only.

- [ ] **Step 1: Write the failing UI test**

```js
test('queued module is not reported as loaded', () => {
  const s = patchStatus({ hooks: '4/4', cheats: 0, queued: 2, integrity: 'changed', reason: 'InitMod error' });
  assert.equal(s.tone, 'bad');
  assert.match(s.text, /в очереди/);
});
```

- [ ] **Step 2: Run it to verify it fails**

Run: `node --test tests/ui/patch-status.test.mjs`
Expected: FAIL.

- [ ] **Step 3: Implement the formatter change**

In `patchStatus()`, when `queued > 0 && cheats === 0`, return tone `bad` and text
`HWID 4/4 · читы 0 (в очереди 2) · целостность …`. Keep every other branch byte-identical.

- [ ] **Step 4: Add the UI controls**

In the Patcher tab only:
- list flat DLLs **and** folder packages; for a package show its `name`, `kind`, entry file name and a "сторонний" badge when `Trusted === false`;
- a profile toggle `Разрешить сторонние DLL` bound to `AllowThirdParty`, with a warning that this executes third-party code and must not be used on the main machine;
- a button `Добавить папку как чит` that sends the folder path to the new backend route, detects the entry (prefer a DLL with a `GameClient` base via `IsGameClientModule`, otherwise the largest DLL) and writes `cheat.json` with `trusted: false`.

Do not touch any other screen. Follow `DESIGN.md` tokens, not literal colours.

- [ ] **Step 5: Run UI test + build, then commit**

Run: `node --test tests/ui/patch-status.test.mjs` and `dotnet build Wizard.Launcher.slnx -c Release`.
Expected: PASS / 0 errors.
Commit: `git commit -am "feat(ui): folder cheat packages and explicit third-party opt-in"`

---

### Task 6: Verification, docs and handoff

**Files:**
- Modify: `docs/patcher-ru.md`, `docs/patcher-en.md` (update the stale "pin skip" claim and document packages)
- Modify: `.planning/cheat-loader-unified/ANALYSIS.md` (record the final implementation deltas)
- Test: full suite + build + static report

- [ ] **Step 1: Run every gate**

```powershell
dotnet build Wizard.Launcher.slnx -c Release
dotnet test tests/Wizard.Launcher.Tests -c Release
node --test tests/ui/patch-status.test.mjs
git status --short
```

Expected: build 0 errors, all tests green, no Desktop paths in `src/` or tests.

- [ ] **Step 2: Prove no forbidden runtime path exists**

```powershell
Get-ChildItem -Recurse -File src,tests | Select-String -Pattern 'чужие читы|CypherClient|Kaban\.cc'
```

Expected: no runtime references (documentation mentions are fine). Confirm nothing from the two
artefacts was copied into `cheats\` or `dist\`.

- [ ] **Step 3: Update docs**

Replace the obsolete "unpinned / changed → skipped" sentence in both patcher docs with the current
advisory-pin behaviour, add a `### Пакеты (папки)` section describing `cheat.json`, the three
standards and the third-party gate. Keep both docs in sync.

- [ ] **Step 4: Record the decision**

Append to `ANALYSIS.md` an "Implementation deltas" section naming any place where the code differs
from this plan, with commit hashes. Commit.

---

## Handoff / execution method

This plan is written to be executed by another session. Prefer **subagent-driven** execution: the
tasks are ordered by interface dependencies (catalog → resolver → GameClient route → wiring → UI),
and a bad decision in Task 1 would silently break Tasks 2–4. Use a fresh reviewer per task.

**Explicitly out of scope for the executing session:** running `CypherClient (1).dll` or any file in
`Kaban.cc full\`, adding a native process injector, copying MusyaLoader source, changing HWID
behaviour. A live test of a third-party package must happen later, in an isolated VM with a
throwaway account, and is a separate request.

Ready-to-paste prompt for the executing session: [`HANDOFF-PROMPT.md`](HANDOFF-PROMPT.md). It
already encodes the Option A choice, the C0 `Assembly.LoadFrom` rule, the
`Robust.Shared.ContentPack.GameClient` namespace, the all-standards third-party gate, the
two-stage marker and the no-live-DLL restriction.
