# 01-03 SUMMARY — Fail-closed launch

**Wave:** 3 · **Status:** done

## What shipped

- `LaunchPlan.Build` refuses with 409 `hwid_missing` / `hwid_invalid` before building anything.
- `WIZARD_HWID` and `ROBUST_AUTH_ALLOW_HWID=1` are always emitted, including auth mode `Disabled`.
- `LoaderHost.PatchFailureExitCode = 5`; the loader returns it before plugins and `Main` when the patch is incomplete or throws, and appends the reason to the loader log.
- `RealSessionRunner.EnsurePatchAppliedAsync` polls a 5 s window; exit code 5 → 500 `hwid_patch_failed`, relay and process handle released, no session recorded.
- "Проверяю HWID…" progress note; card renders "нет HWID" in error color when the value is absent.
- `HwidSwap` documented as fallback only.

## Verification

`dotnet build` — 0 errors (2 pre-existing nullable warnings). `dotnet test` — 86/86. `node --check app.js` — ok.
