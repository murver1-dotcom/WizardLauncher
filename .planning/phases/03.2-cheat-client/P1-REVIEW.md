---
phase: 03.2-cheat-client / P1
reviewed: 2026-11-07T00:00:00Z
depth: deep
files_reviewed: 11
files_reviewed_list:
  - src/Wizard.Launcher.Core/CheatCatalog.cs
  - src/Wizard.Launcher.Core/CheatLoader.cs
  - src/Wizard.Launcher.Core/LaunchPlan.cs
  - src/Wizard.Launcher.Core/LauncherServer.cs
  - src/Wizard.Launcher.Core/LoaderHost.cs
  - src/Wizard.Launcher.Core/Models.cs
  - src/Wizard.Launcher.Core/ProfileStore.cs
  - src/Wizard.Launcher.Core/Sessions.cs
  - tests/Wizard.Launcher.Tests/CheatLoaderTests.cs
  - tests/Wizard.Launcher.Tests/PatcherLaunchTests.cs
  - tests/Wizard.Launcher.Tests/PatcherSchemaTests.cs
findings:
  critical: 3
  warning: 12
  info: 5
  total: 20
status: issues_found
---

# Phase 03.2 / P1: Code Review Report

**Reviewed:** 2026-11-07
**Depth:** deep
**Files Reviewed:** 11 (diff `233ae3c..HEAD`, commits 13c79d6, 5bb636a, 49b2bdc, d0aaa4f)
**Status:** issues_found

## Summary

The shape of the phase is right: ids instead of file names, pins in `patcher.json` v2, the env built from the profile, a hash gate before `LoadFromAssemblyPath`. The schema plumbing (`Models`, `Clone`, `CopyOnto`, `Public`/`Detail`, the `ProfilePatchFields` allow-list) is complete and the profile DTOs leak no secrets. Build is 0 errors / 2 pre-existing warnings, 273 tests green.

Three things are wrong enough to block the phase. (1) The new pre-load checks in `CheatLoader.Load` are the only unguarded code on the launch path: any `IOException` there aborts the whole launch, which is exactly what §1 forbids — reproduced below. (2) The integrity gate is defeated by a corrupt or `pins: {}` settings file, and the corrupt file is then overwritten, so the defeat is permanent and silent — reproduced below. (3) Nothing migrates the old global `enabled` list into profiles, so every existing install loses all cheats on the next launch while the UI keeps showing them as enabled.

Two claims in the brief do not hold up: the `Resolve` containment check is broken for a folder path with a trailing separator (every cheat becomes "нет файла"), and for the normal case it is close to a tautology — `FullPath` always comes from the enumeration, so only symlinks/junctions ever leave the root, and those pass.

Everything was verified against the real binaries, not read off the screen; the reproductions are quoted under each finding.

## Critical Issues

### CR-01: Any `IOException` in the new pre-checks aborts the entire launch

**File:** `src/Wizard.Launcher.Core/CheatLoader.cs:40-68`
**Issue:** §1 says "one bad cheat kills neither the other cheats nor the game". The per-file `try/catch` in `LoadFiles` still covers the *load*, but the new code that runs before it has no guard at all:

- `catalog.Resolve(id)` → `Find` → `Scan()`, where `Directory.CreateDirectory(_folder)` and `Directory.EnumerateFiles(_folder, "*.dll")` sit **outside** the per-file `try` (`CheatCatalog.cs:60,63`);
- `CheatCatalog.HashOf(path)` (`CheatLoader.cs:61`) opens the file again with no guard;
- `catalog.Load()` (`CheatLoader.cs:40`) → `CurrentPins()` → `Scan()` with no guard (`CheatCatalog.cs:121-123`).

Any of these throwing escapes `CheatLoader.Load` into `LoaderHost.Run`'s outer `catch`, which returns exit code 3 (`LoaderHost.cs:213-225`) — the game never starts. The same failure in the parent comes out of `LaunchPlan.EnabledCheats` → `LaunchPlan.Build` → the `catch` in `Sessions.cs:666`, which rethrows: no window, 500.

Reproduced (cheats folder replaced by a file — an `IOException` from `CreateDirectory`):

```
1) folder-as-file: THROWS IOException: Cannot create '…\cheats-as-file'
   because a file or directory with the same name already exists.
```

Two narrower windows reach the same place: `FileNotFoundException` when the file is deleted between `Resolve` and `HashOf`, and `IOException` when a copy/AV holds the file between those two calls (`Scan` tolerates the lock, `HashOf` does not).

**Fix:** make the whole per-id body and the settings read fail-open, and make `EnabledCheats` unable to break `Build`:

```csharp
CheatSettings settings;
try { settings = catalog.Load(); }
catch { settings = new CheatSettings(null, []); }

foreach (var id in ids)
{
    if (string.IsNullOrWhiteSpace(id)) continue;
    try
    {
        var path = catalog.Resolve(id);
        if (path is null || !File.Exists(path)) { log($"cheat {id}: нет файла"); continue; }
        if (settings.Pins is null || !settings.Pins.TryGetValue(id, out var pin))
        { log($"cheat {Path.GetFileName(path)}: unpinned"); continue; }
        if (!string.Equals(CheatCatalog.HashOf(path), pin, StringComparison.OrdinalIgnoreCase))
        { log($"cheat {Path.GetFileName(path)}: integrity mismatch"); continue; }
        paths.Add(path);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
    {
        log($"cheat {id}: error: {ex.Message}");
    }
}
```

and in `EnabledCheats` wrap the `Load()`/`Scan()` pair so a broken cheats folder yields `[]` instead of a dead launch. Add a regression test with the folder replaced by a file.

### CR-02: A corrupt or `pins: {}` `patcher.json` silently re-pins everything and overwrites itself

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:113-133`
**Issue:** 1.4's whole value is that a pin is a baseline the file must match. `Load()` treats *any* unreadable or pin-less file as version 1 and pins whatever is on disk:

```csharp
catch { stored = null; }                       // corrupt -> treated as v1
var version = stored?.Version ?? 1;
var pins = version >= 2 && stored?.Pins is { Count: > 0 } existing ? existing : CurrentPins();
if (version < 2) TrySave(settings);            // and the corrupt file is replaced
```

Consequences:
- a truncated/hand-edited `patcher.json` (plain text in `%LOCALAPPDATA%`, trivially reachable by the very DLLs being gated) re-pins every swapped file and is then rewritten with the new hashes — no log line, no signal, unrecoverable;
- a legitimate v2 file with `"pins": {}` (saved while the folder was empty, or by `Save` with `Pins: null` as `CheatCatalogTests:108` does) also re-pins everything;
- only a *partial* pin set is preserved, and the missing ids then stay unpinned forever (see WR-04).

Reproduced — pin a real file, swap in different bytes, truncate the settings file:

```
pinned 4bdef4866d8a…
after corrupt patcher.json: cheat alpha.dll: loaded, контракта нет — работает через инициализатор модуля
patcher.json rewritten: {"version":2,…,"pins":{"alpha":"aa0a09a…
```

No `integrity mismatch`. The swapped file is accepted and the new hash becomes the baseline.

**Fix:** separate "no file" from "unreadable file", and treat an empty pin map as a real state:

```csharp
var missing = !File.Exists(_settingsPath);
StoredSettings? stored = null;
try { if (!missing) stored = JsonSerializer.Deserialize<StoredSettings>(...); }
catch (Exception ex) { log?.Invoke($"patcher.json не читается: {ex.Message}"); }  // keep the file

var pins = stored?.Pins ?? (missing ? CurrentPins() : new Dictionary<string, string>());
if (missing) TrySave(settings);
else if (stored is null) File.Copy(_settingsPath, _settingsPath + ".bak", true);
```

A corrupt file then makes every cheat log `unpinned` instead of silently trusting them, which is the safe direction and visible in `patcher.log`.

### CR-03: Existing installs lose every cheat, with no migration and no signal

**File:** `src/Wizard.Launcher.Core/LaunchPlan.cs:120-129`, `src/Wizard.Launcher.Core/ProfileStore.cs:44-46`
**Issue:** `WIZARD_CHEATS` now comes only from `profile.Cheats`. The migration chain in `ProfileStore` (`EnsureDefaultHubs | ClearStaleWindows | BackfillHwids | BackfillEgressTypes`) has no step for cheats, and nothing copies the old global `enabled` list into profiles. For every user upgrading with `patcher.json` `{selected:"alpha", enabled:["alpha"]}` and profiles that predate the field:

- `profile.Cheats` is `null` → `EnabledCheats` returns `[]` → `WIZARD_CHEATS` is `""` → nothing is injected;
- `GET /v1/patcher/dlls` still reports `enabled: ["alpha"]` from the global file and the tab still renders the `Инжект` toggle as on, so the user sees a lie;
- toggling it writes `patcher.json` only (`LauncherServer.cs:899`), which by then has no influence on the launch at all.

P2 (2.3, 2.5) is planned to fix the surface, but P1 lands as a commit that quietly disables the patcher for the whole installed base.

**Fix:** a one-shot backfill in the store, next to the existing ones, guarded so it runs once:

```csharp
private bool BackfillCheats()
{
    if (_model.Profiles.Any(p => p.Cheats is { Length: > 0 })) return false;
    var enabled = CheatPaths.Catalog().Load().Enabled;   // pruned inside Load's callers
    if (enabled.Count == 0) return false;
    foreach (var profile in _model.Profiles) profile.Cheats = [.. enabled];
    return true;
}
```

Until it exists, at minimum have `EnabledCheats` fall back to the pruned global list when `profile.Cheats` is `null` (not when it is empty — an explicit empty array is a real "nothing selected").

## Warnings

### WR-01: `Resolve` containment fails on a folder path with a trailing separator

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:194`
**Issue:** `Path.GetFullPath` preserves a trailing separator, so `root` becomes `C:\…\cheats\\` and `StartsWith` is false for every path. Every cheat silently degrades to `нет файла`. Reproduced:

```
2) trailing sep: Resolve(alpha) = <null>
   log: cheat alpha: нет файла
```

Production `CheatPaths.Folder` has no trailing separator, so this is latent — it fires for any future caller, a config-sourced path, or a test that appends `Path.DirectorySeparatorChar`.

**Fix:**
```csharp
var root = Path.GetFullPath(_folder)
    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    + Path.DirectorySeparatorChar;
```

### WR-02: The containment check is a tautology for the normal case, and symlinks pass

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:188-197`
**Issue:** `entry.FullPath` is `FileInfo.FullName` produced by `Directory.EnumerateFiles(_folder, …)`, so `Path.GetFullPath` can never produce something outside `_folder` — the check cannot fail for a plain file. What it does *not* do is resolve links: a `junction`/symlink inside `cheats` pointing at `C:\evil\payload.dll` passes and is loaded from outside the folder. §1 says "cheat resolution never leaves the cheats folder", and today it does, through links.
**Fix:** either state the limitation in the doc comment, or resolve the final target (`new FileInfo(full).ResolveLinkTarget(true)?.FullName ?? full`) before the prefix test and decide which side of the boundary wins.

### WR-03: Id matching is ordinal while the root check is case-insensitive

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:184,196`; `CheatLoader.cs:54`
**Issue:** `Find`/`Pin`/`Prune`/`EnabledCheats` compare ids with `StringComparison.Ordinal`, and the pin dictionary from JSON is a default case-sensitive `Dictionary<string,string>`; the root check right next to it uses `OrdinalIgnoreCase`. On Windows an id typed as `"Alpha"` matches nothing, and the pin lookup then misses even if `Find` had matched — the cheat is dropped as `нет файла` / `unpinned` with no hint. `Slug` produces lowercase ids, but profile ids are user-supplied and only trimmed.
**Fix:** `OrdinalIgnoreCase` in `Find`, `Prune`, `EnabledCheats` and the `TryGetValue`, and build the pins dictionary with `StringComparer.OrdinalIgnoreCase` in `Load`/`Pin`/`Save`.

### WR-04: Duplicate ids collapse two files onto one pin

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:75,184,202`
**Issue:** `Slug` is lossy — `a b.dll` and `a-b.dll` both become `a-b`; `Отчёт!.dll` and `Отчёт?.dll` both become `отчёт-`. `Find` returns the first match in name order while `CurrentPins` overwrites and keeps the **last**. With a collision, `Resolve(id)` hands back file A and the pin belongs to file B → permanent `integrity mismatch` for one of them, and the UI cannot tell the two rows apart (same id, toggling one toggles both).
**Fix:** de-duplicate in `Scan` (`while (used.Contains(id)) id += "-2";`) before building the entry, so an id is unique per folder.

### WR-05: `Load()` writes on read, from three concurrent contexts, through one fixed `.tmp`

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:131-132,145-154`
**Issue:** the migration write makes a getter mutate disk. Three callers can run it at once — the parent launch (`EnabledCheats`), the child launch (`CheatLoader.Load`) and an HTTP thread (`PatcherSelect`/`PatcherEnabled`, which call `Save` directly). All of them write `_settingsPath + ".tmp"` and then `File.Move(tmp, path, true)`; whoever loses the race gets `FileNotFoundException`. `TrySave` swallows it (and the pins the caller is about to use were never persisted), but `Save` called from the two endpoints is unguarded → a 500 on a toggle. It also makes the pre-existing `Load_MissingFile_ReturnsDefaults` write a real file as a side effect.
**Fix:** unique temp name (`_settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp"`), retry `File.Move` once on `FileNotFoundException`/`IOException`, and give the two endpoints a `TrySave` wrapper so a settings write cannot 500 the request.

### WR-06: PATCH branches fall through — a multi-field PATCH applies only its first field

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:499-521`
**Issue:** `egress`, `plugins`, `patcher` and `cheats` each `return` immediately, so `{"username":"Neo","cheats":["alpha"]}` applies only `cheats` and silently drops `username`; `{"patcher":true,"cheats":["alpha"]}` applies only `patcher`. The pattern is pre-existing, but P2's UI will naturally send `{patcher, cheats}` together, and the response body (a bare `Public` profile) looks like success either way.
**Fix:** hoist `hasPatcher`/`hasCheats` next to `hasPlugins`, apply them in the fall-through section (line 545-563) with the other fields, and keep the early `return` only for `egress`/`plugins` if those really must be exclusive.

### WR-07: A wrong-typed `patcher` is silently ignored, unlike `cheats`

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:499-505`
**Issue:** the `patcher` branch matches only `True`/`False`. `{"patcher": "true"}` with any other field present falls through and is dropped without an error; alone, it hits the generic 400 at line 542 whose text ("Нужно поле username, token, hwid, proxy, wireguard или plugins") does not mention `patcher` at all. `cheats` next door does throw an explicit 400 for a non-array — the two new fields behave differently for the same class of mistake.
**Fix:** `var hasPatcher = … TryGetProperty("patcher", out var pv); if (hasPatcher && pv.ValueKind is not (True or False)) throw new ApiException(400, "bad_request", "Поле patcher должно быть true или false.");` and extend the line-542 message to include `patcher`, `cheats` and `groups`.

### WR-08: `cheats` PATCH accepts anything — no existence check, no cap, `;` splits in env

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:506-521`
**Issue:** ids are trimmed and de-duplicated but never checked against the catalog, so unknown ids travel into `WIZARD_CHEATS` and die one by one in the child's log. Unlike `plugins` (line 494) there is no count cap. And because the env is `';'`-joined and split again (`LoaderHost.cs:163-164`), an id containing `;` becomes two ids, neither of which resolves.
**Fix:** cap at a sane number (the `plugins` 32 is a fine precedent), reject ids containing `;`, and either filter unknown ids out at PATCH time or return the resolved count so the UI can show it.

### WR-09: `EnabledCheats` puts unpinned ids into the env, so progress over-reports

**File:** `src/Wizard.Launcher.Core/LaunchPlan.cs:127-128`, `Sessions.cs:619-622`
**Issue:** the filter is "id exists in the folder", not "id is pinned". An unpinned cheat is announced as enabled, counted in `Читы: N`, and then dropped by the loader as `unpinned`. Until P2's `/patcher/pin` exists, a file the user just dropped in and toggled can never load, and the progress line claims it did.
**Fix:** intersect with `catalog.Load().Pins` in `EnabledCheats` (after CR-02 makes an empty pin map meaningful), or at least report both numbers (`Читы: N, из них M без эталона`).

### WR-10: Pins are never pruned; a reused slug inherits a stale pin

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:170-176`
**Issue:** `Prune` drops vanished *enabled* ids but keeps their pins forever. Delete `alpha.dll`, later drop a different `alpha.dll` in → the old pin still applies → permanent `integrity mismatch` with no re-pin path in P1. The dictionary also grows without bound.
**Fix:** prune pins in `Prune` alongside `enabled` (safe: the pin is re-established by the migration only when the file is missing/v1), or mark stale pins in the UI in P2.

### WR-11: `Patcher` is documented as the HWID switch but only mutes cheats

**File:** `src/Wizard.Launcher.Core/Models.cs:73`
**Issue:** the comment reads "Патч HWID и читы: включено по умолчанию, выключается только профилем", but `Patcher = false` changes nothing about HWID: `HwidPatch.Apply` and `ROBUST_AUTH_ALLOW_HWID=1` still run unconditionally (`LaunchPlan.cs:54-56`, `LoaderHost.cs:127-148`). A user who turns "Патчер" off to get a clean launch still gets a patched window, and `WIZARD_HWID` still goes out.
**Fix:** either reword to "читы профиля" and keep the HWID patch unconditional, or make `Patcher=false` also skip `WIZARD_HWID`/`ROBUST_AUTH_ALLOW_HWID` — and say which in the plan.

### WR-12: Tests now touch the real `%LOCALAPPDATA%`

**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs:1779,1795,1857,1864`
**Issue:** those four `LaunchPlan.Build` calls pass no catalog, so they construct `CheatPaths.Catalog()` and read/write `%LOCALAPPDATA%\WizardLauncher\patcher.json` (via the `Load()` migration in WR-05) — precisely what the 1.3 injection point was added to avoid. Results are machine-dependent and the suite now has a filesystem side effect outside the test directory.
**Fix:** pass a temp `CheatCatalog` in those four tests, or default `EnabledCheats` to skip the catalog when `profile.Cheats` is null.

## Info

### IN-01: `CheatEntry.Contract` / `MinEngine` are dead

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:22-23,254-260`
**Issue:** the sidecar record grew these two fields per 1.1, but the writer always emits `null` and no consumer reads them — `CheatEntry.Contract`/`MinEngine` only reach the JSON of `/v1/patcher/dlls`, where nothing uses them. A stale v1 sidecar is reused verbatim, so the "passport" (`sha256`, `version` too) is frozen at whatever the file looked like when the sidecar was first written and never refreshed.
**Fix:** populate `contract`/`minEngine` when the DLL is first seen, or drop the fields until something reads them; refresh `sha256`/`version` when they are `null`.

### IN-02: `Loader_rejects_path_traversal_id` asserts two indistinguishable cases at once

**File:** `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs:87-98`
**Issue:** `Load("..\\evil.dll", evil)` passes a relative path *and* an absolute path, then asserts only "nothing loaded". Both fail for the same reason (neither is an id), so the test cannot tell you which invariant broke. It does discriminate against the old `Path.Combine(root, id)` implementation, so it is not vacuous — just coarse.
**Fix:** split it, or assert the log line per id (`..\evil.dll: нет файла`).

### IN-03: `CheatLoaderTests.NewCatalog()` is a trivial alias

**File:** `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs:39`
**Issue:** `NewCatalog()` returns the shared `_catalog`; the indirection survived the refactor and now reads as if a fresh catalog were built per call.
**Fix:** call `_catalog` directly.

### IN-04: Stale comment at the call site

**File:** `src/Wizard.Launcher.Core/LoaderHost.cs:162`
**Issue:** "из папки cheats по именам файлов" — the env now carries ids and the resolver owns the mapping.
**Fix:** "по id через каталог".

### IN-05: Progress line is overwritten immediately, and says "выключены" for "not found"

**File:** `src/Wizard.Launcher.Core/Sessions.cs:621-622`
**Issue:** `StartAsync` takes a progress callback that overwrites the same slot right after, so `Читы: N` is usually invisible; and when all ids were filtered out as unknown the line reads "Читы: выключены", which is wrong for a profile that does have cheats selected.
**Fix:** fold the count into the persistent session summary in P3, or reword to "Читы: нет подходящих".

---

_Reviewed: 2026-11-07_
_Reviewer: gsd-code-reviewer (DeepSeek V4.1 Flash, adversarial pass)_
_Depth: deep_
