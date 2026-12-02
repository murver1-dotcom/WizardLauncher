# Requirements

## HWID

- **HWID-01** — A profile always has a HWID: generated automatically on create and backfilled for legacy stores, saved atomically with `.bak`.
- **HWID-02** — HWID is unique per profile; a manual value that duplicates another profile is rejected or visibly resolved.
- **HWID-03** — Launch is fail-closed: no valid spoofed HWID or no successful dual hook means no window, with a readable 4xx/5xx error.
- **HWID-04** — Both `Robust.Client.HWId.BasicHWId.GetLegacy`, `.GetModern` and `Robust.Shared.Network.DummyHWId.*` are hooked; 32 bytes legacy, `0 + 32` bytes modern.
- **HWID-05** — `ROBUST_AUTH_ALLOW_HWID=1` is always set, and patcher logs record original vs applied values per launch without secrets.
- **HWID-06** — Live proof: two windows, distinct HWID, ban of one does not affect the other.

## Network

- **NET-01** — Each window has its own egress address (SOCKS5 UDP relay or per-profile tunnel), verified via the egress endpoint.

## Patcher

- **PATCH-01** — Patcher enable is stored per profile and influences launch; integrity endpoint returns real file hash results.

## Pentest (Phase 5)

- **PENT-01** — `docs/vault/pentest/protocol-map.md` maps the wire: handshake byte-for-byte, message catalog, version string, channels, transfer protocol; `parse_lidgren.py` decodes a captured session.
- **PENT-02** — `attack-surface.md` inventories every NetMessage and EntityEventArgs (RT + forks) with handler + validation; the FromClient mechanism is pinned with `file:line`; public precedents recorded with sources; a ranked shortlist exists.
- **PENT-03** — `tools/pentest/NetFuzz/` speaks the target protocol (real handshake) and runs a raw framing sweep (ids, sizes, truncation, re-handshake, reconnect) against both targets; `fuzz-results.md` records each crash/hang/disconnect with a repro command or an honest negative.
- **PENT-04** — `event-validation.md` is a trust matrix: every shortlisted event fired with crafted inputs (extreme values, foreign/dead EntityUids, junk prototype names, chat format tags) and the server reaction recorded; which fields the server trusts is explicitly answered.
- **PENT-05** — `auth-content.md` determines: auth endpoint (U2), token replay/reuse, HWID swap mid-session, TFA/session behavior, encryption handshake, ed25519/engine.zip, client.zip tamper, manifest/YAML trust direction, server browser, admin web/ICK (U9), and what anticheat runs (U5).
- **PENT-06** — `forks.md`: Gub/Corvax custom surface extracted via ghidra (strings + decompilation) and cross-checked with Goob/Corvax reference source; public Gub/Corvax repo answered (U4); Goob 34+ events audited; ≥3 live fork probes with recorded reactions.
- **PENT-07** — `dupes-races.md`: each race class (SourceTick reordering, pickup/drop double-ownership, disconnect-while-holding, lag spike, round-restart, sequence manipulation) scripted as an N-repeat repro with measured item delta and 1-run repro for each confirmed dupe.
- **PENT-08** — `Wizard.Cheats.Protocol.dll` in the 03.2 cheat folder: ≥3 confirmed vulnerabilities shipped as working toggles in a "Protocol cheats" menu section; ≥1 "ultimate" cheat changes the server's own state, proven from a vanilla second client or the server log; `cheats.md` maps each cheat to its evidence.
