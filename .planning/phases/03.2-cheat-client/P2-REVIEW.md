---
phase: 03.2-cheat-client / P2
reviewed: 2026-11-08T00:00:00Z
depth: deep
files_reviewed: 5
files_reviewed_list:
  - src/Wizard.Launcher.App/wwwroot/app.css
  - src/Wizard.Launcher.App/wwwroot/app.js
  - src/Wizard.Launcher.Core/CheatCatalog.cs
  - src/Wizard.Launcher.Core/LauncherServer.cs
  - tests/Wizard.Launcher.Tests/LauncherTests.cs
findings:
  critical: 2
  warning: 8
  info: 6
  total: 16
status: issues_found
---

# Phase 03.2 / P2: Code Review Report

**Reviewed:** 2026-11-08
**Depth:** deep
**Files Reviewed:** 5 (diff `3d04df1..HEAD`, commits 2616a71, 86637db, ae8d5d9, c77908f, ff9aa5d)
**Status:** issues_found

## Summary

The phase does what it says structurally: `state` is a server-computed field, the toggle writes `profile.cheats` through PATCH, the launch path independently re-checks pin+hash before `LoadFromAssemblyPath`, `localStorage["wizard-patcher"]` is gone with no dangling reader, and the tab header is now per-profile. The P1 "cosmetic toggle" finding is genuinely closed — the switch now reaches the loader.

Two things block the phase.

1. **The new "Патч" switch is labelled as the HWID switch and is not one.** `profile.Patcher` gates only cheats; `WIZARD_HWID` / `ROBUST_AUTH_ALLOW_HWID` are set unconditionally and `HwidPatch.Apply` runs unconditionally. The switch's hint, tooltip and the tab note all promise the opposite, and the HWID row sits directly above it. A user who turns it off to hide the real HWID still sends the real HWID.
2. **Every mutating patcher endpoint is a `Load()` → mutate → `Save()` read-modify-write with no lock across the pair, and the HTTP loop dispatches each request on `Task.Run`.** Pinning a file hashes the whole folder between the two calls, so the window is tens of milliseconds. Reproduced: **9 of 20 rounds lost an update**, 8 of them the pin (the user gets `200` and "Эталон обновлён", the file stays unpinned), one the master-off flip.

Verified, not assumed: `dotnet build` 0 errors / the same 2 pre-existing warnings, `node --check` clean, the three new tests green (187 ms). The two reproductions below ran against the real `Wizard.Launcher.Core` assembly.

## Critical Issues

### CR-01: The "Патч" switch claims to gate HWID; it gates only cheats

**File:** `src/Wizard.Launcher.App/wwwroot/app.js:1893`, `:1897`, `:711`; contradicted by `src/Wizard.Launcher.Core/Models.cs:73`, `LaunchPlan.cs:54-56`, `LoaderHost.cs:127-148`
**Issue:** P1's WR-11 resolved this by *rewording the model comment* to "false глушит только их. Патч HWID идёт всегда." P2 then reintroduced the lie in the UI, in three places:

- card hint: `profile.patcher ? "HWID и читы включены" : "окно уйдёт без патча"`
- card tooltip: `"Патчить HWID и инжектить читы при запуске"`
- patcher tab note: `"У профиля выключен патч: ни HWID, ни читы в окно не попадут."`

The code:

```csharp
// LaunchPlan.cs — unconditional, profile.Patcher never consulted
env["WIZARD_HWID"] = profile.Hwid!;
env["ROBUST_AUTH_ALLOW_HWID"] = "1";
```

```csharp
// LoaderHost.cs — unconditional, and a failure aborts the launch
patch = HwidPatch.Apply(client, ResolveClientType(client), PatchLog);
if (!patch.Complete) return PatchFailureExitCode;
```

There is no `WIZARD_PATCH` env var and no `profile.Patcher` check in the child. The HWID row is rendered immediately above the new switch (`accountBody` order: `accountHint, hwidBlock, patcherBlock`), which reinforces the wrong reading. The phase goal is "everything the user sees comes from the backend" and the brief's own invariant is that the copy matches the code — here it does not, and the consequence is the launcher's headline privacy feature.

**Fix:** pick one and make the copy exact.

```csharp
// LaunchPlan.cs — gate the HWID patch the way cheats are gated
if (profile.Patcher)
{
    env["WIZARD_HWID"] = profile.Hwid!;
    env["ROBUST_AUTH_ALLOW_HWID"] = "1";
}
```

and in the loader skip `HwidPatch.Apply` when `WIZARD_HWID` is absent (the existing `if (!patch.Complete)` path then must not run). If gating is deferred instead, reword to what is true today:

```javascript
hint.textContent = profile.patcher ? "читы включены, HWID патчится всегда" : "читы выключены, HWID патчится всегда";
toggle.title = "Инжектить читы профиля при запуске (HWID патчится всегда)";
off.textContent = "У профиля выключен патч: читы в окно не попадут. HWID патчится всегда.";
```

### CR-02: `pin` and `master` lose each other's writes — `Load()`/`Save()` is not atomic and requests run concurrently

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:236` (dispatch), `:893-900` (pin), `:922-924` (master), `:933-942` and `:968-981` (select/enabled); `src/Wizard.Launcher.Core/CheatCatalog.cs:209-262`
**Issue:** every patcher writer does `var settings = catalog.Load();` … `catalog.TrySave(settings with { … });`. `Save` serializes the **whole** record (version, master, selected, enabled, pins), and `CheatCatalog._lock` covers each call but not the pair. `LoopAsync` starts each request on `_ = Task.Run(...)`, so two clicks issue two interleaved read-modify-write cycles and the later `File.Move` wins with the earlier one's stale copy. `Pin` re-scans the entire folder between the two calls, so the losing window is the full hash pass, not microseconds.

Reproduced against the real catalog (`Load` → `Pin` → `TrySave` vs `Load` → `TrySave(master:false)`), 20 rounds:

```
round 0: pin=True  masterOff=False  <-- lost update
round 1: pin=False masterOff=True   <-- lost update
...
lost updates: 9/20
```

Consequences, both silent to the user: the pin is dropped while the response says `state: "ok"` and the toast says "Эталон обновлён" (so the cheat still will not load), or the master kill-switch is flipped back on while the switch renders "off" from the response. The same defect already existed for `select`/`enabled`, but P2 adds two more writers and puts three of them on one screen.

**Fix:** make the read-modify-write atomic. The cheapest correct version is a mutation method on the catalog that takes the existing lock for the whole cycle:

```csharp
public CheatSettings Update(Func<CheatSettings, CheatSettings> mutate)
{
    lock (_lock)
    {
        var next = mutate(Load());   // Load/Save take _lock re-entrantly on the same thread
        Save(next);
        return next;
    }
}
```

then `catalog.Update(s => s with { Master = enabled.GetBoolean() })` and, for pin, `catalog.Update(s => catalog.Pin(s, entry.Id))`. Add a test that fires `pin` and `master` concurrently (or that calls `Update` from N threads) and asserts both survive.

## Warnings

### WR-01: `pin` answers 500 instead of 404 when the file vanishes between `Find` and `Pin`

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:895-906`
**Issue:** `entry` comes from `catalog.Find(id)`; `Pin` then scans again and only records a pin if it still finds the file. `pinned.Pins![entry.Id]` is therefore not guaranteed to exist. Reproduced by deleting the file between the two calls:

```
THROWS KeyNotFoundException: The given key 'alpha' was not present in the dictionary.  (handler -> 500, not 404)
```

The window is a second full-folder hash pass, so an Explorer delete or an AV quarantine during it is realistic. The user sees "Внутренняя ошибка лаунчера" instead of "Такого файла нет в папке читов".
**Fix:** read the pin back defensively and return the 404 the `entry is null` branch already produces:

```csharp
var pinned = catalog.Pin(settings, entry.Id);
if (pinned.Pins is null || !pinned.Pins.TryGetValue(entry.Id, out var sha))
    throw new ApiException(404, "not_found", "Файл исчез из папки читов.");
catalog.TrySave(pinned);
return await WriteJsonAsync(response, 200, new { id = entry.Id, state = "ok", sha256 = sha });
```

### WR-02: Both writers return success even when the settings file was not written

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:900`, `:924`
**Issue:** `TrySave` swallows `IOException`/`UnauthorizedAccessException` and returns `false`; both handlers discard the result. On a locked or read-only `patcher.json` the UI gets `200`, paints the new state and toasts success, while the file still holds the old value — the next `/patcher/dlls` silently reverts it. `pin` even reports the new `sha256` as fact.
**Fix:** report it: `var saved = catalog.TrySave(pinned);` and include `saved` in the response (the UI can then toast "не сохранилось" instead of success), or throw `409` on `false`.

### WR-03: The tab's only read 500s when the cheats folder is replaced by a file

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:873-887`; `src/Wizard.Launcher.Core/CheatCatalog.cs:73,79`
**Issue:** `Directory.CreateDirectory(_folder)` and `Directory.EnumerateFiles(...)` sit outside the per-file `try`, and `PatcherDllsAsync` does not wrap `Load`/`Scan`. This is exactly the case P1's CR-01 hardened on the launch path; the read path was left. Reproduced:

```
Scan THROWS IOException: Cannot create '…\cheats' because a file or directory with the same name already exists.  (GET /v1/patcher/dlls -> 500)
```

`pin` and `GET /patcher/master` fail the same way (both reach `Scan` through `Find`/`CurrentPins`). The tab degrades to "Не удалось прочитать папку: Внутренняя ошибка лаунчера." with no way to recover from inside the tab.
**Fix:** catch the same set P1 used (`IOException`, `UnauthorizedAccessException`, `ArgumentException`) in `PatcherDllsAsync` and return `200 { entries: [], master, selected: null, enabled: [], broken: "…" }` so the screen can say what is wrong.

### WR-04: A cheat that is enabled *and* `changed` can never be turned off

**File:** `src/Wizard.Launcher.App/wwwroot/app.js:607`, `:617`
**Issue:** `blocked` is true for any state other than `"ok"`, and `toggle.disabled = !profile || blocked` — including when `on()` is already true. Turning injection **off** does not need the baseline, yet the switch is dead. The row then reads as "on" while the launch will drop the file (`LaunchPlan.EnabledCheats` requires the hash match), and the only way out is to re-pin — which trusts the very bytes the user may want to reject first.
**Fix:** only block turning *on*:

```javascript
const blocked = !entry || (entry.state !== "ok" && !on());
toggle.disabled = !profile || blocked;
```

and keep the title text for the on-direction.

### WR-05: A failed `/patcher/select` leaves the picker and the toggle describing different files

**File:** `src/Wizard.Launcher.App/wwwroot/app.js:642-651` vs `:605`, `:619`
**Issue:** `select.value` changes immediately on user input, but `entry`, `blocked`, the `on` class and `toggle.onclick` were captured for the *previous* value; they are only refreshed by the `paint(data)` inside `.then`. On a rejected request (file deleted, settings locked) the dropdown shows file B while the toggle still toggles file A and the toast names file A.
**Fix:** repaint (or at least rebind) in the catch as well: `.catch((err) => { toast(err.message); paint(data); })` — or restore `select.value = data.selected || data.entries[0].id` before returning.

### WR-06: The three new tests cover only the happy paths; the 404 and 400 branches could be deleted without a failure

**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs:2081-2118`
**Issue:** `Dlls_reports_changed_state` and `Pin_updates_state_to_ok` do fail for the right reason — dropping `settings.Pins` from `PatcherDllsAsync` flips the first to `unpinned`, and dropping the `Pin` call leaves the second at `changed`. `Master_round_trip` fails if the save is dropped or inverted, and master's effect on the launch is covered separately (`PatcherLaunchTests:64`). What is **not** covered:

- `POST /v1/patcher/pin` with an unknown id (the `if (entry is null) throw 404` branch at `LauncherServer.cs:896`), and with a missing/non-string `id`;
- `POST /v1/patcher/master` with `{}` / `{"enabled":"true"}` (the 400 at `:917-920`) — without it `enabled.GetBoolean()` throws `InvalidOperationException` and yields a 500;
- no test asserts the `pin` response body, so a handler that returned `state:"ok"` for the wrong id would pass.

`Pin_updates_state_to_ok` also sets up through the catalog helper rather than the endpoint, so the endpoint's own persistence is only inferred from the follow-up GET.
**Fix:** three small tests — `Pin_unknown_id_returns_404`, `Pin_without_body_returns_400`, `Master_wrong_type_returns_400` — asserting the status via `SendRaw` and the `error` code, plus one asserting the `sha256` in the pin response equals the file's hash.

### WR-07: Removing `checkIntegrity` drops the launcher's own web-asset check with no replacement

**File:** `src/Wizard.Launcher.App/wwwroot/app.js` (deleted `checkIntegrity`, formerly `:536-552`); footer now at `:759-763`
**Issue:** 2.5's goal names only `patcherState`/`checkIntegrity` as removable, and the check was doing something the new DLL integrity check does not: it probed `index.html, app.js, app.css, chrome.css, field.js, networks.json` and reported the missing ones. The footer's "Целостность веб-файлов" line is gone too, so the word "целостность" now means only cheat DLLs. `networks.json` is the concrete loss — its absence silently removes the "Похожие" button (`app.js:300`), and nothing surfaces that any more.
**Fix:** either keep a minimal asset probe behind the existing "Обновить" button (six `HEAD`s, one toast), or add one footer line that names the source of truth for web files and accept the loss explicitly.

### WR-08: `Scan()` now defaults to "no pins", and the launch path re-implements `StateOf` instead of using it

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:69`, `:475-480`; `src/Wizard.Launcher.Core/LaunchPlan.cs:134-148`
**Issue:** `Scan(IReadOnlyDictionary<string,string>? pins = null)` silently reports every entry as `unpinned` for the five existing callers that pass nothing (`LaunchPlan:134`, `LauncherServer:934,969,1022`, `ProfileStore:801`). Today all of them happen to ignore `State`, so nothing breaks — but `EnabledCheats` then re-derives the identical comparison by hand (`settings.Pins.TryGetValue` + `string.Equals(entry.Sha256, pin, …)`). Two implementations of the integrity rule will drift: the next state value, or a change to the comparison, updates `StateOf` and leaves the launch path behind, and a future `Scan()` caller that forgets the argument gets a plausible-looking wrong answer rather than a compile error.
**Fix:** make the pins argument required (the one-argument call sites all have `settings` in scope anyway) and let `EnabledCheats` consume the field: `if (entry is null || entry.State != "ok") continue;`.

## Info

### IN-01: `POST /v1/patcher/enabled` has no client any more

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:365`, `:952-989`
**Issue:** the P2.2 toggle PATCHes `/profiles/:id` instead, and no test exercises the endpoint either — it is now reachable only by hand. Its comment still calls it "тумблер «Инжект» на выбранном файле", and it still writes the global `enabled` list that the launch ignores.
**Fix:** delete it in a later phase (with `CheatSettings.Enabled`/`Selected`), or keep it and document it as the legacy path.

### IN-02: `GET /v1/patcher/master` exists only for the test

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:910-911`
**Issue:** the UI reads `master` from `/patcher/dlls`, so the GET has no production caller; only `Master_round_trip` uses it.
**Fix:** fine to keep (it makes the round-trip assertable) — worth a comment saying so.

### IN-03: The file details and the integrity chip render *above* the picker that selects the file

**File:** `src/Wizard.Launcher.App/wwwroot/app.js:669`, `:703` vs `:706`; `.patcher` is a plain grid (`app.css:575-579`)
**Issue:** `box.append(details)` and `box.append(integrity)` run before `box.append(row)`, so the size/hash/unsigned line and the chip sit above the dropdown. PLAN.md's patcher layout puts them *under* the row. Pre-existing in P1, but 2.3/2.4 rewrote this block and added a second misplaced line.
**Fix:** move both appends after `box.append(row)`.

### IN-04: A linked DLL reports `state: "ok"` and counts as "готовы к инжекту", but the launch refuses it

**File:** `src/Wizard.Launcher.Core/CheatCatalog.cs:79-124` vs `:340-364`; footer at `app.js:762`
**Issue:** `Scan` enumerates and hashes without the containment check that `Resolve` applies (P1 WR-02 made a link leaving the folder fail the boundary). A file symlink to outside the folder is listed, pinnable, chips as "цел" and is included in "N готовы к инжекту" — then `Resolve` returns `null` and the loader logs `нет файла`. (Not verifiable here: the sandbox has no symlink privilege, so this is read off the code.)
**Fix:** mark such entries (`state: "outside"` or `HasContract`-style flag) or run the containment test inside `Scan` and skip them.

### IN-05: With the master switch off, the launch progress says "Читы: нет подходящих"

**File:** `src/Wizard.Launcher.Core/Sessions.cs:623`
**Issue:** `EnabledCheats` returns `[]` for master-off, so the note reads as "nothing matched" rather than "muted by the master switch". The new switch makes this state trivially reachable.
**Fix:** return the reason from `EnabledCheats` (or check `Master` in `Sessions`) and say "Читы: заглушены мастер-флагом".

### IN-06: `ReadIdAsync` does not trim

**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:1007-1015`
**Issue:** `Find` compares ids case-insensitively but not trimmed, so `{"id":" alpha "}` 404s, while the `cheats` PATCH path trims every id. Two neighbouring readers of the same value disagree.
**Fix:** `value.GetString()?.Trim()`.

---

_Reviewed: 2026-11-08_
_Reviewer: gsd-code-reviewer (DeepSeek V4.1 Flash, adversarial pass)_
_Depth: deep_
