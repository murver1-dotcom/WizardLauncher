# Phase 1 Context: HWID always spoofed, unique per profile

## Decisions (locked)

- **D-01** — HWID is spoofed on **every** launch of **every** profile. There is no "off" mode in this phase. The real HWID must never be sent, not even as a fallback.
- **D-02** — The HWID is unique per profile and stable across launches. Regenerating rotates only that profile.
- **D-03** — Fail-closed: if a valid per-profile HWID is missing or the patch cannot be proven installed, the launch stops with a clear error instead of starting a leaky window.
- **D-04** — Acceptance is about bans: with two windows open, a ban of one must not ban the other. This phase supplies the HWID half; IP isolation is phase 3.
- **D-05** — The patcher log records the original and the applied value for both sources on every launch, so a leak is visible after the fact.

## Established facts the planner must use

- `HwidPatch` hooks `BasicHWId` only by `Robust.Client.HWId.DummyHWId`, but `DummyHWId` actually lives in `Robust.Shared.Network` (`Robust.Shared/Network/IHWId.cs`). The current type list silently skips it.
- `ProfileStore.Add` does **not** generate a HWID. A new profile has `Hwid == null`; `LaunchPlan` then omits `WIZARD_HWID`, and `LoaderHost` catches the patch failure and continues — a silent real-HWID leak.
- `HwidPatch.Apply` returns `bool`, but `LoaderHost` ignores the result.
- Robust reads `GetLegacy()` for the game server and `GetModern()` for the auth server (`NetManager.ClientConnect.cs:195-214`); modern is `0 + 32` bytes (`BasicHWId.cs:25-35`). Both must be hooked.
- `ROBUST_AUTH_ALLOW_HWID` defaults to `true` only when absent (`AuthManager.cs:34,58-61`), so the launcher must set `1` explicitly.
- `HwidSwap`/`HwidRegistry` exist but are dead code; registry swapping is not per-window and stays only as an optional fallback, not the primary mechanism.

## Files that matter

- `src/Wizard.Launcher.Core/HwidPatch.cs` — add Dummy namespace, require BasicHWId + both methods, log original vs applied
- `src/Wizard.Launcher.Core/LoaderHost.cs` — turn the caught patch call into a fail-closed gate
- `src/Wizard.Launcher.Core/ProfileStore.cs` — auto-generate on create, backfill migration, duplicate check
- `src/Wizard.Launcher.Core/LaunchPlan.cs` — always set `WIZARD_HWID` and `ROBUST_AUTH_ALLOW_HWID=1`, throw if HWID missing
- `src/Wizard.Launcher.Core/Sessions.cs` — surface the refusal as an API error and progress message
- `src/Wizard.Launcher.App/wwwroot/app.js` — show HWID state / regenerate already exists; only minimal wiring
- `tests/Wizard.Launcher.Tests/LauncherTests.cs` — tests for all of the above

## Discretion

- Error code names and whether duplicate manual HWIDs are rejected (preferred) or auto-suffixed.
- Whether `HwidSwap` is kept, removed, or turned into a documented fallback.
- Whether patch verification uses a reflection smoke test in the child process before `Main`.

## Out of scope

- IP isolation, WireGuard, SOCKS5 relay changes (phase 3).
- Patcher UI/backend (phase 4).
- Design work.
