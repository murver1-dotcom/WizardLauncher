<!-- layer: doc | responsibility: master execution plan from audit/master-plan -->
# PLAN — WizardLauncher (audit master)

Date: 2026-11-09. Branch: `audit/master-plan`. Replaces the P0–P10 master plan archived at `docs/vault/plan-master-execution.md`. Findings: `docs/vault/audit.md`.

## 0. Goal

Close the remaining isolation and host defects proven by the audit, without weakening HWID fail-closed or the loader env contract. Patcher core (id resolve, pins, status) is already green — do not redo it.

## 1. What must not change

- **HWID fail-closed.** 4 sites; incomplete patch → exit code 5; `ROBUST_AUTH_ALLOW_HWID=1` when patcher is on.
- **Preflight mandatory**; configured egress must never silently fall back to direct.
- **Closed egress type set**; branch only on `EgressType`.
- **Secrets never reach the UI** (tokenValid / presence only); mask in logs.
- **`NO_PROXY=127.0.0.1,localhost`** with any proxy env.
- **Cheat resolution stays inside the cheats folder**.
- **ZipBackend seekable**; one bad cheat does not kill others.
- **Duplicate HWID → 409**; store atomic + DPAPI; one profile — one process gate.
- **API loopback + `X-Wizard-Token`**.
- **Loader contract:** `--loader`, `WIZARD_HWID`, `WIZARD_PROFILE_ID/NAME`, `WIZARD_PLUGINS`, exit code 5.
- **Do not weaken existing tests.** No UI polish in this plan.

## 2. Verification contract

1. Failing test first (or named artefact).
2. `dotnet build Wizard.Launcher.slnx` — 0 errors, ≤2 warnings.
3. `dotnet test Wizard.Launcher.slnx` — all green; state count in commit if tests are deleted with dead code.
4. Leak check when touching VPN/proxy/isolation/tokens/accounts/patcher:  
   `python tools/poc/socks5-udp-test.py --proxy 127.0.0.1:<port> --user <u> --pass <p> --target 1.1.1.1:53` → `UDP ASSOCIATE: OK`, plus `sing-box check -c`.
5. One English commit per iteration: `type(scope): imperative`.

## 3. Iterations

### I1 — Content never races onto direct egress
- **Goal:** when an egress `HttpClient` is provided, manifest and blobs use only that client (no `_http` race).
- **Files:** `src/Wizard.Launcher.Core/ContentCache.cs`
- **Test first:** `Content_with_egress_does_not_use_direct_http`
- **Verify:** build, test, leak-check
- **Commit:** `fix(content): never race content download onto direct egress`
- **Depends:** —

### I2 — Single instance
- **Goal:** second process focuses the first and exits; `profiles.enc` is never dual-written.
- **Files:** `src/Wizard.Launcher.App/Program.cs`, `src/Wizard.Launcher.Core/Windows.cs` (or host helpers), `tests/.../HostTests.cs`
- **Test first:** `Second_instance_exits_with_code`
- **Verify:** build, test
- **Commit:** `fix(host): single instance mutex and focus`
- **Depends:** I1

### I3 — Launch store races
- **Goal:** token refresh uses point setters (`SetToken` / expire), not full `SaveProfile` snapshots; stop during launch cannot spawn a second window.
- **Files:** `src/Wizard.Launcher.Core/Sessions.cs`, `ProfileStore.cs`
- **Test first:** `Egress_patch_during_launch_survives_token_refresh` (or equivalent); gate regression
- **Verify:** build, test, leak-check
- **Commit:** `fix(session): close launch-time store races`
- **Depends:** I2

### I4 — WireGuard DNS and domain cover
- **Goal:** `DNS =` from the WG config reaches sing-box; a domain Endpoint without covering AllowedIPs is rejected (not `Unknown` pass).
- **Files:** `src/Wizard.Launcher.Core/VpnLink.cs`, `SingBoxRunner.cs` if needed
- **Test first:** `Wg_dns_block_is_emitted`; `Wg_domain_endpoint_without_cover_is_rejected`
- **Verify:** build, test, `sing-box check`, leak-check
- **Commit:** `fix(vpn): honour wireguard dns and cover check`
- **Depends:** I3

### I5 — StopAll off the UI thread
- **Goal:** closing the form does not hang on `Task.WaitAll` for teardowns.
- **Files:** `src/Wizard.Launcher.Core/Sessions.cs`, `src/Wizard.Launcher.App/MainForm.cs`
- **Test first:** `StopAll_does_not_wait_on_the_caller_thread`
- **Verify:** build, test
- **Commit:** `fix(session): stop waiting on the ui thread`
- **Depends:** I4

### I6 — Dead code and vault sync
- **Goal:** remove unused `TunnelRelay`, `WireguardTunnel`, `WireguardConfig`, `HwidSwap`, `HwidRegistry` and their tests; mark C1/C2/M8/M9 CLOSED in vault notes.
- **Files:** those types, related tests, `docs/vault/next-steps.md` (or a short CLOSED section)
- **Tests:** delete only with the dead code; state new count in the commit message
- **Verify:** build, test
- **Commit:** `refactor: drop dead tunnel and registry code`
- **Depends:** I5

## 4. Out of scope

- UI visual pass / DESIGN polish
- Stealth removal of `WIZARD_HWID` from env (invariant — ask owner first)
- AmneziaWG support
- Full P6 engine hardlink/GC redesign (not in audit OPEN high list)

## 5. Stop conditions

Dirty tree at start; iteration would change a must-not-change invariant; two failed fix attempts on the same issue — log root cause and move on.
