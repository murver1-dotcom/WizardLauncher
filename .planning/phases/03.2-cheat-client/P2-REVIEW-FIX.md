---
phase: 03.2-cheat-client / P2
fixed_at: 2026-11-08T05:45:00Z
review_path: .planning/phases/03.2-cheat-client/P2-REVIEW.md
iteration: 1
findings_in_scope: 10
fixed: 10
skipped: 0
status: all_fixed
---

# Phase 03.2 / P2: Code Review Fix Report

**Fixed at:** 2026-11-08
**Source review:** `.planning/phases/03.2-cheat-client/P2-REVIEW.md`
**Iteration:** 1

**Summary:**
- Findings in scope: 10 (2 critical, 8 warning)
- Fixed: 10
- Skipped: 0

Baseline before fixes: `dotnet build` 0 errors / 2 pre-existing warnings, `dotnet test` 295 green.
Final: `dotnet build` 0 errors / the same 2 pre-existing warnings, `dotnet test` **306 green** (11 new tests).

## Fixed Issues

### CR-01: The "Патч" switch claims to gate HWID; it gates only cheats

**Files modified:** `src/Wizard.Launcher.Core/LaunchPlan.cs`, `src/Wizard.Launcher.Core/LoaderHost.cs`, `src/Wizard.Launcher.Core/Models.cs`, `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Commit:** `c3709a4`
**Applied fix:** Chose the code path. `LaunchPlan` now always emits `WIZARD_PATCH` (`"1"`/`"0"`) and only emits `WIZARD_HWID` / `ROBUST_AUTH_ALLOW_HWID` when `profile.Patcher` is on; the HWID presence/format validation is skipped for patcher-off profiles. `LoaderHost` gained `PatchStage`, which skips `HwidPatch.Apply` for `WIZARD_PATCH=0` and keeps the fail-closed exit code 5 for patcher-on incomplete results. Models/loader comments corrected. Tests: `Launch_plan_patcher_off_sets_patch_env`, `Launch_plan_patcher_on_sets_patch_env`, `Loader_skips_hwid_patch_when_profile_disabled` (the window keeps going with a patcher-less assembly), `Loader_fails_closed_when_patch_is_on_but_incomplete`. The UI copy was already exact once the code was gated.

### CR-02: `pin` and `master` lose each other's writes

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`, `src/Wizard.Launcher.Core/LauncherServer.cs`, `src/Wizard.Launcher.App/wwwroot/app.js`, `tests/Wizard.Launcher.Tests/CheatCatalogTests.cs`
**Commit:** `5b7e646`
**Applied fix:** Added `CheatCatalog.Update(mutate)` / `Update(mutate, out saved)` which load-mutate-save under `_lock`. No handler does `Load()` + `TrySave()` itself any more: pin resolves, pins and saves in one critical section; master, select and (until removal) enabled go through `Update`. Test `Concurrent_pin_and_master_toggle_do_not_lose_updates` runs 20 rounds of a parallel pin + master-off and asserts both survive every round.

### WR-01: `pin` answers 500 instead of 404 when the file vanishes between `Find` and `Pin`

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs`
**Commit:** `5b7e646` (same handler as CR-02, hence the same commit)
**Applied fix:** The pin is read back defensively — if `Pins` has no entry for the id, the handler throws `404 not_found` ("Файл исчез из папки читов.") instead of `pinned.Pins![id]` throwing `KeyNotFoundException`.

### WR-02: Both writers return success even when the settings file was not written

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs`, `src/Wizard.Launcher.App/wwwroot/app.js`
**Commit:** `5b7e646` (same handlers, hence the same commit)
**Applied fix:** `saved` from `TrySave` now travels in the `pin` and `master` responses (and in `select` for symmetry); the tab checks `next.saved === false` and toasts "Не сохранено: файл настроек недоступен." instead of success.

### WR-03: The tab's only read 500s when the cheats folder is replaced by a file

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs`, `src/Wizard.Launcher.App/wwwroot/app.js`, `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Commit:** `3f895f2`
**Applied fix:** `PatcherDllsAsync` catches `IOException`/`UnauthorizedAccessException`/`ArgumentException` and answers `200` with empty entries, `master: true` and a `broken` message; `GET /patcher/master` got the same guard. The tab renders "Папка читов недоступна: …" and the footer stops claiming the folder is empty. Test: `Dlls_reports_broken_folder_instead_of_500`.

### WR-04: A cheat that is enabled *and* `changed` can never be turned off

**File:** `src/Wizard.Launcher.App/wwwroot/app.js`
**Commit:** `8993f2e`
**Applied fix:** `blocked` now only applies to switching on: `!entry || (entry.state !== "ok" && !on())`. The title explains the off-direction ("включить снова без эталона нельзя").

### WR-05: A failed `/patcher/select` leaves the picker and the toggle describing different files

**File:** `src/Wizard.Launcher.App/wwwroot/app.js`
**Commit:** `b91b3b4`
**Applied fix:** The catch reverts `select.value` to `data.selected || data.entries[0].id` — exactly the value the bound `entry`, the toggle and the details were built for.

### WR-06: The new tests cover only the happy paths

**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Commit:** `db45b17`
**Applied fix:** Added `Pin_unknown_id_returns_404` (unknown id and non-string id), `Pin_without_body_returns_400`, `Master_wrong_type_returns_400` (all asserting status **and** error code) and `Pin_returns_hash_of_the_file_it_pinned` (asserts `id`, the real file hash and `saved`).

### WR-07: The removed `checkIntegrity` left no web-asset check

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs`, `src/Wizard.Launcher.App/wwwroot/app.js`, `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Commit:** `2d6330b`
**Applied fix:** Took the smaller option: `GET /v1/health` gained `webAssets: { ok, missing }` computed with `File.Exists` over the six required assets. The patcher tab performs one `GET /health` next to its `GET /dlls` and renders a warning line listing missing files; no localStorage and no persistent patcher cache — the list rides on the fetched response object. Test: `Health_reports_missing_web_assets`.

### WR-08 / IN-01: `Scan()` default and the duplicated integrity rule; dead `/v1/patcher/enabled`

**Files modified:** `src/Wizard.Launcher.Core/CheatCatalog.cs`, `src/Wizard.Launcher.Core/LaunchPlan.cs`, `src/Wizard.Launcher.Core/LauncherServer.cs`
**Commit:** `4314743`
**Applied fix:** Removed `POST /v1/patcher/enabled` and its handler — no client and no test used it (the tab PATCHes the profile), so it only wrote the ignored global list; the commit body says so. `Scan()`'s `pins = null` default now documents that every entry is then `unpinned` and who must pass pins. `LaunchPlan.EnabledCheats` passes `settings.Pins` and reads `entry.State != "ok"`, deleting its hand-written copy of `StateOf`.

### IN-03: Details and integrity chip render above the picker

**File:** `src/Wizard.Launcher.App/wwwroot/app.js`
**Commit:** `ed76cee`
**Applied fix:** `row` is appended to the box right after creation, so the details line and the integrity chip (appended later) land under the picker they describe.

## Skipped Issues

None.

---

_Fixed: 2026-11-08_
_Fixer: gsd-code-fixer_
_Iteration: 1_
