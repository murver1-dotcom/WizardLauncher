---
phase: 03.2-cheat-client / P3
reviewed: 2026-11-08T09:40:00Z
depth: deep
files_reviewed: 11
files_reviewed_list:
  - src/Wizard.Launcher.App/Program.cs
  - src/Wizard.Launcher.App/wwwroot/app.css
  - src/Wizard.Launcher.App/wwwroot/app.js
  - src/Wizard.Launcher.Core/CheatLoader.cs
  - src/Wizard.Launcher.Core/HwidPatch.cs
  - src/Wizard.Launcher.Core/LoaderHost.cs
  - src/Wizard.Launcher.Core/Models.cs
  - src/Wizard.Launcher.Core/SecretMask.cs
  - src/Wizard.Launcher.Core/Sessions.cs
  - tests/Wizard.Launcher.Tests/LauncherTests.cs
  - tests/Wizard.Launcher.Tests/LogTests.cs
findings:
  critical: 4
  warning: 12
  info: 7
  total: 23
status: issues_found
---

# Phase 03.2 / P3: Code Review Report

**Reviewed:** 2026-11-08
**Depth:** deep
**Files Reviewed:** 11 (diff `d04427d..HEAD`, commits 2706f12, 11e1227, a11b609)
**Status:** issues_found

## Summary

Verified, not assumed: `dotnet build Wizard.Launcher.slnx` → 0 errors, the same two pre-existing warnings (`ContentCache.cs:140`, `LoaderHost.cs:229`, both untouched by this diff); `dotnet test` → 312/312 green. `node --check` is not required here (the JS parses and the app boots in the screenshot), and the loader contract is intact: `--loader`, `WIZARD_HWID`, `WIZARD_PROFILE_ID/NAME`, `WIZARD_PLUGINS`, exit 5, fail-closed order unchanged (`PatchStage` still runs before plugins/cheats and the early return on `Exit` is equivalent to the old `is { } patchExit`). The mask is applied to every place a HWID can reach `patcher.log` — `HwidPatch.cs:77`, `:155`, `:191`, `:201` — and `PatchSummary` carries no secret. Path containment for the marker is safe by construction (`Guid.ToString("N")`).

Four things block the phase, all of them the same class of defect: **the status line does not tell the truth**.

1. The headline cheat number is not a cheat count. `PatchSummary.Cheats` is filled with `cheatMounts.Count` (`LoaderHost.cs:194`) — the number of *content zips a cheat mounted*, not the number of cheats injected. One cheat with three mounts reads "читы 3"; two cheats with no mounts read "читы 0".
2. `integrity` is "ok" whenever every *hash* matched, so a pinned cheat whose file is missing, unpinned, or whose `Load` threw is invisible — the row is green and silent. That is exactly the case the phase goal exists for.
3. "skipped" is rendered as a red failure ("читы не встали") although it means "there was nothing to check" — the default profile with no cheats, and every patch-off profile, show a false alarm.
4. The marker is keyed on `profileId`, not on the window, while two windows for one profile on different servers are allowed (`Sessions.cs:596-598`). The second launch overwrites the first window's marker, and the surviving row then reports another window's numbers forever.

Log rotation is also only half done and has a failure mode that makes things worse than before: rotation runs before the append inside the same `try`, so if the live file cannot be moved (the UI error message literally points the user at `patcher.log`, so having it open in an editor is a normal state) every subsequent line is dropped and the file never rotates.

## Critical Issues

### CR-01: `patch.cheats` is a content-mount count, not a cheat count

**File:** `src/Wizard.Launcher.Core/LoaderHost.cs:194`, `src/Wizard.Launcher.Core/CheatLoader.cs:99`, `src/Wizard.Launcher.App/wwwroot/app.js:1369`
**Issue:** `CheatLoader.Load` returns `LoadFiles(...)`, and `LoadFiles` returns `mounts` — the zip paths collected through `ctx.AddContentMount` (`CheatLoader.cs:136,145`). `LoaderHost` writes that into the marker as `cheats`, and the UI prints it as `"читы " + patch.cheats`. Consequences:

- a cheat that injects fine but mounts no content (the normal case for a code-only cheat, and the `Bootstrap.Attach` fallback path, which passes `_ => { }` at `:168`) is reported as "читы 0";
- a single cheat that mounts three zips is reported as "читы 3";
- the number of enabled cheats (`enabledCheats.Length`, already logged at `:187` and shown in progress at `Sessions.cs:624`) never reaches the UI.

PLAN 3.2 names the marker field "cheats", so this is a wiring bug, not a wording choice.
**Fix:** count loaded cheats in `CheatLoader.Load` (`loaded++` next to the `log($"cheat {fileName}: loaded …")` call and the `mounts.AddRange`) and return it, or expose `CheatLoader.LastLoaded` alongside `LastIntegrity` and write that:

```csharp
PatchStatus.Write(profileId, patch?.Hooked ?? 0, patch?.Sites.Count ?? 0,
    CheatLoader.LastLoaded, CheatLoader.LastIntegrity);
```

### CR-02: `integrity: "ok"` while an enabled cheat did not inject

**File:** `src/WizardLauncher/…` → `src/Wizard.Launcher.Core/CheatLoader.cs:66-95`, `:98`, `src/Wizard.Launcher.App/wwwroot/app.js:1366-1374`
**Issue:** `mismatch` is set only on a hash mismatch (`:84`). A missing file (`:69`), an unpinned entry (`:76`), and any exception in `LoadFiles` (`:175` — "один плохой чит не должен ронять игру") all leave `checkedAny = true`, `mismatch = false`, hence `LastIntegrity = "ok"`. The marker says 4/4 hooks, N cheats, integrity ok; `patchStatus` sets `bad = false` and emits no `reason`. The user is told everything is fine while a cheat they enabled is absent from the process — the exact failure the phase goal ("it is visible what hooked and what did not") was written for. The pre-existing progress line at `Sessions.cs:624` says "Читы: N." of the *enabled* count and then vanishes, so it does not cover this either.
**Fix:** derive integrity from the outcome, not from the hash check alone, and keep the reason:

```csharp
var requested = 0; var failed = 0;      // requested++ per id, failed++ on every skip
…
LastIntegrity = failed == 0 ? (requested == 0 ? "skipped" : "ok") : "changed";
LastSkipped = /* "нет файла" | "unpinned" | "mismatch" | "error" per id, joined */;
```

### CR-03: marker is per profile, so a second window overwrites the first window's status

**File:** `src/Wizard.Launcher.Core/Models.cs:169-171`, `:188`, `src/Wizard.Launcher.Core/Sessions.cs:557`
**Issue:** `PatchStatus.Path(profileId)` keys the marker on the profile only, and `List()` reads it per `s.ProfileId`. `StartAsync` blocks only the same profile *on the same server* (`Sessions.cs:596-598`), so launching profile P on server B while P is already live on server A is allowed. Window B's loader writes the marker at `LoaderHost.cs:190`; from that moment **both** rows — including window A's, whose HWID/cheat state is unchanged and unrelated — render B's hooks, cheats and integrity. When B is stopped the marker stays, so A's row lies permanently. This is the "a stale marker from an old launch must not describe a new window" case in the brief, and the UI cannot detect it: `PatchSummary.At` is serialized but never read (`app.js:1366-1374`).
**Fix:** key the marker on the window. The loader already receives `WIZARD_PROFILE_ID`; add `WIZARD_WINDOW_ID` to `LaunchPlan.Build` and the loader contract, write `patch-status/<windowId>.json`, and have `List()` read `s.WindowId` (falling back to the profile key for a marker written by an older build). At minimum, compare `patch.at` against `s.StartedAt` and downgrade to "unknown" when `at < startedAt` — but `At` is `DateTimeOffset.Now` (local) while `StartedAt` is `UtcNow` (`Sessions.cs:634`), so normalize to UTC first (see IN-02).

### CR-04: "skipped" is displayed as a failure, and "patch off" is never displayed at all

**File:** `src/Wizard.Launcher.App/wwwroot/app.js:1366-1374`, `src/Wizard.Launcher.Core/CheatLoader.cs:98`, `src/Wizard.Launcher.Core/LoaderHost.cs:32`, `:192-193`
**Issue:** `LastIntegrity` is `"skipped"` whenever no cheat passed the check — which includes the ordinary profile with zero cheats enabled, and every profile launched with `WIZARD_PATCH=0` (`LaunchPlan.cs:56-73` empties `WIZARD_CHEATS` in that case). `patchStatus` then computes `bad = patch.integrity !== "ok"` → **true** and `reason = "читы не встали"`, so the most common configuration shows a gold warning reading "читы не встали" while nothing failed. The converse also holds: with the patch off, `LoaderHost` writes `hooked = 0`, `sites = 0`, so `hole` is false (`sites !== "0"` fails) and a healthy no-cheat profile renders "HWID 0/0 · читы 0 · целостность ok" in muted grey — indistinguishable from a successful patch of zero sites. The user cannot tell "the HWID patch is switched off for this profile" from "the patch ran and hooked nothing".
**Fix:** carry the off state explicitly (e.g. write `hooks = "off"` when `PatchStage` returned `(null, null)` because `WIZARD_PATCH=0`, or add a `patch.enabled` boolean to the summary) and give `skipped` its own neutral branch:

```js
if (patch.hooks === "off") return { text: "патч выключен профилем", bad: false };
const [hooked, sites] = String(patch.hooks || "0/0").split("/");
const hole = sites && sites !== "0" && hooked !== sites;
const parts = ["HWID " + patch.hooks, "читы " + patch.cheats, "целостность " + patch.integrity];
// «skipped» = проверять было нечего, это не отказ
const bad = hole || patch.integrity === "changed";
if (patch.integrity === "skipped") return { text: parts.join(" · ") + " · чек пропущен", bad };
```

## Warnings

### WR-01: `PatchStage` returns `patch` on the fail path, and the only caller throws it away

**File:** `src/Wizard.Launcher.Core/LoaderHost.cs:52`, `:164-167`
**Issue:** The tuple was introduced so the incomplete result could reach the marker ("Patch — что встало, для маркера сессии"), but `Run` returns on `stage.Exit` before touching `stage.Patch`, and `PatchStatus.Write` sits at `:190`, after the return. So `(PatchFailureExitCode, patch)` and `(PatchFailureExitCode, null)` are behaviourally identical, and **the one case the phase goal is about — 4/4 hooks that did not all land — writes no marker**. The fail path also happens to be untested (`Loader_fails_closed_when_patch_is_on_but_incomplete` at `LauncherTests.cs:1917-1926` asserts only `code.Exit`).
**Fix:** write the marker before returning on both fail paths, e.g. `PatchStatus.Write(profileId, patch.Hooked, patch.Sites.Count, 0, "changed")` in the `!patch.Complete` branch and `(0, RequiredSites.Length, 0, "changed")` in the catch — then assert `code.Patch` is non-null and the file exists in the test.

### WR-02: a rotation failure drops the line *and* stops rotation

**File:** `src/Wizard.Launcher.Core/SecretMask.cs:41-42`
**Issue:** `Rotate(path, limit)` runs inside the same `try` as `File.AppendAllText`. `Rotate` uses `File.Move`, which needs delete sharing on the source; `File.AppendAllText` itself opens with `FileShare.Read`. Any reader holding the file (an editor — and `Sessions.cs:174` tells the user "Подробности: %LOCALAPPDATA%\WizardLauncher\logs\patcher.log", so opening it is the documented workflow) makes the `Move` throw `IOException`, which the filter at `:44` swallows. Result: the append is skipped too, every subsequent line is lost, and the file never rotates again until the reader closes — i.e. exactly the unbounded growth the phase is meant to remove, plus total silence.
**Fix:** isolate the rotation so a failure still appends:

```csharp
try { Rotate(path, limit); }
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* ротация не удалась — пишем в текущий */ }
File.AppendAllText(path, line);
```

### WR-03: `loader.log` is still unrotated and unbounded

**File:** `src/Wizard.Launcher.Core/LoaderHost.cs:58-63`, `:92-101`, `:242-254`
**Issue:** Only `PatchLog` was switched to `LogFile.Append`. `AppendLine` (used for both fail-closed messages), the `UnhandledException` handler and the outer `catch` still call `File.AppendAllText` directly. Every patch failure, every unhandled exception and every stack trace lands in an unrotated `loader.log` in the engine folder — which is precisely the file the exit-5 error message points at (`Sessions.cs:174`). Half the phase goal ("logs neither grow without bound") is unmet, and stack traces are the biggest single contributor to growth.
**Fix:** route `AppendLine` and both exception paths through `LogFile.Append(logPath, …)` (keep the swallow semantics), so all three sinks share the same bound.

### WR-04: rotate/append has no cross-process serialisation; concurrent windows scramble generations and drop lines

**File:** `src/Wizard.Launcher.Core/SecretMask.cs:33-68`
**Issue:** Every loader child appends to the *same* `patcher.log`. When two children cross the 1 MB boundary at once, both run the delete/`.2→.3`/`.1→.2`/`path→.1` sequence with `overwrite: true`: `.3` and `.2` get clobbered with the wrong generation, and the second `path→.1` moves a file the first child has only just re-created (or throws because the first child is mid-append). Nothing is corrupting the *content*, but a generation of history can be lost and lines are dropped. There is no named mutex or `FileShare` discipline anywhere.
**Fix:** hold a cross-process gate for the whole rotate+append, e.g. `new Mutex(false, @"Local\WizardLauncherLog")` around `Append`, or open the stream once with `FileShare.ReadWrite | FileShare.Delete` and keep it (that also fixes WR-02). At minimum, add a test that runs two `Append` loops in parallel and asserts no lost line.

### WR-05: a marker failure escapes into exit code 3 and kills the window

**File:** `src/Wizard.Launcher.Core/Models.cs:173-186`, `:188-201`, `src/Wizard.Launcher.Core/LoaderHost.cs:190`
**Issue:** The comment says "Маркер необязателен", but both methods filter to `IOException or UnauthorizedAccessException`. `Directory.CreateDirectory`, `JsonSerializer.Serialize` and `Path.Combine` can also throw `ArgumentException` / `NotSupportedException` / `JsonException`, none of which is caught. `PatchStatus.Write` is called inside `Run`'s big `try`, so such an exception becomes exit code 3 — and exit 3 is *not* 5, so `EnsurePatchAppliedAsync` (`Sessions.cs:169-176`) returns normally, a session is registered for an already-dead process, and the row flashes and disappears within one sweep. A cosmetic marker taking the window down is the opposite of the stated intent. `Read` has the same narrow filter and is called from `List()`, where a throw becomes a 500 on the 3 s poll (the UI swallows it at `app.js:3604`, so the session list silently freezes).
**Fix:** `catch (Exception)` in both, matching the "необязателен" contract; log at debug level once if you want visibility.

### WR-06: marker write is not atomic; the 3 s poll can read a truncated file

**File:** `src/Wizard.Launcher.Core/Models.cs:179`
**Issue:** `File.WriteAllText` truncates and rewrites in place. A poll landing inside the write gets a partial document, `Deserialize` throws `JsonException`, `Read` returns `null` and the row flips to "патч: неизвестно" until the next poll. Small window, but it is the *only* channel between loader and parent and it is trivially made atomic.
**Fix:** write `path + ".tmp"` then `File.Move(tmp, path, overwrite: true)`.

### WR-07: markers are never pruned, and profile deletion leaks them

**File:** `src/Wizard.Launcher.Core/Models.cs:167-201`, `src/Wizard.Launcher.Core/ProfileStore.cs:165-173`
**Issue:** One file per profile id accumulates forever; `ProfileStore.Delete` removes the profile and nothing removes `patch-status/<id>.json`. The two new session tests also write into the real `%LOCALAPPDATA%\WizardLauncher\patch-status` (there is no injection point — `PatchStatus.Path` hardcodes `CheatPaths.Root`), so every `dotnet test` run adds two more orphan files with random GUIDs. After a year of test runs and profile churn the directory is pure garbage with no reader.
**Fix:** delete the marker in `StopProfile`/`ProfileStore.Delete`, and add a cheap prune in `Write` (drop `*.json` older than, say, 30 days). For the tests, give `PatchStatus` a settable root or an env override.

### WR-08: the status line is invisible to assistive tech

**File:** `src/WizardLauncher/…` → `src/Wizard.Launcher.App/wwwroot/app.js:1399-1403`, `:1386`
**Issue:** The line is a bare `<span>` with `textContent`; there is no `role="status"`, no `aria-live`, no `aria-label`, and no `aria-atomic` anywhere in `app.js` (only three `aria-label`s exist, all on form controls). `paintSessions` calls `root.replaceChildren()` every 3 s, so the whole row is a new node each time — a screen reader gets nothing when the patch state changes, and the only way to learn the state is to navigate back to the row and re-read it. The `bad` state is additionally colour-only for the `hole`-with-zero-sites case where no reason string is emitted.
**Fix:** `line.setAttribute("role", "status")` (implicit `aria-live="polite"`) and give the block an accessible name: `block.setAttribute("aria-label", profile?.username + ", состояние патча")`. Preserve the element instead of re-creating it, or at least keep `aria-live` on a stable wrapper.

### WR-09: no test proves the loader writes a marker, or that the fail paths behave

**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs:2303-2346`
**Issue:** `Session_reports_patch_summary` calls `PatchStatus.Write` **from the test** after the POST and then reads it back — so it proves the record round-trips through JSON and reaches `/v1/sessions`, but nothing proves that `LoaderHost.Run` writes the marker, nor that a partial patch writes one (it does not — WR-01), nor that a second window overwrites the first (CR-03). `Session_without_marker_reports_unknown` is a genuine negative but relies on the absence of a file for a fresh random GUID. Both pass for reasons unrelated to the phase goal.
**Fix:** drive `LoaderHost.Run` (or extract the marker write into a testable method) with a fake engine dir and assert the marker content for: patch ok, patch off, patch partial, and two windows on one profile.

### WR-10: PLAN 3.3's required Playwright assertion is missing

**File:** `docs/vault/shots/3.3-window-status.png` (only artefact), `src/Wizard.Launcher.App/wwwroot/app.js:1402`
**Issue:** PLAN 3.3 names "Playwright assertion that the status line exists in the window DOM and carries the hook counter". The commit ships a screenshot only. §2.1 of the plan allows a "checkable artefact" when there is no test, but a PNG proves a static render, not that the line tracks the counter or survives the poll. The hook is already half-laid: `line.dataset.window = session.windowId` is set at `:1402` and **never read** by anything.
**Fix:** commit the Playwright script that asserts `document.querySelector('.patch-status[data-window="…"]').textContent` starts with `"HWID "` and re-asserts it after one 3 s poll; keep `dataset.window` as the selector anchor.

### WR-11: `CheatLoader.LastIntegrity` is process-wide mutable state with no reset

**File:** `src/Wizard.Launcher.Core/CheatLoader.cs:31`, `:98`, `:183-203`
**Issue:** `LastIntegrity` is a public static set at the top of `Load` and never reset by `ShutdownAll` (which clears `Loaded` and is the "everything is over" hook). Two consequences: (a) the value is stale for any consumer that calls `ShutdownAll` then reads it, and in the test process it leaks between tests; (b) `LoadFiles` — public, and the entry point `PluginLoader` uses directly (`PluginLoader.cs:93`) — does not touch it, so a call sequence `Load` → `LoadFiles` leaves the summary describing the wrong batch. It is also set *before* `LoadFiles` runs, so a throw inside `LoadFiles` leaves "ok" over a batch that never loaded.
**Fix:** set it after `LoadFiles` from the real counters (CR-02), reset it to `"unknown"` in `ShutdownAll`, or return the summary from `Load` instead of using static state.

### WR-12: `PatchSummary.At` mixes local time with the UTC `StartedAt`

**File:** `src/Wizard.Launcher.Core/Models.cs:180`, `src/Wizard.Launcher.Core/Sessions.cs:634`
**Issue:** `At` is `DateTimeOffset.Now` (local, with offset) while the session's `StartedAt` is `DateTimeOffset.UtcNow`. Any staleness comparison between the two — the natural fix for CR-03 — compares offsets, not instants, and is wrong by the UTC offset in either direction depending on the comparison.
**Fix:** write `DateTimeOffset.UtcNow`, or compare `At.UtcTicks` against `StartedAt.UtcTicks`.

## Info

### IN-01: `SecretMask.Hwid` leaves values of ≤ 12 characters unmasked

**File:** `src/Wizard.Launcher.Core/SecretMask.cs:21-22`
**Issue:** Short input is returned verbatim, so "null" and any future short identifier reach the log in full. A Robust HWID is 32 bytes (64 chars) today, so this is dormant, but the `Patch_log_has_no_full_hwid` test fixes the real value at 32 bytes and cannot catch a short one.
**Fix:** mask by position whenever `length > 9`, or document why ≤ 12 is safe.

### IN-02: masking keeps a stable 32-bit machine fingerprint in every log line

**File:** `src/Wizard.Launcher.Core/SecretMask.cs:23`
**Issue:** The first 8 hex characters are the first 4 bytes of the value, and the *real* machine HWID is identical across all profiles on the box — so `оригинал aaaa1234…` is a stable machine tag in `patcher.log`. That is a deliberate trade (it is what makes the line useful), and 8 chars is a fine de-duplicator for the *applied* values because those are random (`Hwid.Generate`), so collision odds between profiles are ~1e-8. Worth stating in the comment rather than leaving it implicit, since a reader will assume the mask hides the value entirely.

### IN-03: `HwidPatchSite.OriginalHex` silently changed meaning

**File:** `src/Wizard.Launcher.Core/HwidPatch.cs:155`
**Issue:** `ReadOriginal` now stores the *masked* value in `OriginalHex`, so the field no longer matches its name and `HwidPatchResult.AppliedHex` (still the full 64 chars) is the only full value left in the result. Nothing consumes either field today (grep: only `HwidPatch.cs` itself), so the inconsistency is currently invisible.
**Fix:** rename to `OriginalMasked` or keep the raw value and mask at the log site.

### IN-04: `EngineBuild` lost its formatting

**File:** `src/Wizard.Launcher.Core/Models.cs:215`
**Issue:** `public sealed class EngineBuild{    public required string Version { get; init; }` — the brace and the first member share a line, unlike every other type in the file.

### IN-05: two different timestamp formats across the two logs

**File:** `src/Wizard.Launcher.Core/LoaderHost.cs:60`, `:111`
**Issue:** `AppendLine` writes `yyyy-MM-dd HH:mm:ss.fff`-less `u` format (`:60`) while `PatchLog` writes `yyyy-MM-dd HH:mm:ss.fff` (`:111`). A stack trace written by the outer catch lands in `loader.log` with a third shape (no prefix at all). Makes a cross-log timeline hard to read.

### IN-06: `PatchStatus` shadows `System.IO.Path` and has to fully qualify it three times

**File:** `src/Wizard.Launcher.Core/Models.cs:167-201`
**Issue:** The member `Path(Guid)` shadows the type, forcing `System.IO.Path.Combine` / `GetDirectoryName`. `PathFor(profileId)` would read better and drop three qualifications.

### IN-07: two weak test assertions in `LogTests`

**File:** `tests/Wizard.Launcher.Tests/LogTests.cs:30-33`, `:52`, `:22-25`
**Issue:** `Assert.True(masked.Length < 20)` passes for any mask up to 19 characters, so a change from 8 to 15 chars is undetected; the intent is 9 (`8 + "…"`). `Assert.Contains("xx", File.ReadAllText(path + ".1"))` is trivially true because every line is made of `x`. `Dispose` catches only `IOException`, so an `UnauthorizedAccessException` from `Directory.Delete` on Windows turns cleanup into a confusing failure.
**Fix:** `Assert.Equal(9, masked.Length)`; assert on a line marker (`"00 "`) in `.1`; `catch (Exception)` in `Dispose`.

---

_Reviewed: 2026-11-08T09:40:00Z_
_Reviewer: gsd-code-reviewer_
_Depth: deep_
