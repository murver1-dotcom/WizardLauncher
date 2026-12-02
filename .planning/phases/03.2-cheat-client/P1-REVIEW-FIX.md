---
phase: 03.2-cheat-client / P1
fixed_at: 2026-11-07T00:00:00Z
review_path: .planning/phases/03.2-cheat-client/P1-REVIEW.md
iteration: 1
findings_in_scope: 20
fixed: 20
skipped: 0
status: all_fixed
---

# Phase 03.2 / P1: Code Review Fix Report

**Fixed at:** 2026-11-07
**Source review:** `.planning/phases/03.2-cheat-client/P1-REVIEW.md`
**Iteration:** 1

**Summary:**
- Findings in scope: 20
- Fixed: 20
- Skipped: 0

Baseline was 273 tests, 0 build errors, 2 pre-existing nullable warnings. Final state is
289 tests green, 0 build errors, the same 2 pre-existing warnings, no test weakened or removed.

## Fixed Issues

### CR-01: Any `IOException` in the new pre-checks aborts the entire launch

**Files modified:** `src/Wizard.Launcher.Core/CheatLoader.cs`, `src/Wizard.Launcher.Core/LaunchPlan.cs`, `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs`
**Commit:** 9ff6a08
**Applied fix:** The settings read and the whole per-id body (resolve → exists → pin → hash) are wrapped so `IOException`/`UnauthorizedAccessException`/`ArgumentException`/`NotSupportedException`/`SecurityException` degrade to a logged per-cheat skip. `LaunchPlan.EnabledCheats` wraps `Load`/`Scan` the same way and returns `[]`, so `Build` cannot die on a broken folder. New test deletes the cheats folder, writes a file in its place, and asserts an empty result, an `error` log line for the id, and a plan that still builds with `WIZARD_CHEATS == ""`.

### CR-02: A corrupt or `pins: {}` `patcher.json` silently re-pins everything and overwrites itself

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`, `src/Wizard.Launcher.Core/LoaderHost.cs`, `tests/Wizard.Launcher.Tests/PatcherSchemaTests.cs`, `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs`
**Commit:** 8cf4a54
**Applied fix:** `Load` now separates "missing" from "unreadable". Only a missing file or a v1 file pins on read and rewrites; a v2 file keeps exactly its pins including an empty map; an unreadable file yields no pins, is not overwritten, gets a `patcher.json не читается` log line and a `.bak` copy. `CheatCatalog` gained a `Log` hook wired to `patcher.log` in `LoaderHost`. Tests: corrupt file + swapped dll stays `unpinned` (catalog and loader level) with the corrupt bytes untouched; `pins: {}` keeps everything unpinned without a rewrite; v1 still migrates and is rewritten as v2.
**Status:** fixed — requires human verification (state-machine semantics).

### CR-03: Existing installs lose every cheat, with no migration and no signal

**Files modified:** `src/Wizard.Launcher.Core/Models.cs`, `src/Wizard.Launcher.Core/ProfileStore.cs`, `src/Wizard.Launcher.Core/LauncherServer.cs`, `tests/Wizard.Launcher.Tests/PatcherSchemaTests.cs`
**Commit:** 9e72623
**Applied fix:** `StoreModel.CheatsMigrated` (missing = false) plus a `BackfillCheats` store migration that derives the catalog from the store directory, copies the pruned global list into every patcher-enabled profile with no cheats, sets the marker unconditionally and rides the existing migration save with `.bak` (also re-applied after a failed-save rollback, and preserved by `CloneModel`). Test: legacy `patcher.json` enabled list fills patcher-enabled profiles, a `Patcher = false` profile is skipped, and a second start after the user cleared the list does not re-add it. `/v1/patcher/enabled` and `/v1/patcher/select` now return `decidesLaunch: false` plus a note, with matching comments, so the file's loss of authority is visible.
**Status:** fixed — requires human verification (state-machine semantics).

### WR-01 / WR-02 / WR-03: containment, links and id case policy

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`, `src/Wizard.Launcher.Core/LaunchPlan.cs`, `tests/Wizard.Launcher.Tests/CheatCatalogTests.cs`
**Commit:** 3dbac96
**Applied fix:** `Path.TrimEndingDirectorySeparator` before appending the separator so a trailing-separator folder no longer nulls every resolve; a symlink/junction is resolved to its final target before the prefix test, so a link leaving the folder fails the boundary instead of being loaded from outside (broken links fall back to the literal path). `Find`/`Pin`/`Prune` and the pins dictionaries all use `OrdinalIgnoreCase`, matching the root check. Tests cover the trailing separator folder and case-insensitive find/resolve/pin.

### WR-04: Duplicate ids collapse two files onto one pin

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`, `tests/Wizard.Launcher.Tests/CheatCatalogTests.cs`
**Commit:** 34a3c9c
**Applied fix:** Files are enumerated in name order so the outcome is deterministic; the first file keeps the id, a collision gets a `-2`, `-3`… suffix plus a log line. Two files can no longer share one pin or one toggle. Test asserts the suffix, the order and the log.

### WR-05: `Load()` writes on read, from three concurrent contexts, through one fixed `.tmp`

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`, `src/Wizard.Launcher.Core/LauncherServer.cs`, `tests/Wizard.Launcher.Tests/CheatCatalogTests.cs`
**Commits:** 2cefea7, 0d449fb
**Applied fix:** The migration write runs under a per-settings-file named mutex (5 s timeout, abandoned gate treated as acquired), each write uses its own GUID temp name, a losing rename is retried three times with a short pause, and orphaned temps are cleaned in `finally`. `TrySave` is public and used by both patcher endpoints so a locked file cannot 500 a toggle. Test hammers 24 parallel `Load`/`Save` calls across two catalog instances and asserts no exception.

### WR-06 / WR-07: PATCH fall-through and wrong-typed `patcher`

**Files modified:** `src/Wizard.Launcher.Core/LauncherServer.cs`, `tests/Wizard.Launcher.Tests/PluginTests.cs`
**Commit:** 8d73e0c
**Applied fix:** `hasPatcher`/`hasCheats`/`hasGroups` are hoisted next to `hasPlugins` with explicit type validation (400 for a non-bool `patcher`, a non-array `cheats`/`groups`) and applied in the fall-through section with the other fields, so `{username, patcher, cheats}` applies all three. Only `egress`/`plugins` still short-circuit. The empty-body message now lists the real field names. Test asserts all three fields land plus 400 on `"patcher": "true"`.

### WR-08: `cheats` PATCH accepts anything

**Files modified:** `src/Wizard.Launcher.Core/LauncherServer.cs`, `src/Wizard.Launcher.Core/ProfileStore.cs`, `src/Wizard.Launcher.Core/LauncherHost.cs`, `tests/Wizard.Launcher.Tests/PluginTests.cs`
**Commit:** a893ca3
**Applied fix:** Ids containing `;` are rejected (they would split in `WIZARD_CHEATS`), the list is capped at 32 like plugins, and unknown ids are rejected against the catalog. The server now holds the store's catalog (`ProfileStore.Cheats`) instead of building a fresh `CheatPaths.Catalog()` per request, which also makes the endpoints testable against a temp directory. Test covers all three rejections.

### WR-09 / WR-10 / WR-11: env must match the load, prune stale pins, `Patcher` comment

**Files modified:** `src/Wizard.Launcher.Core/LaunchPlan.cs`, `src/Wizard.Launcher.Core/CheatCatalog.cs`, `src/Wizard.Launcher.Core/Models.cs`, `tests/Wizard.Launcher.Tests/PatcherLaunchTests.cs`, `tests/Wizard.Launcher.Tests/CheatCatalogTests.cs`
**Commit:** 7dd94ec
**Applied fix:** `EnabledCheats` only emits an id whose file exists, is pinned and whose scanned hash still matches the pin — so `Читы: N` equals what the loader will take. `Prune` also drops pins of vanished ids, so a reused slug cannot inherit a stale baseline. The `Patcher` comment now says it mutes profile cheats and that the HWID patch is unconditional. Tests cover the unpinned and mismatched drop plus pin pruning.
**Status:** fixed — requires human verification (behavioural semantics).

### WR-12: Tests now touch the real `%LOCALAPPDATA%`

**Files modified:** `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Commit:** 6222820
**Applied fix:** A `TempCheatCatalog()` helper and all four offending `LaunchPlan.Build` calls pass it.

### IN-01: `CheatEntry.Contract` / `MinEngine` are dead

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`
**Commit:** 6e5ad44
**Applied fix:** The record's doc comment states that both fields are filled empty on purpose and are consumed by the 6.7 compatibility check.

### IN-02 / IN-03: traversal test too coarse, `NewCatalog` alias

**Files modified:** `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs`
**Commit:** 69f194f
**Applied fix:** The single test is split into relative and absolute cases, each asserting its own `нет файла` log line; `NewCatalog()` is gone and `Load` uses `_catalog`.

### IN-04: Stale comment at the call site

**Files modified:** `src/Wizard.Launcher.Core/LoaderHost.cs`
**Commit:** ba16490
**Applied fix:** Comment now reads "по id через каталог".

### IN-05: Progress line overwritten, wrong wording

**Files modified:** `src/Wizard.Launcher.Core/Sessions.cs`
**Commit:** 6833ec4
**Applied fix:** The cheat note rides along with every launch message and with the final "window launched" line instead of living in a line that is immediately overwritten, and an all-filtered list reads "Читы: нет подходящих" rather than "выключены".

### Follow-up refactor

**Commit:** f832d03 — `SessionManager` uses `_store.Cheats` like the server, and the patcher endpoints compare ids case-insensitively to match the catalog.

---

_Fixed: 2026-11-07_
_Fixer: gsd-code-fixer_
_Iteration: 1_
