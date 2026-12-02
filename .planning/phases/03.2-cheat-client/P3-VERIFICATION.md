---
phase: 03.2-cheat-client / P3
verified: 2026-11-08T11:35:00Z
status: passed
score: 10/10 truths verified
overrides_applied: 0
re_verification:
  previous_status: gaps_found
  previous_score: 7/10
  gaps_closed:
    - "The window row renders the patch state in the running app"
    - "Two windows on one profile do not collide"
    - "A cheat that vanished before launch is visible as not loaded"
  gaps_remaining: []
  regressions: []
gaps: []
deferred: []
human_verification: []
---

# Phase 03.2 / P3 Verification Report

**Phase Goal:** it is visible what hooked and what did not; logs neither grow without bound nor print the whole HWID.
**Verified:** 2026-11-08T11:35:00Z at HEAD `6a9430f`, clean tree.
**Status:** passed
**Re-verification:** Yes — after `7771602`, `163f282`, `34d50e9`, `ed555d3`.

## Method

Re-verification. The three failed truths were re-run at all four levels, not re-read from the fix
record; the seven that had passed got a regression pass.

Everything below was produced by driving the built app, not by reading the review trail:

- `dotnet build Wizard.Launcher.slnx --no-incremental` → **0 errors, 2 warnings**
  (`ContentCache.cs:140`, `LoaderHost.cs:260`, both pre-existing).
- `dotnet test` → **325 passed, 0 failed, 0 skipped** (50 s). Baseline before P3 was 312; the
  three gap fixes added 4 tests (3 `EngineCopyTests`, 1 `CheatLoaderTests`).
- `node --test tests/ui` → **7 passed**.
- `Wizard.Launcher.App.exe --api-only` served the real `wwwroot` and the real `/v1/sessions` on
  loopback. A stub SS14 `/info` + `/client.zip` server on two loopback ports gave real launches
  (real `--loader` processes, real markers). A real headless Chromium read the DOM through CDP.
- `/v1/health` → `{"ok":true,"webAssets":{"ok":true,"missing":[]}}`.

Working tree clean at HEAD. No local fix was needed this time.

## Observable Truths

| # | Truth | Status | Evidence |
|---|-------|--------|----------|
| 1 | `patcher.log` rotates at 1 MB keeping 3 | ✓ VERIFIED | Grew it to 1 082 752 B; the next launch moved it to `patcher.log.1` (1 082 752 B) and restarted the live file at 1 308 B with the new launch's lines. `LogTests` green |
| 2 | A file held open keeps the line and does not stop rotation | ✓ VERIFIED | `SecretMask.cs` unchanged since the last run (`git diff 0db789d..HEAD` empty for it); rotate/append are separate try blocks, the line is buffered per path. `LogTests` green |
| 3 | `loader.log` uses the same rotating path | ✓ VERIFIED | All four sinks go through `LogFile.Append` (`LoaderHost.cs:43,53` via `AppendLine:64`, `:129`, `:276`) — same 1 MB/3 policy and the same cross-process mutex. Live rotation proved the shared path via `patcher.log` |
| 4 | No full HWID in any log, including exception text | ✓ VERIFIED | Regex `[0-9a-f]{64}` over `patcher.log`, `launcher.log` and `loader.log` → 0 matches. Positive control present: `HWID: профиль 991fc4b2…` |
| 5 | Marker cheat count is cheats, not content mounts | ✓ VERIFIED | `LoaderHost.cs:222` writes `cheats.Loaded`; live marker from the deleted-cheat launch read `cheats: 0` with `skipped: 1` — the two counters are separate |
| 6 | `ok` only when every selected cheat loaded and matched | ✓ VERIFIED | `CheatLoader.cs` derives `requested == 0 ? "skipped" : skipped == 0 ? "ok" : "changed"`; every skip path increments `skipped`. Live: a dropped cheat produced `changed`, not `ok` |
| 7 | Skipped reasons are carried to the marker and the row | ✓ VERIFIED | **Gap closed.** Live: pinned `alpha`, deleted `alpha.dll`, launched → marker `{"cheats":0,"integrity":"changed","skipped":1,"reason":"пропущено 1: нет файла (1)"}`, patcher.log `cheat alpha:нет файла`, DOM row `! HWID 4/4 · читы 0 · целостность изменён · пропущено 1: нет файла (1)` |
| 8 | Patch off is its own neutral state | ✓ VERIFIED | Live DOM: `патч выключен профилем`, class `patch-status` with no `bad`, no glyph, no reason. `hooks:"off"` is what the branch reads |
| 9 | `unknown` is neutral, a partial patch is bad | ✓ VERIFIED | Corrupt marker → `патч: неизвестно`, neutral, `/v1/sessions` still 200. `hooks:"2/4"` → `! HWID 2/4 · … · HWID не пропатчен`, class `patch-status bad` |
| 10 | Two windows on one profile do not collide | ✓ VERIFIED | **Gap closed.** Same profile launched twice on two servers while the first ran: both `POST /v1/sessions` returned **200** (no 500), two live processes, two rows, each `data-window` its own id and each reading its own marker (`изменён/пропущено 1` vs `выключен профилем`) |

**Score:** 10/10 truths verified.

## Required Artifacts

| Artifact | Expected | Status | Details |
|----------|----------|--------|---------|
| `src/Wizard.Launcher.Core/SecretMask.cs` | 1 MB/3 rotation, line kept on lock | ✓ VERIFIED | Unchanged since the last run; still correct |
| `src/Wizard.Launcher.Core/Models.cs` | window-keyed, atomic, never-throwing marker | ✓ VERIFIED | `.tmp` + `File.Move(overwrite)`, `catch (Exception)` |
| `src/Wizard.Launcher.Core/LoaderHost.cs` | marker on ok / off / partial / throw | ✓ VERIFIED | `WriteMarker` on all paths; `WIZARD_CHEATS_DROPPED` folded in at `:219-221` |
| `src/Wizard.Launcher.Core/CheatLoader.cs` | loaded/skipped/reason/integrity, plan drops counted | ✓ VERIFIED | `droppedByPlanner` increments `requested` and `Problem(why)`; live marker carried the refusal |
| `src/Wizard.Launcher.Core/LaunchPlan.cs` | drops reported, not swallowed | ✓ VERIFIED | `EnabledCheats` returns `(Kept, Dropped)` with `нет файла` / `не закреплён` / `изменён` / `папка недоступна` |
| `src/Wizard.Launcher.Core/ContentCache.cs` | engine copy survives a held file | ✓ VERIFIED | `catch (IOException) when (File.Exists(target))` per file (`:287-295`) |
| `src/Wizard.Launcher.Core/LauncherServer.cs` | serves the new script | ✓ VERIFIED | Whitelist, JS content type and `RequiredWebAssets` all carry `patch-status.js`; `GET /patch-status.js` → 200 `text/javascript`; `/v1/health` assets ok |
| `src/Wizard.Launcher.App/wwwroot/patch-status.js` | status text, severity, a11y, glyph | ✓ VERIFIED | The only renderer; `aria-atomic` survives in the served bundle (`renderPatchLine.toString()` includes it) |
| `src/Wizard.Launcher.App/wwwroot/app.js` | calls it from `paintSessions`, reuses nodes | ✓ VERIFIED | No `function patchStatus`/`renderPatchLine` left; blocks are looked up by `data-window` and reused |
| `src/Wizard.Launcher.App/wwwroot/index.html` | loads it before `app.js` | ✓ VERIFIED | `:24` before `:25` |
| `tests/Wizard.Launcher.Tests/EngineCopyTests.cs` | held file, free file, nested dirs | ✓ VERIFIED | 3 tests, green |
| `tests/Wizard.Launcher.Tests/CheatLoaderTests.cs` | plan drop counts as a refusal | ✓ VERIFIED | `Dropped_by_planner_counts_as_a_refusal` green |

## Key Link Verification

| From | To | Via | Status | Details |
|------|----|-----|--------|---------|
| `LoaderHost.PatchStage` | `PatchStatus.Write` | `WriteMarker` | ✓ WIRED | Live: real launch wrote `4/4` before `Main` |
| `LoaderHost.Run` | `CheatLoader.Load` | `WIZARD_CHEATS_DROPPED` → `droppedByPlanner` | ✓ WIRED | Live: deleted cheat reached the marker as a refusal |
| `LaunchPlan.Build` | `LoaderHost` | env `WIZARD_CHEATS_DROPPED` | ✓ WIRED | `PatcherLaunchTests` asserts the env value; live marker proves the end-to-end path |
| `SessionManager.List` | `PatchStatus.Read` | `s.WindowId` | ✓ WIRED | Two windows returned two distinct markers |
| `index.html` | `patch-status.js` | `<script src>` | ✓ WIRED | 200, JS content type |
| `paintSessions` | `patchStatus()` / `renderPatchLine` | module globals | ✓ WIRED | Four states rendered; no `ReferenceError`; console clean |

## Data-Flow Trace (Level 4)

| Artifact | Data variable | Source | Produces real data | Status |
|----------|---------------|--------|--------------------|--------|
| `paintSessions` row | `session.patch` | `GET /v1/sessions` → marker file | yes | ✓ FLOWING |
| marker | `cheats`, `integrity`, `skipped`, `reason` | `CheatLoader` counters, including plan drops | yes | ✓ FLOWING |

## Behavioral Spot-Checks

| Behavior | Command | Result | Status |
|----------|---------|--------|--------|
| `/patch-status.js` served | `GET /patch-status.js` | 200, `text/javascript; charset=utf-8` | ✓ PASS |
| Health sees every asset | `GET /v1/health` | `webAssets.ok:true`, `missing:[]` | ✓ PASS |
| Row renders in the real app | CDP read of `.session .patch-status` | 1 row, `role=status`, `aria-live=polite`, `aria-atomic=true`, correct `data-window` | ✓ PASS |
| Four states through the real renderer | marker per state + CDP read | `не проверялась`/neutral, `выключен профилем`/neutral, `неизвестно`/neutral, `2/4`/bad, `изменён`+reason/bad | ✓ PASS |
| Focus survives the 3 s repaint | focus `Стоп`, wait 4 s | same node, `activeElement` still `Стоп` | ✓ PASS |
| Empty state | stop all windows | 0 rows, `Окон нет` | ✓ PASS |
| Second window, one profile | second `POST /v1/sessions` | 200, two rows, distinct markers | ✓ PASS |
| Vanished cheat | pin, delete DLL, launch | marker + row carry `пропущено 1: нет файла (1)` | ✓ PASS |
| Corrupt marker | `{ not json` | `патч: неизвестно`, `/v1/sessions` 200 | ✓ PASS |
| Rotation under load | grow `patcher.log` past 1 MB, launch | `.1` kept at full size, live file restarted | ✓ PASS |
| Console cleanliness | CDP `Runtime` events | 0 console errors, 0 uncaught exceptions | ✓ PASS |

Screenshots: `docs/vault/shots/3.3-p3-partial.png`, `3.3-p3-reason.png`, `3.3-p3-two-windows.png`.

## Probe Execution

No `scripts/*/tests/probe-*.sh` exists in this repo; skipped.

## Requirements Coverage

| Requirement | Source | Status | Evidence |
|-------------|--------|--------|----------|
| visible what hooked and what did not | P3 goal | ✓ SATISFIED | Every loader refusal and every plan-time drop reaches the marker and the row; off, unknown and partial are distinct |
| logs do not grow without bound | P3 goal | ✓ SATISFIED | `patcher.log` rotated live; `loader.log` shares the same sink |
| no full HWID in logs | P3 goal | ✓ SATISFIED | 0 × 64-hex across every log, positive control present |

## Anti-Patterns

| File | Line | Pattern | Severity | Impact |
|------|------|---------|----------|--------|
| `app.css` | 665 | `.patch-status.bad` uses `--warn` (gold) while `.patcher-note.bad` uses `--bad` | ⚠️ Warning | UI-review W6 still open; severity reads as warning, not failure |
| `app.css` | 657-663 | no mono family, no `tabular-nums` (computed `-apple-system` 11px) | ⚠️ Warning | UI-review W7 still open; DESIGN.md asks mono for numbers |
| `CheatLoader.cs` | 63 | log line repeats the reason: `cheat alpha:нет файла: нет файла` | ℹ️ Info | cosmetic, marker and row are correct |
| `LauncherServer.cs` | 1427 | `WriteFileAsync(...)    {` brace glitch | ℹ️ Info | cosmetic |
| `LauncherServer.cs` | 1482 | `File.AppendAllText` for `launcher.log` | ⚠️ Warning | request-error log only rotates at next start |
| `SecretMask.cs` | 42 | `new Mutex` outside any catch | ℹ️ Info | a mutex failure would escape into exit 3 |
| `LoaderHost.cs` | 127 | `loader.log` lives in the engine dir | ℹ️ Info | a read-only engine folder loses the crash log (`LoadFile` swallows) |

No `TBD`/`FIXME`/`XXX` in any file this phase touched.

## Gaps Summary

All three blockers from the previous report are closed in code and in the running app:

1. **The row renders.** `patch-status.js` is whitelisted, typed and required; `/v1/health` reports no
   missing asset; the served bundle has one renderer with `aria-atomic`; `app.js` has no shadowing
   copy. The session list painted correctly in a real Chromium with a clean console.
2. **A second window on one profile works.** The engine copy tolerates a destination the running
   window holds; the second launch answered 200 and both rows kept their own marker.
3. **A vanished cheat is traced.** The plan reports dropped ids, the loader folds them into the
   refusal count and reason, and the row says so.

The UI audit's blockers are also gone: the row is a block with a flex head and the status line
under it, bad states carry `!` and neutral ones `✓`, the words are Russian, focus survives the 3 s
repaint, an empty state exists, and off is detected on `hooks`.

Two UI-audit warnings remain (bad painted gold rather than red; the line is not mono). Neither is a
P3 must-have and neither hides a state.

## Verdict

**The phase can close.** 10/10 truths verified against the running app, 325/325 .NET tests and 7/7
UI tests green, build clean, no gaps and no overrides. The two remaining style warnings can ride
along with the next UI pass.

---

_Verified: 2026-11-08T11:35:00Z_
_Verifier: gsd-verifier_

## Disposition

- Passed, 10/10; phase closed.
- Both surviving UI warnings (gold vs red for a bad line, no Geist Mono on the status line) go to the 10.3 design pass with the other typography deferrals; neither touches the goal.
- Tests at closure: 325 green, 7 UI tests green.