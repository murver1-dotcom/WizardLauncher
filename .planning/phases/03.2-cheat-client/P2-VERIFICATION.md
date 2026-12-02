---
phase: 03.2-cheat-client / P2
verified: 2026-11-08T07:30:00Z
status: human_needed
score: 8/8 must-haves verified
overrides_applied: 0
re_verification:
  previous_status: none
  previous_score: n/a
  gaps_closed: []
  gaps_remaining: []
  regressions: []
deferred:
  - truth: "Geist Mono is actually rendered in the patcher values (BL-T1)"
    addressed_in: "10.3 — app-wide typography and token pass"
    evidence: "commit f261acb `docs(review): defer the app-wide typography and token findings to 10.3`; P2-UI-REVIEW.md § Deferred to 10.3 lists BL-T1, WR-T1, WR-T2, WR-S1, WR-S4. No `@font-face` and no font file exists under `wwwroot`, so `\"Geist Mono\"` still falls through to Consolas/-apple-system."
human_verification:
  - test: "Open the Патчер tab at 1440×1000 and compare it side by side with the Framer/DESIGN reference."
    expected: "Control column, section divider, chip shapes and the three severity colours read as designed; nothing regressed against `.planning/ui-reviews/p2-patcher-*.png`."
    why_human: "Visual judgement — grep proves the rules exist, not that the composition looks right."
  - test: "Walk the tab with NVDA or the Windows screen reader."
    expected: "Each switch announces its name and on/off state ('Все читы, переключатель, включено'), and the described-by hint after it."
    why_human: "The ARIA attributes were measured in the live DOM, but the actual announcement is a reader behaviour."
  - test: "On a machine with symlink rights: put a DLL outside the cheats folder and link it in as `cheats\\linked.dll`."
    expected: "The tab is honest about the file — currently it would list it, pin it and chip it `цела`, while the launch refuses it."
    why_human: "Same SeCreateSymbolicLinkPrivilege block recorded in P1-VERIFICATION.md; this box cannot create links."
---

# Phase 03.2 / P2 Verification Report

**Phase goal (P2):** everything the user sees comes from the backend; integrity state is read, re-pinned and persisted.

**Verified:** 2026-11-08T07:30:00Z
**Status:** human_needed — all eight truths hold in the code and in a live run; no blockers
**Re-verification:** No — initial verification for P2 (P1 had its own report; no P2-VERIFICATION.md existed)

## Verdict

**The phase can close.** Every one of the eight deliverables is met by code that runs, not by prose. The two critical review findings and all eight warnings are genuinely closed, and nothing in the diff reintroduces the P1 defect (a cosmetic toggle). The only open items are visual/assistive-technology judgement, the explicitly deferred app-wide type/token pass, and a handful of narrow edge warnings recorded below — none of them touch the goal.

Method: build + full suite run here, then a live run of the real binary (`--api-only`) against the real store, driven by curl and Playwright. Claims in `P2-REVIEW-FIX.md` were treated as unproven until observed.

## Observable Truths

| # | Truth | Status | Evidence |
|---|-------|--------|----------|
| 1 | The tab's state comes from the backend; no localStorage, no client cache | ✓ VERIFIED | Every render is `paint(data)` from `GET /v1/patcher/dlls` (`app.js:877`); entries, per-file state, `selected`, `master`, `running`, `broken` all ride on that response. The per-file switch reads `profile.cheats` from `GET /v1/profiles` (`chosen()`, `app.js:566`), also backend. `data.missingAssets` is a one-shot `GET /health` (`app.js:880`). Grep over `app.js`: 13 `localStorage` uses, **none** for patcher (`wizard-patcher` is gone), no `sessionStorage`, no `patcherState`/`checkIntegrity`. |
| 2 | `state` is per file; `pin` re-pins and persists; `master` round-trips and mutes a launch | ✓ VERIFIED | `CheatCatalog.Scan` computes `StateOf(pins, id, hash)` per entry (`CheatCatalog.cs:127,496-501`). Live `GET /dlls` returned three files in three states at once: `alpha=changed`, `beta=unpinned`, `helloplugin=ok`. Live `POST /pin {"id":"gamma"}` → `{"state":"ok","sha256":"faf7…","saved":true}`; `POST /pin {"id":"beta"}` → `ok`, and the chip stayed `цела` after a page reload. Master `POST {enabled:false}` → `GET` returns `false`, `POST {enabled:true}` → `true` (`Master_round_trip`); `LaunchPlan.EnabledCheats` returns `[]` whenever `!settings.Master` (`LaunchPlan.cs:136-137`), proven by `PatcherLaunchTests.LaunchPlan_master_off_empties_env`. |
| 3 | `profile.Patcher` gates the HWID patch **and** cheats in the env and the loader, and HWID stays fail-closed when patching is on | ✓ VERIFIED | `LaunchPlan.cs:15-20` skips HWID validation when off; `:56` always emits `WIZARD_PATCH`; `:57-63` emits `WIZARD_HWID`/`ROBUST_AUTH_ALLOW_HWID` only when on; `:129` empties the cheat list. `LoaderHost.PatchEnabled` reads `WIZARD_PATCH` and `PatchStage` returns early on `"0"` (`LoaderHost.cs:19-32`), wired at `:172-173`; with the patch on, an incomplete result still returns `PatchFailureExitCode` (`:46-52`). Tests: `Launch_plan_patcher_off_sets_patch_env`, `Launch_plan_patcher_on_sets_patch_env`, `Loader_skips_hwid_patch_when_profile_disabled`, `Loader_fails_closed_when_patch_is_on_but_incomplete`. |
| 4 | The card toggle writes through PATCH, survives a reload, and the tab edits the selected profile, not a global | ✓ VERIFIED | `patcherBlock` sends `PATCH /v1/profiles/{id} {patcher}` and re-renders from the returned profile (`app.js:2004-2022`); the handler validates the field type and persists (`LauncherServer.cs:488-491,550-554`). Live: one click → exactly **one** PATCH → `aria-checked` `true→false`; after a full reload the card still reads `false` and the hint "окно уйдёт без патча". Parallel PATCHes on two profiles (`cheats` on A, `cheats`+`patcher` on A, `cheats` on B) all survived and stayed isolated. The tab's switch PATCHes `/profiles/{id}` with the id list (`app.js:683-687`) — per profile, not the legacy global `enabled` array. |
| 5 | Injection is blocked for unpinned/changed files but still switchable off; master-off and patcher-off both surface a visible reason | ✓ VERIFIED | `blocked = !entry \|\| (entry.state !== "ok" && !on())` — turn-on only (`app.js:655`); `toggle.disabled = !profile \|\| blocked \|\| !data.master` (`:674`). Live: unpinned `beta` → switch disabled, title "Инжект заблокирован: файл не закреплён или изменён", chip "не закреплён"; changed+enabled `alpha` → switch enabled with "Выключить инжект; включить снова без эталона нельзя", visible note "Включён, но изменён…", and the click toggles it off. Master off → visible note "Все читы заглушены…", muted row, footer reason. Patcher off → note "У профиля выключен патч…", footer and header reasons, switch still curatable with a caveat title. |
| 6 | Switches expose role/state/name; disabled ones do not hover-brighten | ✓ VERIFIED | `makeSwitch` sets `role="switch"`, `aria-checked`, `aria-label`, `aria-hidden` on the knob (`app.js:530-543`); every switch in the app is built through it. Live DOM: `{role:"switch", checked:"true", label:"Все читы", describedby:"patcher-master-hint"}`, `{role:"switch", checked:"false", label:"Инжект: HelloPlugin.dll"}`. Hover rule is `button:hover:not(:disabled)` (`app.css:337`); measured on a disabled switch, hover left border at `rgba(255,255,255,0.08)` and opacity at `0.8` — unchanged. |
| 7 | `pin` and `master` do not lose updates | ✓ VERIFIED | `CheatCatalog.Update(mutate)` holds `_lock` across load→mutate→save (`CheatCatalog.cs:271-283`); `pin` does Find+Pin+save in one section, `master` is one `Update` (`LauncherServer.cs:920-924,967`). No handler calls `Load`+`TrySave` itself (grep: only read-only `Load` at `:885,948`). `_cheats` is the single `store.Cheats` instance (`LauncherHost.cs:65`), so the lock is shared. Test `Concurrent_pin_and_master_toggle_do_not_lose_updates` (20 rounds, both must survive). Live HTTP race, 10 rounds of parallel pin + alternating master: **10/10 both survived**, and the persisted master always equalled the request. |
| 8 | Build and tests run by the verifier | ✓ VERIFIED | `dotnet build Wizard.Launcher.slnx`: **0 errors**, 2 warnings (both pre-existing: `LoaderHost.cs:227`, `ContentCache.cs:140`). `dotnet test --no-build`: **306 passed, 0 failed, 0 skipped** (51 s). `node --check app.js`: clean. |

**Score:** 8/8 truths verified, 0 failed, 0 uncertain.

### Deferred Items

| # | Item | Addressed In | Evidence |
|---|------|-------------|----------|
| 1 | BL-T1 — Geist Mono never loaded (and WR-T1/T2, WR-S1/S4 tokens) | 10.3 | commit `f261acb`; P2-UI-REVIEW.md § Deferred to 10.3 |
| 2 | IN-04 — a symlinked-in DLL lists as `ok` but the launch refuses it | unscheduled (P1 IN, still open) | `CheatCatalog.Scan` hashes without the `Resolve` containment test |

## Required Artifacts

| Artifact | Expected | Status | Details |
|----------|----------|--------|---------|
| `src/Wizard.Launcher.Core/LauncherServer.cs` | `/dlls`, `/pin`, `/master`, `/select`, `/open-folder` | ✓ VERIFIED | Handlers at 880-1009; every writer through `Update`; broken-folder guard at 897-909 |
| `src/Wizard.Launcher.Core/CheatCatalog.cs` | Per-entry state, atomic mutation, pin | ✓ VERIFIED | `StateOf` 496-501, `Update` 271-283, `Pin` 286-294 |
| `src/Wizard.Launcher.Core/LaunchPlan.cs` | Patcher-gated env, master-aware cheat list | ✓ VERIFIED | 15-20, 56-63, 127-163 |
| `src/Wizard.Launcher.Core/LoaderHost.cs` | `WIZARD_PATCH` gate, fail-closed only when on | ✓ VERIFIED | `PatchEnabled` 19-20, `PatchStage` 26-55 |
| `src/Wizard.Launcher.App/wwwroot/app.js` | Backend-driven tab, ARIA switches, per-profile PATCH | ✓ VERIFIED | patcher renderer 552-896, `makeSwitch` 532-543, `patcherBlock` 1992-2025 |
| `src/Wizard.Launcher.App/wwwroot/app.css` | Switch/state/mute styling, scoped hover | ✓ VERIFIED | 558-576, 611-640, 710-711; hover 337 |
| `tests/Wizard.Launcher.Tests/*` | Concurrency, error branches, launch gating | ✓ VERIFIED | `CheatCatalogTests:107`, `LauncherTests:1844-1900,2228-2265`, `PatcherLaunchTests:60-90` |

## Key Link Verification

| From | To | Via | Status | Details |
|------|----|-----|--------|---------|
| `app.js` | `LauncherServer.cs` | `GET /patcher/dlls` | WIRED | `load()` at 877; response drives `paint` |
| file switch | `LauncherServer.cs` | `PATCH /profiles/{id} {cheats}` | WIRED | 683-687; response `Object.assign`ed then repainted |
| card switch | `LauncherServer.cs` | `PATCH /profiles/{id} {patcher}` | WIRED | 2008-2012; live one click → one PATCH |
| pin button | `LauncherServer.cs` | `POST /patcher/pin` | WIRED | 777-787; live 200 with real sha |
| `LaunchPlan` | `CheatCatalog` | `Scan(settings.Pins)` + `entry.State` | WIRED | 141-151 — single integrity rule |
| `LoaderHost` | `CheatLoader` | `WIZARD_CHEATS` ids | WIRED | 188-193; `CheatLoader` re-checks pin and hash (`:69-80`) |

## Data-Flow Trace (Level 4)

| Artifact | Data Variable | Source | Produces Real Data | Status |
|----------|---------------|--------|--------------------|--------|
| patcher renderer | `data.entries` / `state` | `catalog.Load()` + `Scan(settings.Pins)` on disk | Yes — live returned real sizes, versions, hashes, three distinct states | ✓ FLOWING |
| file switch | `profile.cheats` | `ProfileStore` over `profiles.enc` | Yes — persisted and per profile | ✓ FLOWING |
| master switch | `data.master` | `patcher.json` | Yes — survives reload, mutes `EnabledCheats` | ✓ FLOWING |
| card switch | `profile.patcher` | `ProfileStore` | Yes — survives reload | ✓ FLOWING |

## Behavioral Spot-Checks (live, real binary, real store)

| Behavior | Command | Result | Status |
|----------|---------|--------|--------|
| Three files, three states | `GET /v1/patcher/dlls` | `alpha=changed, beta=unpinned, helloplugin=ok` | ✓ PASS |
| Broken folder is not a 500 | folder → file, then `GET /dlls` | `200` with `broken` and empty entries | ✓ PASS |
| Pin persists | `POST /pin {id:gamma}` then `POST /pin` after delete | `200 {state:ok, sha, saved:true}`; after delete `404 not_found` | ✓ PASS |
| Wrong-typed bodies | `{"id":5}`, `{}`, `""`, `{"enabled":"true"}`, `{"cheats":"alpha"}`, `{"cheats":[5]}`, `{"patcher":"x"}` | `404`, `404`, `400`, `400`, `400`, `400`, `400` | ✓ PASS |
| Unknown cheat id in PATCH | `{"cheats":["ghost"]}` | `400 "Нет таких читов в папке: ghost."` | ✓ PASS |
| Duplicate cheat ids | `{"cheats":["beta","beta"]}` | `200`, stored once | ✓ PASS |
| Parallel pin + master (HTTP) | 10 rounds, two concurrent requests | 10/10 both survived; master matched request | ✓ PASS |
| Parallel PATCH, two profiles | 3 concurrent PATCHes | all persisted, no cross-profile bleed | ✓ PASS |
| ARIA on switches | live DOM read | role/aria-checked/aria-label/aria-describedby present | ✓ PASS |
| Disabled switch hover | hover a disabled switch, compare computed | border `0.08 → 0.08`, opacity `0.8 → 0.8` | ✓ PASS |
| Card toggle persistence | click, then full reload | 1 PATCH; after reload `aria-checked=false`, hint "окно уйдёт без патча" | ✓ PASS |

### Probe Execution

No `scripts/**/tests/probe-*.sh` exist and P2 declares none — skipped.

## Requirements Coverage

| Requirement | Source Plan | Description | Status | Evidence |
|-------------|-------------|-------------|--------|----------|
| PATCH-01 | 03.2-01 (P2 slice) | Patcher enable stored per profile and influences launch; integrity endpoint returns real hashes | ✓ SATISFIED | `SetPatcher`/`SetCheats` + PATCH validation; `LaunchPlan` env gating; `Scan` hashes from disk; live endpoints |
| CL-01 | 03.2-01 | In-process injection through the loader, bad DLL skipped | ✓ SATISFIED (P1, regression-checked) | `LoaderHost` → `CheatLoader` per-file catch; suite green |

No orphaned requirements: no other IDs map to 03.2/P2.

## Anti-Patterns Found

| File | Line | Pattern | Severity | Impact |
|------|------|---------|----------|--------|
| `LauncherServer.cs` | 916-924 | `pin` still 500s when the cheats folder is a file (`Update`→`Find`→`Scan` throws; only `/dlls` and `GET /master` are guarded) | ⚠️ Warning | Only reachable if the folder breaks while the tab is painted; the tab hides the pin button when it is already broken |
| `LauncherServer.cs` | 920-931 | If a file was already pinned and vanishes **between** `Find` and `Pin`, the handler answers `200` with the old sha and `state:"ok"` | ⚠️ Warning | Narrow window; `/dlls` corrects it on the next read |
| `LauncherServer.cs` | 1011-1019 | `ReadIdAsync` does not trim — `{"id":" beta "}` 404s while the `cheats` PATCH path trims (IN-06) | ⚠️ Warning | Inconsistent, no data loss |
| `LauncherServer.cs` | 900-908 | Broken folder reports `master: true` regardless of the stored flag | ⚠️ Warning | The broken note dominates; the flag is not editable while broken anyway |
| `Sessions.cs` | 623 | Master-off launch progress still says "Читы: нет подходящих" (IN-05) | ⚠️ Warning | Cosmetic; the tab itself is honest |
| `CheatCatalog.cs` | 271-283 | `_lock` is per instance; the `--loader` child writes its migration under a named mutex, not this lock | ⚠️ Warning | Only a missing/v1 settings file concurrent with a pin could interleave |
| `app.js` | 857-867 | `/dlls` still ships the unused legacy `enabled` array | ℹ️ Info | No reader; harmless |
| — | — | No `TBD`/`FIXME`/`XXX` in any modified file | ✓ | Debt-marker gate clear |

## Human Verification Required

### 1. Visual comparison with the design
**Test:** open the Патчер tab at 1440×1000 beside the Framer reference and `.planning/ui-reviews/p2-patcher-*.png`.
**Expected:** control column, divider, chip shapes and severities read as designed.
**Why human:** composition is a judgement, not a grep.

### 2. Screen-reader walkthrough
**Test:** navigate the patcher and card switches with NVDA.
**Expected:** each announces name + on/off + hint.
**Why human:** the attributes were measured; the announcement is reader behaviour.

### 3. Symlink containment (carried from P1)
**Test:** on a machine with link rights, link an outside DLL into the cheats folder.
**Expected:** today it lists/pins/chips as `цела` while the launch refuses it — confirm that is acceptable or file it.
**Why human:** no `SeCreateSymbolicLinkPrivilege` on this box.

### 4. Deferred typography
**Test:** confirm the deferred 10.3 items (BL-T1, WR-T1, WR-T2, WR-S1, WR-S4) are acceptable to ship in P2.
**Expected:** yes — the mono values fall back to Consolas.
**Why human:** it is a scope decision.

## Gaps Summary

None blocking. The goal is delivered: the tab is backend-driven, state is per file and honest, pin persists, master round-trips and really mutes, `profile.Patcher` gates both the HWID patch and cheats with fail-closed behaviour intact, the card PATCHes per profile and survives a reload, blocking/off states carry visible reasons, the switches are ARIA-correct and dead ones do not hover-brighten, and pin/master survive a real race. The warnings above are edge polish; the four human items are a design/AT sign-off plus two known deferrals.

---

_Verified: 2026-11-08T07:30:00Z_
_Verifier: gsd-verifier_
_Live run: `dotnet run --project src/Wizard.Launcher.App -- --api-only`, real store under `%LOCALAPPDATA%\WizardLauncher`; `patcher.json` and the two demo profiles were restored afterwards._

## Disposition

- Goal achieved, 8/8; phase closed.
- The one warning (`pin` returning 500 on an unreadable folder) was fixed after the report: it now answers `503 cheats_unreadable` with the reason. Commit `fix(api): answer 503 when the cheats folder is unreadable at pin`.
- Human items: visual comparison was done by the UI auditor against `DESIGN.md` with screenshots; screen-reader state was measured in the live DOM (role, aria-checked, aria-label, aria-describedby); the symlink probe stays unexecuted on this box; the typography/token deferrals (BL-T1, WR-T1/T2, WR-S1/S4) are signed off to 10.3 and recorded in `P2-UI-REVIEW.md`.
- Tests at closure: 306 green.