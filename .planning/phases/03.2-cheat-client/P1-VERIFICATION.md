---
phase: 03.2-cheat-client / P1
verified: 2026-11-08T04:31:04Z
status: human_needed
score: 15/16 must-haves verified
overrides_applied: 0
findings:
  warning: 4
  info: 4
deferred:
  - truth: "The Patcher tab's `Инжект` toggle changes what the next launch sends (03.2-01-PLAN must-have 3)"
    addressed_in: "P2 — the UI/API slice (items 2.3/2.4/2.5 of `docs/vault/roadmap-review.md`; the code calls it P2.1)"
    evidence: "`LauncherServer.cs:882,906` comments: «запуск читает profile.Cheats (API переедет в P2.1)»; the endpoints already answer `decidesLaunch: false` + a note, and `app.js` ignores both."
  - truth: "A cheat can be re-pinned after its file legitimately changes"
    addressed_in: "not scheduled — P2's four routes are dlls/select/enabled/open-folder, no `/patcher/pin`"
    evidence: "`CheatCatalog.Pin` has no caller outside tests; `P1-REVIEW.md:228` already flagged the missing route."
human_verification:
  - test: "On a machine with symlink rights (Developer Mode): put `alpha.dll` outside the cheats folder, create `cheats\\linked.dll` as a file symlink to it, then launch with `alpha` selected."
    expected: "The loader logs `cheat alpha: нет файла` and the launch proceeds; the external file is not loaded."
    why_human: "This box has no SeCreateSymbolicLinkPrivilege — `File.CreateSymbolicLink` throws, so the branch could not be exercised."
  - test: "Same machine: create `cheats\\linked.dll` as a symlink to `cheats\\real.dll` (inside the folder)."
    expected: "It resolves and loads; `Resolve` returns the real path, not null."
    why_human: "Same privilege block."
  - test: "Open the Патчер tab with one cheat selected, flip `Инжект` off, then launch."
    expected: "The cheat still loads (the profile decides); the tab currently shows no hint that the toggle is inert."
    why_human: "Runtime UI behaviour; the API's `decidesLaunch`/`note` are ignored by `app.js`."
  - test: "Hand-edit `%LOCALAPPDATA%\\WizardLauncher\\patcher.json` to `\"master\": false` and launch."
    expected: "No cheat is injected although `profile.Cheats` is non-empty; the window still starts."
    why_human: "No endpoint or control writes `master`, so it can only be set by hand."
---

# Phase 03.2 / P1 Verification Report

**Phase goal (P1):** cheat selection lives in the profile and actually loads; the hash is checked before injection; the global file no longer decides the selection, it only mutes everything.

**Verified:** 2026-11-08T04:31:04Z
**Status:** human_needed — goal achieved, one containment branch not runtime-provable here, four warnings
**Re-verification:** No — initial verification

## Verdict

The goal is met. Selection is per profile, it reaches the loader as ids, the loader resolves ids through the catalog, and a hash gate sits between resolution and `LoadFromAssemblyPath`. The global `patcher.json` is now only a mute switch plus the pin store: toggling its `enabled` array changes nothing about a launch (measured, not read off the code).

Two things are true at the same time and must not be confused:

1. **The launch path is honest and fail-closed.** Every new pre-check degrades to a logged per-cheat skip; nothing on it can abort the window.
2. **The surface still lies.** The Патчер tab keeps writing `patcher.json` and keeps rendering its `enabled` array as the switch state. Until P2 rewires the tab, the toggle is cosmetic — see *P2 dependency* below.

## Observable Truths

| # | Truth | Status | Evidence |
|---|-------|--------|----------|
| 1 | `Profile.Patcher` defaults to `true` | ✓ VERIFIED | `Models.cs:74`; `PatcherSchemaTests.Patcher_defaults_true` |
| 2 | `Patcher`/`Cheats` survive a store round-trip and are cloned/copied | ✓ VERIFIED | `ProfileStore.cs:669-670,695-696` (Clone/CopyOnto); `PatcherSchemaTests.Cheats_round_trip` reopens the store and reads both back |
| 3 | Both fields appear in `Public`/`Detail` and are patchable | ✓ VERIFIED | `ProfileStore.cs:596-597,626-627`; PATCH at `LauncherServer.cs:475-486,537-567`; `PluginTests.Patch_applies_several_fields…` |
| 4 | `WIZARD_CHEATS` is built from `profile.Cheats` | ✓ VERIFIED | `LaunchPlan.cs:66,120-153`; `PatcherLaunchTests.LaunchPlan_uses_profile_cheats` |
| 5 | Master off empties it | ✓ VERIFIED | `LaunchPlan.cs:129-130`; `PatcherLaunchTests.LaunchPlan_master_off_empties_env` |
| 6 | `Patcher = false` empties it | ✓ VERIFIED | `LaunchPlan.cs:122`; `PatcherLaunchTests.LaunchPlan_without_patcher_sends_empty_list` |
| 7 | A vanished id is dropped from the env | ✓ VERIFIED | `LaunchPlan.cs:141-144`; `PatcherLaunchTests.LaunchPlan_drops_vanished_cheat` |
| 8 | The loader resolves an id to a file, and an id is not a file name | ✓ VERIFIED | `CheatLoader.cs:61` → `CheatCatalog.Resolve`; `CheatLoaderTests.Loader_resolves_id_when_file_name_differs`, `…rejects_relative_path_id`, `…rejects_absolute_path_id` |
| 9 | Containment survives a folder path with a trailing separator | ✓ VERIFIED | `CheatCatalog.cs:306` uses `TrimEndingDirectorySeparator`; `CheatCatalogTests.Resolve_works_with_trailing_separator_folder` |
| 10 | Containment rejects a link that leaves the folder | ? UNCERTAIN | `CheatCatalog.cs:309-320` resolves the final target before the prefix test — correct by construction, but this box cannot create a symlink (see human item 1). A junction **at** the cheats root resolves fine (measured). |
| 11 | A hash mismatch skips the cheat and logs it | ✓ VERIFIED | `CheatLoader.cs:76-80`; `CheatLoaderTests.Loader_skips_mismatched_hash` |
| 12 | An unpinned cheat skips and logs it | ✓ VERIFIED | `CheatLoader.cs:69-73`; `CheatLoaderTests.Loader_unpinned_file_is_skipped` |
| 13 | One bad cheat stops neither the others nor the launch | ✓ VERIFIED | `CheatLoader.cs:84-88` + per-file catch in `LoadFiles`; `CheatLoaderTests.Loader_failure_of_one_cheat_does_not_stop_others`, `Load_BrokenFile_IsLoggedAndSkipped` |
| 14 | The launch survives a folder-replaced-by-file, an unreadable `patcher.json`, and a file vanishing mid-flight | ✓ VERIFIED | `LaunchPlan.cs:155-159`, `CheatLoader.cs:43-52,84-88`; `CheatLoaderTests.Load_and_plan_survive_folder_replaced_by_file`, `Loader_corrupt_settings_does_not_trust_swapped_file`, `Loader_missing_file_reaches_progress`; re-measured: unreadable settings → plan builds with `WIZARD_CHEATS=""`, loader logs `unpinned`, no throw |
| 15 | The global `enabled` list is migrated into profiles once and never decides again | ✓ VERIFIED | `ProfileStore.cs:792-820` (one-shot `CheatsMigrated`), `LaunchPlan.EnabledCheats` never reads `settings.Enabled`; `PatcherSchemaTests.Global_enabled_is_migrated_once_and_not_re_added_after_clearing`; re-measured: removing/adding/emptying the global list leaves the env at `alpha` |
| 16 | An old store and an old `patcher.json` still work | ✓ VERIFIED | `PatcherSchemaTests.Old_store_without_patcher_loads_enabled` (missing field ⇒ `Patcher = true`, `Cheats = null`), `Settings_v1_pins_current_hashes_on_read`, `Settings_v1_is_rewritten_as_v2` |

**Score:** 15/16 verified, 1 uncertain, 0 failed.

## P2 dependency (explicit)

The UI is **not** rewired and still reads and writes the global list. There is no P2 plan file in this phase directory yet — the seven `03.2-0N-PLAN.md` files predate the P1/P2 re-slice — so this is tracked against the vault roadmap review, not against a plan:

- `app.js:601` derives the switch state from `data.enabled`, `:611` posts to `/patcher/enabled`, `:619` toasts from `next.enabled`. Neither `decidesLaunch` nor `note` (`LauncherServer.cs:900-901,939-940`) is read.
- Consequence today: for a migrated user whose `profile.Cheats` holds `alpha`, flipping the switch off leaves `alpha` injected. Measured, not inferred.
- The `/patcher/select` and `/patcher/enabled` endpoints are honest in their own body but have no effect on a launch; `LauncherServer.cs:882,906` says so in comments.
- This is also why `03.2-01-PLAN.md` must-have 3 ("enabled files are injected into the next launch") reads as unmet right now — the toggle persists but no longer decides.
- No `/patcher/pin` route exists in P1 **or** in the planned P2 routes (dlls/select/enabled/open-folder). `CheatCatalog.Pin` has no non-test caller, so "unpinned" and "mismatch" are dead ends a user cannot clear from the app.

## Required Artifacts

| Artifact | Expected | Status | Details |
|---|---|---|---|
| `src/Wizard.Launcher.Core/Models.cs` | `Patcher` (default true), `Cheats`, `CheatsMigrated` | ✓ VERIFIED | 74, 76, 124; comment states HWID patch stays unconditional |
| `src/Wizard.Launcher.Core/ProfileStore.cs` | clone/copy, DTO fields, one-shot migration | ✓ VERIFIED | 596-597, 626-627, 669-670, 695-696, 792-820 |
| `src/Wizard.Launcher.Core/LaunchPlan.cs` | env from profile, master mute, fail-open | ✓ VERIFIED | 63-66, 120-159 |
| `src/Wizard.Launcher.Core/CheatCatalog.cs` | id→path, containment, pins state machine | ⚠️ WARNING | 299-321 correct; pin pruning interacts badly with a locked file (W-2) |
| `src/Wizard.Launcher.Core/CheatLoader.cs` | per-id guard, hash gate before load | ✓ VERIFIED | 43-89 |
| `src/Wizard.Launcher.Core/LoaderHost.cs` | env → catalog → loader | ✓ VERIFIED | 162-168 |
| `src/Wizard.Launcher.Core/LauncherServer.cs` | PATCH fields, patcher routes | ✓ VERIFIED | 475-486, 537-567, 866-958 |

## Key Link Verification

| From | To | Via | Status | Details |
|---|---|---|---|---|
| `LaunchPlan.EnabledCheats` | `CheatCatalog.Load/Scan` | pins + hash re-check | ✓ WIRED | env equals what the loader will take |
| `Sessions.cs:618` | `_store.Cheats` | catalog instance | ✓ WIRED | store dir == `%LOCALAPPDATA%\WizardLauncher` in production (`LauncherHost.cs:23`) |
| `LoaderHost.cs:163-167` | `CheatLoader.Load` | `WIZARD_CHEATS` split on `;` | ✓ WIRED | `;` rejected at PATCH (`LauncherServer.cs:553`) |
| `CheatLoader.Load` | `AssemblyLoadContext.LoadFromAssemblyPath` | after pin + hash | ✓ WIRED | `CheatLoader.cs:76-82,111` |
| `app.js` toggle | `/patcher/enabled` | POST | ⚠️ PARTIAL | writes `patcher.json`, no launch effect (P2) |

## Data-Flow Trace (Level 4)

| Artifact | Data Variable | Source | Produces Real Data | Status |
|---|---|---|---|---|
| `LaunchPlan.Environment["WIZARD_CHEATS"]` | cheat ids | `profile.Cheats` ∩ scan ∩ pins ∩ hash | Yes | ✓ FLOWING |
| `CheatLoader.paths` | resolved files | `catalog.Resolve(id)` | Yes | ✓ FLOWING |
| Патчер tab `data.enabled` | enabled ids | `GET /patcher/dlls` → `patcher.json` | Yes, but the wrong source | ⚠️ STATIC for the launch |

## Behavioral Spot-Checks

Harness written, run, then removed (`ZZScratchVerifyTests`, 8 cases, 7 green).

| Behavior | Command | Result | Status |
|---|---|---|---|
| Global `enabled` edits never change the env | plan built with `alpha` selected while the global list was `[alpha,beta]`, `[beta]`, `[alpha,beta]`, `[]` | always `alpha` | ✓ PASS |
| Unreadable `patcher.json` at launch | locked with `FileShare.None` + corrupt file | plan builds, `WIZARD_CHEATS=""`, loader logs `unpinned`, no throw | ✓ PASS |
| Junction **at** the cheats root | `mklink /J cheats real-cheats` | resolves to the in-folder path | ✓ PASS |
| Junction **inside** cheats | `mklink /J cheats\linked outside`, also `cheats\linked.dll` | scan sees **nothing** | ℹ️ observed |
| Cheats folder at a drive root | `TrimEndingDirectorySeparator("C:\")` → `C:\`, prefix becomes `C:\\` | `C:\x.dll` does not match | ℹ️ observed |
| File symlink in / out of the folder | `File.CreateSymbolicLink` | `IOException: клиент не обладает требуемыми правами` | ? SKIP |

## Build and Tests

- `dotnet build Wizard.Launcher.slnx` — **0 errors**, 2 warnings, both pre-existing (`ContentCache.cs:140`, `LoaderHost.cs:202`).
- `dotnet test tests/Wizard.Launcher.Tests` — **289 passed, 0 failed, 0 skipped** (48 s). Baseline before P1 was 273; the 16 added tests are real, none weakened.

## Anti-Patterns / Findings

| # | File | Line | Pattern | Severity | Impact |
|---|---|---|---|---|---|
| W-1 | `wwwroot/app.js` | 601, 611-619 | tab state from the global `enabled`, `decidesLaunch` ignored | ⚠️ Warning | the toggle lies until P2; a migrated user cannot turn a cheat off from the UI |
| W-2 | `CheatCatalog.cs` | 274-284 + `LauncherServer.cs:922-934` | `Prune` drops pins of ids missing from the current scan, and the pruned result is saved by the toggle routes | ⚠️ Warning | a file locked for a moment (game running, AV) loses its pin permanently; measured: pins empty after the lock is released, and no re-pin route exists |
| W-3 | `CheatCatalog.cs` | 309-320 | link branch unexecuted here | ⚠️ Warning | containment against symlinks rests on code review only |
| W-4 | `CheatCatalog.cs:37` + `LaunchPlan.cs:129` | — | `master` honoured but no endpoint/UI writes it | ⚠️ Warning | "mutes everything" is only reachable by hand-editing JSON |
| I-1 | `CheatCatalog.cs` | 78 | junction directories are invisible to `EnumerateFiles(TopDirectoryOnly)` | ℹ️ Info | a junctioned cheat folder yields no entries at all (safe, surprising) |
| I-2 | `CheatCatalog.cs` | 306 | `C:\` + separator ⇒ `C:\\` | ℹ️ Info | a drive-root cheats folder resolves nothing; production path is unaffected |
| I-3 | `LauncherTests.cs` | 1768-1772 | `TempCheatCatalog` never deletes its temp dir | ℹ️ Info | temp-dir litter in tests |
| I-4 | `.planning/REQUIREMENTS.md` | — | no `CL-01..06` text; only `PATCH-01` exists | ℹ️ Info | plan-level requirement ids cannot be cross-referenced |

No `TBD`/`FIXME`/`XXX` in any file touched by this phase.

## Requirements Coverage

| Requirement | Source Plan | Description | Status | Evidence |
|---|---|---|---|---|
| PATCH-01 | ROADMAP 3.2 | "Patcher enable is stored per profile and influences launch; integrity endpoint returns real file hash results" | ✓ SATISFIED | `Profile.Patcher`, `EnabledCheats`, `/patcher/dlls` returns scanned `sha256` |
| CL-01 | 03.2-01 | no text in REQUIREMENTS.md | ? NEEDS HUMAN | wording exists only in ROADMAP's `[CL-01..CL-06]` list |

## Human Verification Required

1. **Symlink escape** — `alpha.dll` outside the folder, `cheats\linked.dll` → it, launch with `alpha` selected.
   *Expected:* `cheat alpha: нет файла`, window still starts, external file not loaded.
2. **Symlink inside** — `cheats\linked.dll` → `cheats\real.dll`.
   *Expected:* resolves and loads.
3. **Tab toggle vs launch** — flip `Инжект` off, launch.
   *Expected:* the cheat still loads; the tab currently gives no hint.
4. **Master mute** — set `"master": false` by hand, launch.
   *Expected:* nothing injected, window starts.

## Gaps Summary

No blocker. The three goal clauses hold in code and in tests: selection is profile-owned and reaches the loader; the hash gate precedes `LoadFromAssemblyPath` and fails closed with a reason in `patcher.log`; the global file is a mute switch plus pin store, and its `enabled` array provably no longer affects a launch. The residual work is surface (P2) and one durability defect (W-2) that the phase's own design created by pruning pins on every toggle.

---

_Verified: 2026-11-08T04:31:04Z_
_Verifier: gsd-verifier (DeepSeek V4.1 Flash, adversarial pass)_

## Disposition

- Goal achieved, status closed. W-1 (the tab still reads the global list) and W-4 (no endpoint writes `master`) are P2.1/P2.3 scope by the plan and are handed over, not waived.
- W-2 (a momentarily locked file lost its pin) was fixed after this report: `Prune` now keeps a pin while a file with that id still exists on disk, checked by name and sidecar without opening the DLL. Commit `fix(patcher): keep pins of locked files and fix the root separator` also removed the drive-root separator bug.
- W-3 (symlink escape) is correct by construction and unexecuted on this box; recorded, not closed.
- Tests at closure: 292 green.