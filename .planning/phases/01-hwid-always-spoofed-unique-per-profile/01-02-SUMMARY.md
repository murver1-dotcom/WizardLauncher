# 01-02 SUMMARY — Four-site patch proof

**Wave:** 2 · **Status:** done

## What shipped

- `HwidPatch.RequiredSites`: `BasicHWId.GetLegacy/GetModern` and the correctly namespaced `Robust.Shared.Network.DummyHWId.GetLegacy/GetModern`.
- `HwidPatchResult` with `Sites`, `Hooked`, `Complete`; a missing type or method records an unhooked site instead of being skipped.
- Cross-assembly resolver (client assembly + loaded `Robust.Shared`), overload without a resolver kept for callers.
- Real value read and logged per site before hooking; every call logs `оригинал → подставлено`; no auth token in the log.
- Legacy returns the 32 applied bytes, modern returns `0x00` + 32 bytes; each call clones.
- `UnhookAll()`; re-apply unhooks first, so no double detour and no double modern prefix.

## Verification

Dynamic `Reflection.Emit` harness with the exact production type names. `dotnet test` — 76/76 at this point; log, shape, unhook and idempotence cases green.
