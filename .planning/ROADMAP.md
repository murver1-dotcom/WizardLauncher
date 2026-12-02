# Roadmap: WizardLauncher

**Source of truth: `PLAN.md`.** Ordering, scope, problems and verification live there; this file only mirrors phases for execution. On any contradiction `PLAN.md` wins. `docs/roadmap.md` is a retired stub.

## Overview

M1 delivers identity isolation: several windows on one PC, each with its own account, HWID and egress IP; a ban of one window must not reach the others. Phase 1 makes HWID spoofing unconditional and unique. Phase 2 proves it live. Phase 3 does egress. M2 then wires the patcher screen to a real backend.

## Phases

- [x] **Phase 1: HWID always spoofed, unique per profile** - no launch without a valid spoofed HWID, no silent leak of the real one
- [x] **Phase 2: Live multi-window HWID proof** - two windows, distinct HWID, one ban does not touch the other
- [x] **Phase 3: Egress isolation** - per-profile SOCKS5 UDP relay / WireGuard
- [x] **Phase 3.1: Egress hardening (INSERTED)** - close the egress audit findings: no port race, no orphaned children, honest checks, no silent direct fallback
- [ ] **Phase 3.2: Own cheat client (INSERTED)** - injector for local tests, wallhack, middle-click melee aim, launcher-side GUI
- [ ] **Phase 4: Patcher backend** - per-profile toggle, real integrity check, screen wiring
- [ ] **Phase 5: SS14 server pentest → cheat exploits (INSERTED)** - pentest live SS14 servers (Gub/Corvax fork primary, vanilla fallback), confirm protocol vulnerabilities, ship them as a new "protocol exploit" cheat class in the 03.2 menu
## Phase Details

### Phase 1: HWID always spoofed, unique per profile
**Goal**: Every launched window presents a per-profile HWID to the game server and to the auth server, and the real machine HWID can never be sent.
**Depends on**: Nothing (first phase)
**Requirements**: [HWID-01, HWID-02, HWID-03, HWID-04, HWID-05]
**Success Criteria** (what must be TRUE):
  1. Creating a profile immediately assigns it a unique valid HWID; an old store without HWID is backfilled once and saved with `.bak`.
  2. A launch is refused with a clear error if the HWID is missing, invalid or the patch could not be installed on both legacy and modern sources.
  3. `patcher.log` shows the original value and the substituted value for both `GetLegacy` and `GetModern`, and the substituted value always equals the profile HWID.
  4. `ROBUST_AUTH_ALLOW_HWID=1` is set explicitly and manual HWIDs cannot silently duplicate another profile.
  5. Two profiles have different HWIDs across repeated launches; regenerating one does not change the other.
**Plans**: 3 plans
Plans:
- [x] 01-01-PLAN.md вЂ” HWID invariant in the store: auto-generate, backfill with `.bak`, 409 on duplicates
- [x] 01-02-PLAN.md вЂ” four-site patch proof, real-vs-applied logging, correct 32/33-byte shapes
- [x] 01-03-PLAN.md вЂ” fail-closed launch gate, unconditional `ROBUST_AUTH_ALLOW_HWID=1`, card state

### Phase 2: Live multi-window HWID proof
**Goal**: Two windows on one server carry distinct HWIDs, and a ban of one leaves the other alive.
**Depends on**: Phase 1
**Requirements**: [HWID-01, HWID-05]
**Success Criteria** (what must be TRUE):
  1. `patcher.log` shows a different substituted HWID per window, both equal to their profile values.
  2. Banning one account disconnects only that window; the neighbour stays `InGame`.
  3. The banned account is denied on reconnect with the ban reason.
**Plans**: 1 plan
Plans:
- [x] live run on local vanilla server `295.0.1`, evidence in `docs/vault/hwid-live-test.md`

### Phase 3: Egress isolation
**Goal**: Each window leaves through its own proxy/tunnel address.
**Depends on**: Phase 1
**Requirements**: [NET-01]
**Success Criteria** (what must be TRUE):
  1. Two windows report different egress IPs through the egress endpoint.
  2. A launch without a proven, different egress IP is refused with a readable error and starts no window.
  3. With a tunnel egress, TCP, UDP and auth all leave through the profile's own sing-box instance; a stored proxy is ignored.
  4. An active system VPN is reported as a warning and left running.
**Plans**: 3 plans
Plans:
- [x] 03-01-PLAN.md — typed egress: model, migration, per-protocol validation, PATCH/DELETE, protocol selector UI
- [x] 03-02-PLAN.md — standalone sing-box path, fail-closed preflight proof, per-profile lifecycle, system-VPN warning
- [x] 03-03-PLAN.md — live verification runbook with playit.gg and the ban matrix (docs)

### Phase 3.1: Egress hardening (INSERTED)
**Goal**: An egress check describes the egress it was run for, and nothing about a tunnel fails silently: no stolen port, no orphaned client, no invisible sing-box crash, no quiet direct fallback.
**Depends on**: Phase 3
**Requirements**: [NET-01]
**Success Criteria** (what must be TRUE):
  1. A sing-box local port is leased until process start and a lost race retries with a fresh port; a failed start leaves no process and no tunnel directory.
  2. Cancelling during the patch gate, or a sing-box exit mid-session, kills the client tree before the relay is disposed and closes the window with a visible error.
  3. Every check carries an egress signature; a result for a superseded egress is dropped, and both check paths persist identically.
  4. `POST /v1/profiles/{id}/egress/test` proves a draft egress without saving it.
  5. The preflight runs under the per-profile gate, so one profile never runs two sing-box instances.
  6. A reconnect from a new client port is followed (bounded at 4 endpoints); a WireGuard `AllowedIPs` that excludes the server is rejected; a port-less tunnel address is normalized and a tunnel that cannot get a port is announced as launched without egress.
**Plans**: 3 plans
Plans:
- [x] 03.1-01-PLAN.md — runner: port lease with retry, executable cache, tunnel dir cleanup, unexpected-exit signal
- [x] 03.1-02-PLAN.md — relay newest-sender table, association dispose, AllowedIPs guard, SS obfs, vmess regression
- [x] 03.1-03-PLAN.md — egress signature and stale drop, draft test endpoint, gated preflight, kill-before-dispose, watchdog, address normalization

### Phase 3.2: Own cheat client (INSERTED)
**Goal**: Our own client-side modules attach to a live client, draw players through walls, and land middle-click-selected melee targets automatically at the equipped weapon's cadence, with the menu living in the launcher instead of in the game.
**Depends on**: Phase 1 (loader host, HWID seam)
**Requirements**: [CL-01..CL-06]
**Success Criteria** (what must be TRUE):
  1. A client started outside the launcher can be attached by PID; the same module also loads through `DOTNET_STARTUP_HOOKS`.
  2. Toggling a flag in the launcher panel changes the running client within one frame and the panel shows live client state.
  3. Living players are outlined through walls, with name and distance, and survive a round restart.
  4. MMB selects a target and outlines it; inside the equipped weapon's range, light attacks fire at the weapon's own rate and stop when range or line of sight is lost.
  5. RMB on a player offers `Захватить цель` and `Статистика`; the stats card is honest about unknown fields.
  6. Our assembly is absent from the client's assembly, module and entity-system enumerations, and a game screenshot contains no overlay.
**Plans**: 7 plans
Plans:
- [x] 03.2-01-PLAN.md — Patcher tab (picker + open folder + toggle), cheat folder, catalogue, tolerant in-process loader
- [ ] 03.2-02-PLAN.md — external attach: `hostfxr` shim, PID injector, startup hook
- [ ] 03.2-03-PLAN.md — overlay host, named-pipe bridge, cheat section in the launcher
- [ ] 03.2-04-PLAN.md — ESP: entity query, box/name/distance, occlusion toggle
- [ ] 03.2-05-PLAN.md — MMB selection, melee gate, light-attack detour, driver
- [ ] 03.2-06-PLAN.md — context-menu verbs, stats card, hit marker
- [ ] 03.2-07-PLAN.md — reflection filtering, screenshot suppression, loader-host teardown

### Phase 4: Patcher backend
**Goal**: The design's patcher screen controls real behavior.
**Depends on**: Phase 1
**Requirements**: [PATCH-01]
**Success Criteria** (what must be TRUE):
  1. The toggle persists per profile and changes launch behavior; integrity reports real hash results.
**Plans**: TBD

### Phase 5: SS14 server pentest → cheat exploits (INSERTED)
**Goal**: Pentest the live local SS14 servers (Gub/Corvax fork = primary, vanilla = fallback), map the
protocol attack surface, confirm exploitable vulnerabilities with reproducible scripts, and turn the
best of them into a new "protocol exploit" cheat class in our cheat client (phase 03.2) — including at
least one "ultimate" cheat where the **server's own state changes** (not client-side paint).
**Depends on**: Phase 3.2 (cheat-client loader = the exploit vehicle)
**Requirements**: [PENT-01..PENT-08]
**Success Criteria** (what must be TRUE):
  1. `docs/vault/pentest/protocol-map.md` exists: handshake byte-for-byte, message catalog, version string, channels, transfer protocol.
  2. ≥ 3 confirmed exploitable vulnerabilities (crash / state corruption / client-trusted field / dupe / untrusted prototype), each with a reproducible script + evidence file in `docs/vault/pentest/`.
  3. 2-3 confirmed vulnerabilities are working cheats in the 03.2 launcher panel ("Protocol cheats" section), each verified by server state (second client / server log), not client pixels.
  4. At least one "ultimate" cheat: the server's own state changes as a result of client-sent protocol data (teleport accepted, dupe produced, or item spawned). If unreachable, the phase report states which candidate came closest and why.
**Plans**: 8 plans
Plans:
- [ ] 05-01-PLAN.md — protocol recon: bring targets up, capture + decode a full session, `protocol-map.md` + `parse_lidgren.py`
- [ ] 05-02-PLAN.md — static attack surface: NetMessage/EntityEventArgs inventory, FromClient pin-down, public precedents, shortlist
- [ ] 05-03-PLAN.md — NetFuzz harness (handshake + raw framing sweep) against both targets, `fuzz-results.md`
- [ ] 05-04-PLAN.md — entity event validation matrix: crafted events → server trust map, `event-validation.md`
- [ ] 05-05-PLAN.md — auth & content pipeline: token replay, HWID swap, ed25519, client.zip, admin web/ICK, anticheat, `auth-content.md`
- [ ] 05-06-PLAN.md — fork-specific: Gub/Corvax decompilation (ghidra) + Goob audit + live probes, `forks.md`
- [ ] 05-07-PLAN.md — dupes & races: SourceTick reordering, pickup/drop, disconnect, restart — N-repeat repro matrix, `dupes-races.md`
- [ ] 05-08-PLAN.md — cheat conversion: confirmed vulns → `Wizard.Cheats.Protocol.dll` (new cheat class) + ultimate proof from a vanilla second client, `cheats.md`

## Progress

| Phase | Plans Complete | Status | Completed |
|-------|----------------|--------|-----------|
| 1. HWID always spoofed | 3/3 | Complete | 2026-11-05 |
| 2. Live multi-window proof | 1/1 | Complete | 2026-11-06 |
| 3. Egress isolation | 3/3 | Complete | 2026-11-06 |
| 3.1. Egress hardening (INSERTED) | 3/3 | Complete | 2026-11-06 |
| 4. Patcher backend | 0/TBD | Not started | - |
| 5. SS14 server pentest → cheat exploits (INSERTED) | 0/8 | Not started | - |
