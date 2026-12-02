---
phase: 03.2-cheat-client / P4
verified: 2026-11-08T14:40:00Z
status: gaps_found
score: 24/25 must-haves verified
overrides_applied: 0
re_verification:
  previous_status: gaps_found
  previous_score: 21/24
  gaps_closed:
    - "The server check goes through the exit (was: proxy profiles only, tunnel profiles went direct)"
    - "The build gate of the verification contract holds (was: 4 warnings, 2 new CS8604)"
    - "No tunnel artefact leaks on any failure path (was: File.Delete(null) aborted the directory cleanup)"
    - "Documentation: PLAN.md and egress.md now name the launcher log, not patcher.log"
  gaps_remaining:
    - "Two declared behaviours still have no test: caller cancellation of /info surfacing as OCE, and a real PrepareContentAsync through the client"
  regressions: []
gaps:
  - truth: "The behaviours this phase declares are covered by tests (PLAN §2.1)"
    status: partial
    reason: "Three of the five behaviours named in the last report are now covered (inspect-through-exit, http-proxy fallback without preflight, borrowed-tunnel handoff). Two remain unproven: no test drives a caller cancellation of `/info` to prove it surfaces as OCE and not the 502 (`Servers.cs:60` filter), and no test runs a real `PrepareContentAsync` through a client (only the plan's client is asserted; nothing moves bytes). Both are correct by trace and both are named as still open in `P4-REVIEW-FIX.md` (WR-09), but named is not justified — no reason is recorded for leaving them."
    artifacts:
      - path: "tests/Wizard.Launcher.Tests/LauncherTests.cs"
        issue: "no cancellation test; `Content_download_uses_profile_egress` (:2576-2599) downloads nothing"
      - path: "src/Wizard.Launcher.Core/Servers.cs"
        issue: "`:60` cancellation filter has no regression test"
    missing:
      - "`Info_cancellation_is_not_a_502`: cancel the token mid-request, assert OCE and not `502 egress_unreachable`"
      - "A `PrepareContentAsync` test that fetches through a local socks5 and asserts bytes arrived via that client"
deferred:
  - truth: "A tunnel profile can silently send launcher HTTP direct under `WIZARD_EGRESS_SKIP_CHECK=1`"
    addressed_in: "Phase 7.4 (PLAN.md:428 'M10, M12: skip-check and split exit')"
    evidence: "accepted as SECURITY.md T-P4-17 / LOW-2; the flag is still unobservable from the UI"
  - truth: "The local UDP relay accepts any loopback sender (ride + two-datagram steal)"
    addressed_in: "Phase 8.3 (documentation) — accepted in SECURITY.md HIGH-2"
    evidence: "SECURITY.md HIGH-2; boundary written into `egress.md:49`"
  - truth: "The hub list (`HubSource`) still goes direct"
    addressed_in: "accepted, no phase"
    evidence: "SECURITY.md T-P4-04 'accept (third party, not the game host)'"
human_verification:
  - test: "Live launch through a real VLESS/Trojan/WireGuard exit; watch the exit's own access log and `launcher.log`"
    expected: "`/info`, the engine manifest, the engine/content download and the auth refresh appear at the exit; no direct request to the game host from the home IP; the preflight baseline is the only direct call"
    why_human: "Needs a working paid exit and a live server; unit tests use fakes and never move bytes"
  - test: "Open the Servers tab with a tunnel profile selected and press the server check while watching the game host"
    expected: "The game host sees the exit IP, not the home IP"
    why_human: "Cross-host observation. Narrowed: the check's client is now proven to carry the tunnel's own port and credentials (see probe P2), so only the remote's view is left"
---

# Phase 03.2 / P4 — Egress transport: re-verification report

**Phase goal (PLAN.md:264):** the launcher's own HTTP uses the profile exit, `/info` cannot hang, and the local SOCKS is password-protected.

**Verified:** 2026-11-08
**Status:** **gaps_found** — **no blocker left**; one warning-level coverage gap and two human checks.
**Re-verification:** Yes — after the gap-closure commits `7c145fc`, `2be64b8`, `76c8568`.

## Verdict up front

**All three blockers from the previous report are closed, and closed properly** — not papered over. I re-derived each one from the code, then tried to break the fix:

1. The server check now raises a real exit through `SessionManager.CheckEgressAsync`, hands its client to `GetInfoAsync`, and tears the tunnel down through `CheckEgress` (`LauncherServer.cs:134-137`, `Sessions.cs:764-790`). The production host wires `Sessions` into the browser (`LauncherHost.cs:65`), and `app.js:3402` does send `profileId`, so the path is live, not dead code. Three mutations each fail the new test; a real sing-box probe shows the client points at the raised tunnel's own port and carries its credentials, and that both process and directory are gone afterwards.
2. The build is back to **0 errors, 2 warnings** — the two pre-existing ones (`ContentCache.cs:140`, `LoaderHost.cs:260`).
3. `TryDelete` takes `string?` and returns early (`SingBoxRunner.cs:183-186`), so `CleanupFiles(dir, configPath, null)` now reaches `Directory.Delete(dir)`. A probe that fails a start before the runner exists leaves no tunnel directory.
4. `PLAN.md:54` and `egress.md:48,50` say the credential pair lands in the launcher log and that the server check rides the exit. Both statements are true of the code, and no `patcher.log` claim survives in `egress.md`.

What keeps it from `passed` is not a defect: two behaviours the plan declares (caller cancellation, a real content download through the client) are still proven only by trace, and the fix record names them without giving a reason. Plus the two live-exit human checks.

## Observable truths

| # | Truth | Status | Evidence |
|---|-------|--------|----------|
| 1 | `/info` goes through the profile exit | ✓ VERIFIED | `Sessions.cs:652-653` builds from `preflight.LocalProxy`; `Servers.cs:48` `http ?? _http`; `Info_uses_profile_egress` asserts `127.0.0.1:1080` |
| 2 | Engine download goes through the exit | ✓ VERIFIED | `Sessions.cs:52`; `ContentCache.cs:65,84,188,225` |
| 3 | Content download goes through the exit | ✓ VERIFIED | `Sessions.cs:53`; `ContentCache.cs:157` |
| 4 | Token refresh goes through the exit | ✓ VERIFIED | `Sessions.cs:920`; `AuthClient.cs:74,117`; `IsTransportFailure` `:122-123` |
| 5 | The server check goes through the exit | ✓ VERIFIED **(was FAILED)** | `LauncherServer.cs:134-137` `Sessions.CheckEgressAsync`; `Sessions.cs:764-770` raises the preflight and builds `EgressClient(preflight, profile)`; test `Server_check_uses_profile_egress`; three mutations of the fix each fail it |
| 6 | No remaining direct client use in those paths | ✓ VERIFIED **(was FAILED)** | grep `GetAsync/PostAsync` over `Core/*.cs`: only `Servers.cs:25` (hub, accepted) and `GeoIp.cs:61` (accepted) besides the proxied call at `Servers.cs:53` |
| 7 | `/info` is bounded at 8 s | ✓ VERIFIED | `Servers.cs:43,49-50`; `Info_times_out_after_eight_seconds` |
| 8 | A user cancellation is not reported as unreachable | ✓ VERIFIED | `Servers.cs:60` filter → OCE → `LauncherServer.cs:275-277` 408. No test (gap) |
| 9 | A client timeout does not surface as a raw 408 | ✓ VERIFIED | `ContentCache.cs:205-208`, `:265-272` |
| 10 | The inbound requires per-launch credentials | ✓ VERIFIED | `SingBoxRunner.cs:225-226`; `:310-314` `users` |
| 11 | An anonymous client is refused | ✓ VERIFIED | `EgressTests.cs:36`; and by hand: leak check exits 1 with "Нет поддерживаемого метода аутентификации" |
| 12 | Wrong credentials are refused | ✓ VERIFIED | `EgressTests.cs:39` |
| 13 | The readiness probe authenticates | ✓ VERIFIED | `SingBoxRunner.cs:373-391` |
| 14 | The credentials reach the game's env | ✓ VERIFIED | `Sessions.cs:292-299` + `ProxyTester.ProxyUrl`; test covers the `LaunchPlan` branch, not `Sessions.cs:292-299` (warning) |
| 15 | The credentials reach the launcher's client | ✓ VERIFIED | `ProxyTester.cs:207-213`; `Proxy_tester_passes_credentials_out_of_band`; probe P2 reads the credential off the live handler |
| 16 | A taken tunnel is never handed twice | ✓ VERIFIED | `EgressPreflight.cs:28-34`; `Preflight_tunnel_is_handed_over_only_once` |
| 17 | A borrowed tunnel is not disposed by its owner | ✓ VERIFIED | `Sessions.cs:732` disposes only when `!preflight.Taken`; the check path mirrors it (`Sessions.cs:787`) |
| 18 | No double dispose | ✓ VERIFIED | `Interlocked` in `EgressScope`/`SingBoxRunner`/`UdpRelay`; `own` vs `tunnel` split `Sessions.cs:307-310` |
| 19 | No leak on any path | ✓ VERIFIED **(was FAILED)** | process paths unchanged and correct; directory path fixed by `TryDelete(string?)` `:183-186` + `CleanupFiles` `:424-438`; probe P1 proves a pre-runner failure leaves no directory; probe P2 proves the check path tears its tunnel down |
| 20 | A borrowed tunnel without a `LocalProxy` is handled | ✓ VERIFIED | `Sessions.cs:252-258` takes, disposes, re-raises; `Taken` stays true. Untested (warning) |
| 21 | Fail-closed `egress_same_ip` | ✓ VERIFIED | `EgressPreflight.cs:110-112`; two tests |
| 22 | Fail-closed `egress_unreachable` | ✓ VERIFIED | `EgressPreflight.cs:146-148,175-185` |
| 23 | Exit code 5 still closes the window | ✓ VERIFIED | `Sessions.cs:175-178`; two tests |
| 24 | The UDP relay is documented as unauthenticated and the code matches | ✓ VERIFIED | `egress.md:49`; `UdpRelay.cs:41,116,397-419` |
| 25 | The behaviours this phase declares are covered by tests (PLAN §2.1) | ⚠️ PARTIAL | 3 of 5 closed; cancellation-vs-502 and a real content download still absent |

**Score: 24/25**

## Break attempts

| Attempt | Result |
|---|---|
| **A tunnel profile's server check must go through the exit and leave no tunnel behind** | **Holds.** `CheckEgressAsync` raises the preflight under the request token, builds the client from `preflight.LocalProxy`, and `CheckEgress.DisposeAsync` disposes the client and the untaken preflight (`Sessions.cs:784-789`); `await using` in `InspectAsync` covers the throw path, and `CheckAsync`'s own catch disposes the runner on a failed probe (`EgressPreflight.cs:151-156`). Proven live by probe P2, plus three mutations: `EgressClient(null, profile)` → FAIL, teardown removed → FAIL, `Sessions` bypassed → FAIL |
| `WIZARD_EGRESS_SKIP_CHECK=1` with an http proxy | **Holds.** `CheckAsync` returns null, `EgressClient(null, profile)` falls to `profile.Proxy` and builds an `http://` proxy with credentials (`Sessions.cs:744-745`). `Egress_proxy_follows_a_http_proxy_without_preflight` passes; probe P4 asserts a non-null proxied client through `CheckEgressAsync` itself |
| A borrowed tunnel with no `LocalProxy` | **Holds.** `Sessions.cs:252-258` disposes the borrowed tunnel, nulls it, raises its own; the `catch` then sees `own != null` so exactly one dispose. No test |
| A token refresh during launch | **Holds.** `Sessions.cs:654,920`; a transport failure degrades to keeping the token (`:933-936`) |
| A locked log | **Holds.** `SecretMask.cs:84-92`, `RelayLog` `Sessions.cs:326-342`, `AttachClientLogging` `:204-216` |
| A hung server | **Holds.** 8 s linked CTS, measured 7-12 s; a caller cancel rethrows |
| A tunnel that dies under a live window | **Holds.** `WatchTunnel` `Sessions.cs:116-120,477-480` |
| `StopAll` mid-launch | **Holds.** `:696-704,732` |
| A second launch on the same profile | **Holds.** Gate before the first `await`, `_reserved` under the same lock |
| **A server check while a launch is running on the same profile** | **Holds, with a caveat.** `CheckEgressAsync` takes no profile gate, so a check during a launch raises a *second* sing-box. Harmless in practice — the port comes from a lease, config/pid names are per attempt (`SingBoxRunner.cs:232-233`), creds are per attempt, and `Directory.Delete(dir)` is non-final on the shared directory — but the invariant comment at `EgressPreflight.cs:6` ("one profile does not raise two sing-box") is now true of launches only |

## Artifacts

| Artifact | Expected | Status | Details |
|---|---|---|---|
| `src/Wizard.Launcher.Core/Sessions.cs` | exit client for launcher HTTP, handoff, teardown | ✓ verified | `CheckEgressAsync`/`CheckEgress` `:763-790` dispose the client and the untaken tunnel |
| `src/Wizard.Launcher.Core/Servers.cs` | 8 s bound, cancellation filter, exit client | ✓ verified | `:43,49-63` |
| `src/Wizard.Launcher.Core/ContentCache.cs` | exit client on both download paths, timeout mapping | ✓ verified | `:188,205-208,225,265-272` |
| `src/Wizard.Launcher.Core/AuthClient.cs` | optional client on refresh | ✓ verified | `:13,67,74,117` |
| `src/Wizard.Launcher.Core/LauncherServer.cs` | server check through the exit | ✓ verified **(was partial)** | `:134-137`, `await using`, `Sessions` null-guard |
| `src/Wizard.Launcher.Core/LauncherHost.cs` | wire the session manager into the browser | ✓ verified | `:65` `{ Sessions = sessions }`; `:41-44` exposed for the test |
| `src/Wizard.Launcher.Core/EgressPreflight.cs` | live scope, `Take()`, fail-closed | ✓ verified | `:16-44,110-112,146-148`; comment at `:6` now over-broad (warning) |
| `src/Wizard.Launcher.Core/SingBoxRunner.cs` | inbound creds, readiness auth, per-tunnel files, nullable cleanup | ✓ verified **(was partial)** | `:183-195` null-tolerant `TryDelete`; `:424-438` cleanup |
| `src/Wizard.Launcher.Core/UdpRelay.cs` | loopback relay, documented as unauthenticated | ✓ verified | `:41,116,397-419` |
| `docs/vault/egress.md` | relay boundary + launcher-HTTP contract | ✓ verified **(was partial)** | `:48` server check rides the exit; `:50` launcher log; `:49` relay boundary |
| `PLAN.md:54` | leak-check command with credentials and the right file | ✓ verified **(was partial)** | "in the launcher log" |

## Key links

| From | To | Via | Status | Details |
|---|---|---|---|---|
| `SessionManager.StartAsync` | `ServerInfoSource.GetInfoAsync` | `egressHttp` arg | ✓ WIRED | `Sessions.cs:652-653` |
| `SessionManager.StartAsync` | `AuthClient.RefreshAsync` | `egressHttp` arg | ✓ WIRED | `Sessions.cs:920` |
| `LaunchPlan.EgressClient` | `ContentCache.Prepare*Async` | `plan.EgressClient` | ✓ WIRED | `Sessions.cs:52-53` |
| `PreflightResult.LocalProxy` | game env | `ProxyTester.ProxyUrl` | ✓ WIRED | `Sessions.cs:292-299` |
| `PreflightResult.LocalProxy` | launcher client | `BuildProxy` + Credentials | ✓ WIRED | `Sessions.cs:746`, `ProxyTester.cs:207-213` |
| `preflight.Tunnel` | session scope | `Take()` | ✓ WIRED | `Sessions.cs:252,302` |
| **`ServerBrowser.InspectAsync`** | **profile exit** | **`Sessions.CheckEgressAsync` → `EgressClient(preflight, …)`** | **✓ WIRED (was PARTIAL)** | `LauncherServer.cs:134-137`; `Sessions` set by `LauncherHost.cs:65`; `app.js:3402` sends `profileId` |
| `UdpRelay` | SOCKS5 UDP ASSOCIATE | `Socks5Probe` credentials | ✓ WIRED | creds from `local`, no relay-side check |

## Data-flow trace (Level 4)

| Artifact | Data variable | Source | Produces real data | Status |
|---|---|---|---|---|
| `Sessions.EgressClient` | `exit` proxy | `preflight.LocalProxy` → `profile.Proxy` | yes for launch **and now for inspect** | ✓ FLOWING |
| `CheckEgress.Client` | handler `Proxy` | `EgressProxy(preflight, profile)` | yes — probe P2 reads `127.0.0.1:<tunnel port>` and the tunnel's own username off the live handler | ✓ FLOWING |
| `SingBoxRunner.UserName/Password` | per-attempt creds | `RandomNumberGenerator` | yes | ✓ FLOWING |
| `UdpRelay._clients` | `_current` endpoint | any loopback datagram | yes, unauthenticated by design | ✓ FLOWING |
| `ServerInfoSource` | `client` | `http ?? _http` | real HTTP | ✓ FLOWING |

## Behavioral spot-checks

| Behaviour | Command | Result | Status |
|---|---|---|---|
| Full build (clean tree) | `dotnet build Wizard.Launcher.slnx --no-incremental` | 0 errors, **2** warnings (`ContentCache.cs:140`, `LoaderHost.cs:260` — both pre-existing) | ✓ PASS **(was breach)** |
| Egress suite | `dotnet test --filter FullyQualifiedName~EgressTests` | 111 passed, 0 failed | ✓ PASS |
| Launcher suite | `dotnet test --filter FullyQualifiedName~LauncherTests` | 146 passed, 0 failed (145 before the fix) | ✓ PASS |
| Whole suite | `dotnet test Wizard.Launcher.slnx` | 336 passed, 0 failed, 0 skipped | ✓ PASS |
| Leak check, anonymous | `python tools/poc/socks5-udp-test.py --proxy 127.0.0.1:<port>` on a live sing-box | exit 1, "Нет поддерживаемого метода аутентификации" | ✓ PASS |
| Leak check, with the per-launch pair | same `--user/--pass` | `UDP ASSOCIATE: OK`, 263 ms, exit 0 | ✓ PASS |
| Generated config validity | `sing-box check -c <config>` | clean | ✓ PASS |
| Mutation M1 — `EgressClient(null, profile)` in `CheckEgressAsync` | single test | FAIL at `Assert.NotNull(_info.LastClient)` | ✓ test bites |
| Mutation M2 — tunnel teardown removed from `CheckEgress.DisposeAsync` | single test | FAIL at `Assert.True(tunnel.Disposed)` | ✓ test bites |
| Mutation M3 — `Sessions` bypassed in `InspectAsync` | single test | FAIL at `Assert.NotNull(_info.LastClient)` | ✓ test bites |
| Debt markers | grep `TBD/FIXME/XXX/TODO/HACK` in the 5 changed files | none | ✓ PASS |
| Remaining direct client use | grep `GetAsync/PostAsync` in `Core/*.cs` | only `Servers.cs:25`, `GeoIp.cs:61` (both accepted) | ✓ PASS |

`sing-box 1.14.4` is installed here, so the 111 egress tests exercise the real binary. One stale `sing-box` (pid 10012, started 04:04, before this pass) was still running; `CleanStaleTunnelFiles` kills such orphans at host start, so it is not a leak the code fails to handle.

## Probe execution

No `scripts/*/tests/probe-*.sh` exist. Four verifier probes were written, run against the real binary, then removed:

| Probe | Command | Result | Status |
|---|---|---|---|
| P1 failed start before the runner leaves no tunnel dir | `StartAsync` with a non-existent executable override | directory `tunnels/<id>/` absent afterwards | ✓ PASS |
| P2 the check rides the raised tunnel and tears it down | `CheckEgressAsync` on a vless profile with a faked probe | client proxy = `127.0.0.1:<the tunnel's own port>`, username `wiz-…`, tunnel + config + dir gone after `DisposeAsync` | ✓ PASS |
| P3 the mandatory leak check | see spot-checks | refused anonymous, `UDP ASSOCIATE: OK` with the pair | ✓ PASS |
| P4 skip-check + http proxy through `CheckEgressAsync` | `WIZARD_EGRESS_SKIP_CHECK=1`, socks5 profile with an http proxy | non-null proxied client, nothing direct | ✓ PASS |

## Requirements coverage

| Requirement | Source | Status | Evidence |
|---|---|---|---|
| 4.1 preflight hands back a live scope | PLAN.md:266 | ✓ SATISFIED | `PreflightResult`/`Take()`, failure path disposes |
| 4.2 `/info`, engine, content through the exit | PLAN.md:274 | ✓ SATISFIED | truths 1-3; the UI check is now covered too (truth 5) |
| 4.3 `/info` timeout | PLAN.md:282 | ✓ SATISFIED | truth 7 |
| 4.4 inbound credentials | PLAN.md:290 | ✓ SATISFIED | truths 10-15; leak check by hand |
| Prompt: server check through the exit | brief item 1 | ✓ SATISFIED **(was BLOCKED)** | truth 5 |
| Prompt: UDP relay documented | brief item 6 | ✓ SATISFIED | truth 24 |
| Prompt: build, both suites, leak check | brief item 7 | ✓ SATISFIED | spot-check table — all three re-run by me |
| PLAN §2.1 declared behaviours are tested | PLAN.md:51 | ⚠️ PARTIAL | truth 25 |

## Anti-patterns

| File | Line | Pattern | Severity | Impact |
|---|---|---|---|---|
| `EgressPreflight.cs` | 6 | comment claims the profile gate prevents two sing-box; the check path takes no gate | ⚠️ warning | the invariant is now launch-only; harmless today (lease + per-attempt files) |
| `LauncherTests.cs` | 2705 | new test asserts the client is non-null but not that it is proxied | ℹ️ info | a proxy-less client would still pass; proven separately by probe P2 — worth hardening |
| `SECURITY.md` | 148, 152-153 | audit text still says `PLAN.md:54` names `patcher.log` and `egress.md:48` claims launcher HTTP goes direct | ℹ️ info | both were fixed in `7c145fc`; the audit record was not refreshed |
| `LauncherServer.cs` | 134 | `Sessions is null` falls back to direct silently | ℹ️ info | only reachable for a browser built without a host (tests) |
| `Sessions.cs` | 769 | `EgressClient` could throw between `CheckAsync` and `CheckEgress` construction | ℹ️ info | `BuildProxy` only throws on a malformed host/port; a tunnel's `LocalProxy` is always valid |
| `Sessions.cs` | 745 | `TimeSpan.FromSeconds(30)` inline (IN-03) | ℹ️ info | magic number |
| `Servers.cs` | 62 | "8 секунд" hard-coded beside `InfoTimeout` (IN-03) | ℹ️ info | drift risk |
| `EgressPreflight.cs` | 19, 26 | `_disposed`/`Taken` plain bools (LOW-3) | ℹ️ info | latent, not reachable today |

**Finding disposition audit.** `P4-REVIEW-FIX.md` now exists and covers every item. Both criticals, WR-01..WR-08, WR-10 and IN-01/IN-06 are fixed or accepted with a reason. Two residues:
- WR-09 is partial and *named but not justified* — that is the one gap (truth 25).
- WR-10's recorded reason ("both sinks write the same relay log") is imprecise: the preflight sink is `options.Log` → `launcher.log` (`Program.cs:63-66`), the session sink is `relay.log`. The acceptance still holds — the operator finds the credential line in the launcher log — but the reason should say so.
- LOW-4, LOW-5 and most IN-items are "recorded in the review and left", as the record states; `egress.md:15` still says `egress_unreachable` where the code raises `proxy_udp_unavailable`. Accepted, INFO.

## Human verification required

1. **Live launch through a real exit.** Watch the exit's access log and `launcher.log`. Expect `/info`, the engine manifest, the download and the refresh at the exit; only the preflight baseline direct.
2. **Server check with a tunnel profile selected**, watching the game host. Expect the exit IP. Narrowed from the last report: the client is now proven to use the tunnel's port and credentials, so only the remote's observation is left.

Both need a paid exit and a live server, which unit tests cannot supply.

## Gaps summary

The transport rewrite is done and now provable end to end. The server check — the one surface that still leaked — raises a real exit, hands its client to the request, and tears everything down on success, on throw and on cancel; I could not construct a path that leaves a tunnel behind, and the three mutations of the fix each break the new test. The directory leak on a pre-runner start failure is gone, the warning budget is back to the two pre-existing warnings, and both documents now say where the credential line really lands.

What is left is thin and specific: two behaviours the plan declares are still only correct by trace — a caller cancellation must surface as OCE rather than the 502, and a real `PrepareContentAsync` must move bytes through the client. `P4-REVIEW-FIX.md` names them as open but gives no reason, so they stay a warning-level gap rather than an accepted deviation.

**Can the phase close?** **Yes, after two small tests** — `Info_cancellation_is_not_a_502` and one real download through a local socks5 — **or immediately with an override** recording why the trace is enough. No blocker remains; nothing in the phase needs redesign.

---

_Verified: 2026-11-08T14:40:00Z_
_Verifier: gsd-verifier_

## Disposition

- Goal achieved, 24/25 with the last gap closed after the report; phase closed.
- The two named behaviours now have tests: Info_cancellation_is_not_reported_as_unreachable and Content_download_goes_through_the_given_client. The stale gate comment in `EgressPreflight.cs` is corrected.
- Accepted deviations, both recorded in `P4-REVIEW-FIX.md`: the loopback UDP relay stays unauthenticated (documented with its exact conditions in `egress.md`) and a reused tunnel keeps the preflight log sink.
- Suites at closure: 338 green, 7 UI tests green, build 0 errors / 2 pre-existing warnings, leak check green (anonymous refused, `UDP ASSOCIATE: OK` with the pair).