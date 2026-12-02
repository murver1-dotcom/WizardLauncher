---
phase: 03.2-cheat-client / P3
fixed_at: 2026-11-08T12:10:00Z
review_path: .planning/phases/03.2-cheat-client/P3-REVIEW.md
iteration: 1
findings_in_scope: 9
fixed: 9
skipped: 0
status: all_fixed
---

# Phase 03.2 / P3: Code Review Fix Report

**Fixed at:** 2026-11-08
**Source review:** `.planning/phases/03.2-cheat-client/P3-REVIEW.md`
**Iteration:** 1

**Summary:**
- Findings in scope: 9 (4 blockers, 5 warnings — the scope named in the dispatch)
- Fixed: 9
- Skipped: 0

Final state: `dotnet build Wizard.Launcher.slnx --no-incremental` → 0 errors, only the 2
pre-existing warnings (`ContentCache.cs:140`, `LoaderHost.cs:258` — same code, line moved);
`dotnet test` → 321/321 green (baseline 312, +9 new); `node --test tests/ui` → 7/7 green;
live Playwright DOM check green.

## Fixed Issues

### BL-01 (CR-01): `cheats` was a content-mount count

**Commit:** `606d52c`
**Files modified:** `src/Wizard.Launcher.Core/CheatLoader.cs`, `src/Wizard.Launcher.Core/LoaderHost.cs`, `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs`
**Status:** fixed
`LoadFiles` now reports how many cheats actually loaded (all three success paths), `Load`
returns `CheatLoadResult` carrying `Mounts` and `Loaded`, and the marker writes `Loaded`.
Tests assert `Loaded == 1` with zero mounts, proving the two counts are separate.

### BL-02 (CR-02): integrity said `ok` while selected cheats were skipped

**Commit:** `7ea459b`
**Files modified:** `src/Wizard.Launcher.Core/CheatLoader.cs`, `src/Wizard.Launcher.Core/LoaderHost.cs`, `src/Wizard.Launcher.Core/Models.cs`, `src/Wizard.Launcher.App/wwwroot/app.js`, `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs`
**Status:** fixed: requires human verification
Every skip (missing file, unpinned, hash mismatch, environment error, load error) is counted
by reason; `integrity` is `ok` only when at least one cheat was requested and none was
skipped. The reason string reaches the marker (`skipped`, `reason`) and the UI appends it.
Tests cover each reason and the changed/ok/skipped derivation.

### BL-03 (CR-04): `skipped` rendered as failure, patch-off indistinguishable from unknown

**Commit:** `30a8835`
**Files modified:** `src/Wizard.Launcher.Core/LoaderHost.cs`, `src/Wizard.Launcher.Core/Models.cs`, `src/Wizard.Launcher.App/wwwroot/app.js`, `tests/Wizard.Launcher.Tests/PatchStatusTests.cs`
**Status:** fixed
The loader writes `hooks: "off"` (not `0/0`) when `WIZARD_PATCH=0`; `skipped` is neutral and
reads "чек пропущен"; `bad` is now `hole || integrity === "changed"`. A marker test round-trips
the off state.

### BL-04 (CR-03): marker keyed on the profile, second window overwrote the first

**Commit:** `7cac5a7`
**Files modified:** `src/Wizard.Launcher.Core/Models.cs`, `src/Wizard.Launcher.Core/LaunchPlan.cs`, `src/Wizard.Launcher.Core/LoaderHost.cs`, `src/Wizard.Launcher.Core/Sessions.cs`, `tests/Wizard.Launcher.Tests/LauncherTests.cs`, `tests/Wizard.Launcher.Tests/EgressTests.cs`
**Status:** fixed: requires human verification
`WIZARD_WINDOW_ID` was added next to the untouched existing keys; `LaunchPlan.WindowId`
carries it through `WithConnectAddress`; the loader writes `patch-status/<windowId>.json`;
`List()` reads by window with a profile-key fallback for older markers. A test launches one
profile on two servers and asserts the two rows keep separate cheats/integrity.

### W5 (WR-02 + WR-03): rotation dropped lines and `loader.log` never rotated

**Commit:** `d0157a4` (follow-up `277b4a3`)
**Files modified:** `src/Wizard.Launcher.Core/SecretMask.cs`, `src/Wizard.Launcher.Core/LoaderHost.cs`, `tests/Wizard.Launcher.Tests/LogTests.cs`
**Status:** fixed
Rotation is isolated from the append: a blocked `Move` still appends without rotation; if the
append also fails the line is retained per path and flushed on the next append. All three
`loader.log` sinks (fail-closed message, unhandled exception, outer catch) now go through the
rotating `LogFile`, with one timestamp format. Tests hold the file to force each branch.
Follow-up adds a `Local\WizardLauncherLog` mutex so two windows cannot interleave rotation.

### W6 (WR-01): `PatchStage`'s partial result was discarded

**Commit:** `106c9d6`
**Files modified:** `src/Wizard.Launcher.Core/LoaderHost.cs`, `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Status:** fixed: requires human verification
Both fail paths write the marker (`<hooked>/<sites>`, `changed`, "HWID не пропатчен");
the test asserts `code.Patch` is non-null and the marker says `0/4`.

### W7 (WR-05 + WR-06): marker failures escaped to exit 3, non-atomic write

**Commit:** `dcbe9d7`
**Files modified:** `src/Wizard.Launcher.Core/Models.cs`, `tests/Wizard.Launcher.Tests/PatchStatusTests.cs`
**Status:** fixed: requires human verification
`Write`/`Read` catch every exception, and `Write` goes through `<path>.tmp` + `File.Move`
(overwrite). `At` is now UTC. Markers older than 30 days are pruned. The test asserts no
`.tmp` survives.

### W8 (WR-08 + WR-10): status line invisible to assistive tech, no DOM assertion

**Commit:** `8d8bb98` (dedupe `0db789d`, docs `3788e6e`)
**Files modified:** `src/Wizard.Launcher.App/wwwroot/patch-status.js` (new), `wwwroot/index.html`, `wwwroot/app.js`, `tests/ui/patch-status.test.mjs` (new), `tests/ui/README.md` (new)
**Status:** fixed
The renderer now sets `role="status"`, `aria-live="polite"`, `aria-atomic="true"` and the
`data-window` anchor (which is read by the test), and the session block gets an accessible
name. `patchStatus`/`renderPatchLine` moved to one module so a real test can drive them:
`node --test tests/ui` asserts the DOM attributes, and the live Playwright check was run
against a served page (documented in `tests/ui/README.md`).

### W9 (WR-09): session tests wrote the marker themselves

**Commit:** `a02dac5`
**Files modified:** `src/Wizard.Launcher.Core/LoaderHost.cs`, `tests/Wizard.Launcher.Tests/LauncherTests.cs`
**Status:** fixed
Marker assembly moved into `LoaderHost.WriteMarker` (used by `Run`, `PatchStage` and the
tests), the two session tests now drive that path, and a new test covers the patch-off launch
end to end through the API.

## Extras picked up on the way

- `5dfabde` — `ProfileStore.Save` used one shared `profiles.enc.tmp`; concurrent first saves
  threw `IOException` and `Concurrent_first_stores_agree_on_one_key` went red. Unique temp
  per save; the test now catches `IOException` as well as `AggregateException` (it awaited a
  task, so the `AggregateException` catch never fired).
- WR-04 — named-mutex serialisation of append/rotate (`277b4a3`), with a parallel-append test.
- WR-07 — stale-marker prune in `Write` (`dcbe9d7`).
- WR-11 — `CheatLoader.LastIntegrity` removed; the summary is returned instead.
- WR-12 — marker timestamp is UTC.

## Not changed

- WR-07's `ProfileStore.Delete` cleanup: with window-keyed markers deletion cannot know the
  window ids, so the 30-day prune covers it.
- IN-01…IN-07 were out of the dispatched scope.

---

_Fixed: 2026-11-08_
_Fixer: gsd-code-fixer_
_Iteration: 1_
