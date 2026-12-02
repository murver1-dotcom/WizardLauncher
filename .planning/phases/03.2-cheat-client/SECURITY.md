<!-- layer: doc | responsibility: P4 egress-transport security audit — threat verification, findings, verdict -->
# P4 — Egress transport: security audit

**Phase:** P4 (master plan `PLAN.md`, iterations 4.1–4.4)
**Range:** `git diff 6d15455..HEAD` (b801612, 1020f0a, d411132, f866b4d, b4030e7, f5736a1)
**Contract:** `PLAN.md` §1 ("What must not change"), `PLAN.md` §4.2/4.4, `docs/vault/egress.md`
**Date:** 2026-11-08
**Verdict:** **PASS WITH FINDINGS — 2 HIGH, no blocker**

## Verdict rationale

Every artifact P4 declares is present and green: `/info`, engine and content do go through the profile
exit, `/info` is bounded at 8 s, the local SOCKS inbound requires per-launch RFC 1929 credentials, and the
preflight tunnel is handed over exactly once. Nothing in the diff weakens a fail-closed gate
(`egress_same_ip`, `egress_unreachable`, exit code 5 all still fire).

Two HIGH findings remain and both are in-scope for the phase's own goal sentence:

- **HIGH-1** — the auth-token refresh still leaves from the home IP to the game's auth host. The client
  parameter already exists on `IAuthClient.RefreshAsync`; the launch path just does not pass it. One line.
- **HIGH-2** — 4.4's goal is "a foreign process cannot ride the tunnel". The TCP inbound is closed, the
  **UDP relay is not**: it accepts any loopback sender and hands the response stream to whoever sent two
  datagrams last.

Neither is a missing declared artifact, so neither is a ship blocker for P4; HIGH-1 should be fixed before
the phase closes because it is a one-line fix in the exact transport this phase rewrites. HIGH-2 is
carried by 7.4/8.3 if it is accepted explicitly.

**Verified, not assumed:** `dotnet build Wizard.Launcher.slnx --no-incremental` → 0 errors, 2 pre-existing
warnings (`ContentCache.cs:140`, `LoaderHost.cs:260`); `dotnet test` → **334/334 green**.

**Method note:** `PLAN.md` P4 has no `<threat_model>` block, so the register below is derived from §1, the
`egress.md` contract and the audit brief, then verified one row at a time by reading the cited code.

---

## Threat register

| ID | Category | Threat | Disposition | Evidence | Verdict |
|---|---|---|---|---|---|
| T-P4-01 | Information disclosure | `/info`, engine manifest and content leave from the home IP before the tunnel | mitigate | `Sessions.cs:648-653` builds the exit client, `Servers.cs:53`, `ContentCache.cs:188,221` all take `http ?? _http` | **CLOSED** |
| T-P4-02 | Information disclosure | Auth token refresh leaves from the home IP to the game's auth host | mitigate | `Sessions.cs:917` calls `RefreshAsync(url, token, ct)` — no client, though `AuthClient.cs:13` accepts `HttpClient?` and `:117` honours it | **OPEN (HIGH-1)** |
| T-P4-03 | Information disclosure | UI "check server" hits the game host directly | mitigate (not in 4.2's file list) | `LauncherServer.cs:127` `GetInfoAsync(address, ct)`; `profileId` is accepted and only used for a compat check | **OPEN (MEDIUM-1)** |
| T-P4-04 | Information disclosure | Hub list refresh direct | accept (third party, not the game host) | `Servers.cs:25` | **OPEN (MEDIUM-2)** |
| T-P4-05 | Information disclosure | Version check direct to `api.github.com` | accept (deferred to 10.2) | `PLAN.md:542-548`; `app.js` untouched by this range | **ACCEPTED** |
| T-P4-06 | Denial of service | Hung server holds the launch | mitigate | `Servers.cs:43,50` 8 s linked CTS, `:60-62` maps to 502 | **CLOSED** |
| T-P4-07 | Repudiation | User cancellation reported as "unreachable" | mitigate | `Servers.cs:60` filters on `!cancellationToken.IsCancellationRequested` → rethrows → `LauncherServer.cs:271-274` 408 | **CLOSED (untested, LOW-1)** |
| T-P4-08 | Spoofing | Foreign local process rides the TCP tunnel | mitigate | `SingBoxRunner.cs:219-220` random per-launch creds, `:302-307` `users` on the inbound, `:364-386` readiness now proves the creds, `EgressTests.cs:27-38` asserts `0xFF` anonymous | **CLOSED** |
| T-P4-09 | Spoofing | Foreign local process rides the **UDP** relay | mitigate (4.4 goal) | `UdpRelay.cs:41` loopback bind, `:116` accepts any loopback, `:397-419` two-datagram newest-wins, no secret anywhere | **OPEN (HIGH-2)** |
| T-P4-10 | Tampering | Preflight tunnel double-disposed or leaked on handoff | mitigate | `EgressPreflight.cs:28-43` `Take()` returns once, `Sessions.cs:728-729` disposes only when `!Taken`, `Sessions.cs:341-366` (`EgressScope`) guarded | **CLOSED (see MEDIUM-3)** |
| T-P4-11 | Elevation of privilege | Tunnel outlives its session | mitigate | `Sessions.cs:142-159` teardown task disposes the scope after process exit; `:728-729` covers every pre-start failure | **CLOSED** |
| T-P4-12 | Denial of service | Tunnel dies under a live window | mitigate | `Sessions.cs:118-119` `WatchTunnel` subscribed right after start, `:476-477` re-checks `HasExited` | **CLOSED** |
| T-P4-13 | Tampering | Fail-closed weakened: `egress_same_ip` | verify | `EgressPreflight.cs:110-112`, bare `catch` at `:151` rethrows it unpackaged | **CLOSED** |
| T-P4-14 | Tampering | Fail-closed weakened: `egress_unreachable` / exit 5 | verify | `EgressPreflight.cs:146-148,177-185`, `Socks5Probe.cs:195-196` still 502; `Sessions.cs:167-178` exit 5 unchanged, egress disposed after kill | **CLOSED** |
| T-P4-15 | Information disclosure | Credentials reach a log | accept (deliberate, `PLAN.md:54`) | `SingBoxRunner.cs:263` prints login **and password**; sink is `options.Log` → `launcher.log` (`Program.cs:60-65`), or `RelayLog` on the fallback path | **ACCEPTED (MEDIUM-4)** |
| T-P4-16 | Information disclosure | Credentials at rest in the tunnel config; readable by another user process (U4) | accept (8.3 not yet written) | `SingBoxRunner.cs:226-229` writes `sing-box-*.json` with `users` under `%LOCALAPPDATA%` | **ACCEPTED, undocumented (MEDIUM-4)** |
| T-P4-17 | Information disclosure | `WIZARD_EGRESS_SKIP_CHECK=1` makes launcher HTTP direct on a proxy-less tunnel profile | accept (debug override) | `EgressPreflight.cs:121-122` → `preflight == null` → `Sessions.cs:740-741` falls back to `profile.Proxy`, which is null | **ACCEPTED (LOW-2)** |

**Closed 10 / Open 3 / Accepted 4.**

---

## Findings

### HIGH-1 — the auth refresh still goes out from the home IP

`Sessions.cs:917`, `AuthClient.cs:13,117`

`RefreshIfNeededAsync` runs inside the launch path at `Sessions.cs:650`, i.e. after `/info` and with the
tunnel already up, but calls `_auth.RefreshAsync(profile.AuthUrl, profile.Token, cancellationToken)`
without a client. `IAuthClient.RefreshAsync` already has the optional `HttpClient?` parameter and
`AuthClient.PostAsync` already resolves `http ?? _http` — so the leak is purely a missing argument.

The target is the game's own auth host, the exact class of leak 4.2 closed for `/info`, and it carries the
long-lived account token. `launcher.log` therefore shows a direct request to the auth host for every launch
that crosses the refresh window (`RefreshWindow`).

**Fix:** `await _auth.RefreshAsync(profile.AuthUrl, profile.Token, cancellationToken, egressHttp);` — and
pass `egressHttp` into `RefreshIfNeededAsync` instead of only into `GetInfoAsync`.

### HIGH-2 — the UDP relay is unauthenticated, so 4.4's goal is half met

`UdpRelay.cs:41,116-129,397-419`

The TCP inbound now demands credentials. The relay does not: it binds `127.0.0.1:<random>` and
`TryAccept` admits **any** loopback endpoint. `_clients` switches `_current` after two consecutive
datagrams from a new sender, and `PumpRelayToClientAsync` delivers to `_clients.Current`. Consequences for
a foreign same-user process:

1. **Ride** — send anything to the relay port and it is framed and forwarded through sing-box, so the
   process egresses on the window's exit (and can trip the same IP-based ban).
2. **Steal / DoS** — send two datagrams and every subsequent server response is delivered to the attacker
   instead of the game, which then loses its own stream.

The port is not a secret: it is in `relay.log` (`Sessions.cs:301`), in the game's own argv
(`udp://127.0.0.1:<port>`), and derivable from `netstat`. This is `P4-REVIEW.md` WR-08, still open, and it
contradicts `PLAN.md:291` ("a foreign process cannot ride the tunnel").

**Fix (either):** pass a per-launch token in the connect address and require it on the first datagram, or
pin the relay to the game's pid/port pair resolved once from the OS.

### MEDIUM-1 — the UI server check bypasses the exit

`LauncherServer.cs:125-137`

`InspectAsync` takes `profileId` and never uses the profile's exit, so `GET /v1/servers/inspect` shows the
home IP to the game host. Outside the launch path, but the same leak surface, and the parameter is already
there to make it cheap. `P4-REVIEW.md` IN-06, still open.

### MEDIUM-2 — the hub list bypasses the exit

`Servers.cs:25`

`HubSource` uses its own injected client with no egress override, so the hub sees the home IP on every
server-list refresh. Lower stakes than the game host (the hub is not what bans), but it is launcher HTTP
that still bypasses the exit and the brief names it.

### MEDIUM-3 — `Take()` marks the tunnel taken before the type check, so a cast miss leaks it

`Sessions.cs:248`

```csharp
var borrowed = preflight?.Take() as SingBoxRunner;
```

`Take()` sets `Taken = true` and returns the tunnel; `as SingBoxRunner` then yields `null` for any other
implementation. `PreflightResult.Tunnel` is still typed `IAsyncDisposable?` (`EgressPreflight.cs:22`), so
the invariant "tunnel ⇒ `SingBoxRunner`" is convention only. On a cast miss the `else` branch raises a
second sing-box, the preflight one is owned by nobody, and `Sessions.cs:728-729` skips it because `Taken`
is already true — it survives until the next launcher start.

Latent today (preflight only ever assigns a `SingBoxRunner`), but it is exactly the CR-02.2 hazard the last
review raised, and it is now reachable through the public `PreflightResult` type.

**Fix:** type the property `SingBoxRunner?`, or take the tunnel first and throw on a cast miss.

### MEDIUM-4 — the password is written to a log and left on disk, and the docs say otherwise

`SingBoxRunner.cs:263`, `Program.cs:60-65`, `Sessions.cs:323-339`

`sing-box готов, локальный SOCKS5 127.0.0.1:<port>, логин <user>, пароль <password>` is deliberate
(`PLAN.md:54`, so the leak check is runnable), but three things follow:

- the password lands in `launcher.log` on the canonical path (sink `options.Log` →
  `EgressPreflight._log` → `SingBoxRunner.StartAsync`), and in `relay.log` on the self-start path;
- `relay.log` is appended with `File.AppendAllText` and **never rotates**, so every password ever issued
  accumulates there forever;
- `PLAN.md:54` says the line is in `patcher.log`. It is not — nothing in this path writes `patcher.log`.

Combined with the config file at `%LOCALAPPDATA%\WizardLauncher\tunnels\<id>\sing-box-*.json`, the
credentials are effectively public to any same-user process (U4), which is fine as an accepted boundary —
but `egress.md:242` still states T-03-04 "local socks URL carries no credentials" and `egress.md:48` still
claims launcher HTTP goes direct. Both are now false.

**Fix:** rotate `relay.log` like the other logs (or mask the password after the leak-check window), and
correct `PLAN.md:54`, `egress.md:48` and T-03-04.

### LOW-1 — the reuse branch and the cancellation-vs-502 mapping are untested

`LauncherTests.cs:2519-2541`, `:2550-2575`, `:2651`

- `Preflight_scope_is_disposed_on_failure` builds a `PreflightResult` with a `Tunnel` and **no
  `LocalProxy`**, and `ThrowingRunner` never calls `Take()`. So it still exercises only the `finally`, not
  the take-then-fail path, and not the reuse branch.
- `Preflight_tunnel_is_handed_over_only_once` proves `Take()` at unit level only.
- No test asserts the tunnel is **reused** rather than re-raised (E12 has no regression after a refactor
  that touches exactly that).
- `Info_uses_profile_egress` asserts `LastClient` is non-null but never inspects the proxy on it, so a
  regression that attached the wrong proxy would pass.
- `Info_cancellation_is_not_a_502` does not exist, although T-P4-07 is a declared behaviour.

### LOW-2 — `skip-check` is a silent direct path for launcher HTTP

`EgressPreflight.cs:121-122` → `Sessions.cs:740-741`

With `WIZARD_EGRESS_SKIP_CHECK=1` and a proxy-less tunnel profile, `preflight` is `null`, `EgressProxy`
falls back to `profile.Proxy` (null), and `/info` plus the engine and content downloads go direct before
the runner raises its own tunnel. Accepted as a debug override, but nothing in the UI says so — that is
7.4's job and it is not done.

### LOW-3 — `PreflightResult` guards are not thread-safe

`EgressPreflight.cs:19,26,30-33,38-40`

`_disposed` and `Taken` are plain `bool`s. Today `Take()` (runner thread) and `DisposeAsync()` (caller
`finally`) are separated by an `await`, so they do not overlap; `Interlocked` would make that structural.

### LOW-4 — a content body read is still unbounded

`ContentCache.cs:241-250`

`HttpClient.Timeout` does not cap a body read under `ResponseHeadersRead` (confirmed by the previous
review's experiment), and `DownloadAsync` has no per-read deadline. A slow-but-alive exit can hold the
launch on a large download past any timeout. 4.3 named only `/info`, so this is out of the declared scope,
but it is the same "a hung exit stalls the launch" class.

### LOW-5 — documentation drift

`egress.md:15` says a relay failure is `502 egress_unreachable`; the tunnel path surfaces
`proxy_udp_unavailable` (`Socks5Probe.cs:195-196`). Still 502 and still fatal, so fail-closed holds — only
the code and the contract disagree. See also MEDIUM-4 for `egress.md:48` and T-03-04.

---

## New attack surface with no threat mapping

`PLAN.md` P4 carries no `<threat_model>` block, so these arrived during implementation unregistered:

1. `PreflightResult.Take()` / `Taken` — a public ownership protocol on a public type (`EgressPreflight.cs:16-44`).
2. `LaunchPlan.EgressClient` — a mutable `HttpClient` (with proxy credentials inside the handler) travelling on the plan, never disposed (`LaunchPlan.cs:12`, `Sessions.cs:745-758`).
3. `users` on the sing-box inbound — a new secret at rest in `tunnels/<id>/*.json` (`SingBoxRunner.cs:302-307`).
4. Credentials in `launcher.log` / `relay.log` (`SingBoxRunner.cs:263`).
5. `SessionManager.EgressProxy` / `EgressClient` — a new internal seam that decides the launcher's whole HTTP exit (`Sessions.cs:736-758`).

---

## Confirmed unchanged (PLAN §1)

| Invariant | Evidence |
|---|---|
| Preflight mandatory, direct baseline, `egress_same_ip` | `EgressPreflight.cs:98-117`, only bypassable via `WIZARD_EGRESS_SKIP_CHECK` |
| Closed egress type set, branching on `EgressType` | `Models.cs:8-23` untouched |
| `NO_PROXY=127.0.0.1,localhost` with any proxy env | `LaunchPlan.cs:214`, `Sessions.cs:298` — always paired |
| Secrets never reach the UI | `ProxyStatus` (`Models.cs:98-110`) carries no credentials |
| Exit code 5 fail-closed | `Sessions.cs:167-178` unchanged; egress killed before disposal |
| One profile — one process, gate before the first `await` | `Sessions.cs:617-618`; preflight still under the gate (E12) |
| Store atomic, DPAPI, migrations | not touched by this range |

---

_Reviewed: 2026-11-08 · auditor: gsd-security-auditor · depth: deep · build 0 errors · tests 334/334_
