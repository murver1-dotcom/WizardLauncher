# 01-01 SUMMARY — HWID invariant in the store

**Wave:** 1 · **Status:** done

## What shipped

- `Hwid.GenerateUnique(isTaken, maxAttempts = 8)` — bounded retry, 500 `hwid_failed` on exhaustion.
- `ProfileStore.Add` generates a unique HWID, `HwidSource = generated`, timestamp set.
- `SetManualHwid`, `SetGeneratedHwid` and `SaveProfile` reject a value owned by another profile with 409 `duplicate_hwid` naming the owner.
- Constructor backfill `BackfillHwids()` repairs missing, invalid and duplicate values once, through the existing atomic save so `profiles.enc.bak` is kept; a failed backup keeps the repaired HWID in memory.

## Verification

`dotnet test` — 68/68 at this point; new tests: generation retry/limit/first-hit, auto-gen on create, duplicate guards x3, backfill x4 (idempotent, duplicates, no-bak, invalid).
