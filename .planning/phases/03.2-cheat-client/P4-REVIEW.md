---
phase: 03.2-cheat-client / P4
reviewed: 2026-11-08T12:19:57Z
depth: deep
files_reviewed: 9
files_reviewed_list:
  - src/Wizard.Launcher.Core/ContentCache.cs
  - src/Wizard.Launcher.Core/EgressPreflight.cs
  - src/Wizard.Launcher.Core/LaunchPlan.cs
  - src/Wizard.Launcher.Core/Servers.cs
  - src/Wizard.Launcher.Core/Sessions.cs
  - src/Wizard.Launcher.Core/SingBoxRunner.cs
  - tests/Wizard.Launcher.Tests/EgressTests.cs
  - tests/Wizard.Launcher.Tests/LauncherTests.cs
  - tests/Wizard.Launcher.Tests/PluginTests.cs
findings:
  critical: 2
  warning: 10
  info: 10
  total: 22
status: issues_found
---

# Phase 03.2 / P4: Code Review Report

**Reviewed:** 2026-11-08
**Depth:** deep
**Files Reviewed:** 9 (diff `6d15455..HEAD`, commits b801612, 1020f0a, d411132, f866b4d)
**Status:** issues_found

## Summary

Verified, not assumed: `dotnet build Wizard.Launcher.slnx --no-incremental` → 0 errors and exactly the two pre-existing warnings (`ContentCache.cs:140`, `LoaderHost.cs:260`, neither introduced here — `:140` sits in the untouched `PrepareContentAsync` header); `dotnet test` → **331/331 green** (the six named tests pass, 9 s). I also ran two throwaway .NET 10 experiments outside the repo to settle behaviour instead of guessing, because both decide whether this phase works at all:

1. `HttpClient.Timeout` **does** cover the header phase (`TaskCanceledException` after 2 014 ms) but **does not** cap the body read with `HttpCompletionOption.ResponseHeadersRead` (a 6.4 s body succeeded under a 2 s timeout). So `EgressClient`'s 30 s limit is safe for content downloads — it is *not* a download cap, and the next reviewer should not "fix" it into a download breaker.
2. `HttpEnvironmentProxy` (the .NET default proxy) honours `ALL_PROXY=socks5://user:pass@host:port` and sends **username/password** from the URL: greeting `05 02 00 02`, RFC 1929 packet with the credentials. The same holds for the launcher's own path — `SocketsHttpHandler` + `WebProxy{Credentials}` also authenticates. So the game's env and the launcher's client **do** agree on socks5, and 4.4's mechanism is sound. The credentials never reach a log (`SingBoxRunner.cs:263`, `Sessions.cs:253,291` print only the port) and never reach the UI (`ProxyStatus` carries none, `LocalProxy` is not persisted).

The ownership refactor is mostly right, and the specific hazard in the brief — an exception after the probe but before `return` — has no window: `ProbeEgressAsync` + `status.Signature` + the object initialiser cannot throw after the runner is live, and cancellation during the probe lands in the same `catch` (`EgressPreflight.cs:134-139`). Per path: success → `EgressScope` owns the tunnel (`Sessions.cs:292`); `Process.Start` failure → disposed (`:107-109`); patch failure → disposed (`:132-133`); `StopAll` mid-launch → the registered teardown disposes (`:684-691` + `:144-159`); pre-start failure anywhere → `finally` (`:717-719`). A second launch on the same profile is serialised by the gate and raises its own tunnel — correct, since it is a different server.

What is *not* right is the contract around that handoff and one place where two code paths disagree about what a profile's exit is.

## Critical Issues

### CR-01: the game and the launcher disagree about the profile's exit for an HTTP proxy

**File:** `src/Wizard.Launcher.Core/Sessions.cs:726-731` (vs `src/Wizard.Launcher.Core/LaunchPlan.cs:206-215`)
**Issue:** `ApplyProxyEnv` accepts **any** enabled proxy (`proxy is not { Enabled: true }`) and hands it to the game as `HTTP_PROXY/HTTPS_PROXY/ALL_PROXY`, but `EgressProxy` accepts only socks5:

```csharp
var local = preflight?.LocalProxy
    ?? (profile.Proxy is { Enabled: true, Type: "socks5" } socks ? socks : null);
```

`SetProxyOnly` (`ProfileStore.cs`) explicitly allows `type=http` for a tunnel profile and only rejects it for `egress=socks5`, so *tunnel + HTTP proxy* is a supported, reachable state. Whenever `preflight` is null or its `LocalProxy` is null, the launcher's `/info` and engine/content downloads then go **direct from the home IP** while the game's TCP goes through the proxy — the exact leak this phase exists to close, plus a split-brain exit. Reachable today via `WIZARD_EGRESS_SKIP_CHECK=1` (`EgressPreflight.cs:104`) and via any future egress type whose preflight returns a result without `LocalProxy`; `PreflightResult` does not guarantee the two travel together (see IN-01).

`ProxyTester.BuildProxy` already builds the right thing for `type=http` (it picks the scheme itself), so the guard buys nothing.
**Fix:**
```csharp
var local = preflight?.LocalProxy
    ?? (profile.Proxy is { Enabled: true, Host.Length: > 0 } proxy ? proxy : null);
```
and add a test that asserts `EgressProxy(null, httpProfile)` is non-null and points at the profile proxy.

### CR-02: tunnel ownership is assumed, never enforced — a runner that ignores `preflight` leaks sing-box

**File:** `src/Wizard.Launcher.Core/Sessions.cs:651-653, 717-719, 250-254`
**Issue:** `handed = true` is set purely on *returning* from `_runner.StartAsync`, with no check that the runner actually took the tunnel:

```csharp
var process = await _runner.StartAsync(..., preflight);
handed = true;
...
if (preflight is not null && !handed)
    await preflight.DisposeAsync();
```

Three separate sharp edges sit on this one handoff:

1. `ISessionRunner` is public and `preflight` is an *optional* parameter with no documentation of the ownership rule; a runner that ignores it (a plugin, a test double — `LauncherTests.FakeRunner` does exactly this) leaves the tunnel owned by nobody. It is not disposed by the `finally` (`handed` is true) and it is not in the `EgressScope`, so the sing-box process outlives the window until the next launcher start, and even then may not be reaped because its pid file can already be gone (WR-07).
2. The reuse branch gates on a **downcast**, `preflight?.Tunnel is SingBoxRunner live` (`:250`), while the field is typed `IAsyncDisposable`. If the downcast misses, the `else` branch silently raises a **second** sing-box and the preflight one is leaked — the same ownership hole as (1), triggered by a type change rather than a bad runner.
3. The same branch dereferences `local!.Port` (`:253`) and `local!` (`:279,284`) although `LocalProxy` is optional and independent of `Tunnel`; a tunnel without `LocalProxy` throws a raw `NullReferenceException` out of the launch (HTTP 500, no `code`), not an `ApiException`.

**Fix:** type the field and make the handoff explicit:
```csharp
// PreflightResult
public SingBoxRunner? Tunnel { get; init; }
public ProxySettings? LocalProxy { get; init; }

// SessionManager
if (preflight?.Tunnel is { } live)
{
    if (preflight.LocalProxy is not { } local)
        throw new ApiException(500, "egress_invalid", "Preflight вернул туннель без локального порта.");
    ...
}
```
and document the contract on `ISessionRunner.StartAsync`: *"if `preflight.Tunnel` is non-null the implementation takes ownership and must dispose it with the session; otherwise the caller disposes it."* Add a test with a tunnel + a runner that ignores `preflight` asserting `tunnel.Disposed`.

## Warnings

### WR-01: the same runner is disposed twice on the reuse path, and `PreflightResult` is not idempotent

**File:** `src/Wizard.Launcher.Core/Sessions.cs:294-299` and `:717-719`; `src/Wizard.Launcher.Core/EgressPreflight.cs:22-26`
**Issue:** when the preflight tunnel is reused and anything after it fails (`UdpRelay.StartAsync`, `ProxyUrl`, the env writes), `StartEgressCoreAsync`'s `catch` disposes `runner` — which *is* the preflight's tunnel — and then `SessionManager`'s `finally` disposes `preflight` (same runner) because `handed` is still false. It is harmless today only because `SingBoxRunner.DisposeAsync` is guarded by `_disposed` (`SingBoxRunner.cs:421`); `PreflightResult.DisposeAsync` has no guard of its own, so any `IAsyncDisposable` tunnel that is not idempotent would be double-disposed.
**Fix:** give `PreflightResult` an `Interlocked` guard, and skip the dispose in the catch when the runner came from `preflight` (a `bool ownsRunner` local) so exactly one layer owns each handle.

### WR-02: the readiness probe no longer exercises authentication and passes on a rejection

**File:** `src/Wizard.Launcher.Core/SingBoxRunner.cs:367-378`
**Issue:** `WaitReadyAsync` offers only no-auth (`05 01 00`) and accepts any reply whose first byte is `0x05`. With `users` now configured the inbound answers **`0x05 0xFF`** ("no acceptable methods") and the check still passes, so readiness proves only "something speaks SOCKS5 on this port" — not "our credentials are accepted and the inbound is usable". `Tunnel_inbound_rejects_missing_credentials` even asserts that `0xFF` is what an anonymous client gets.
**Fix:** offer both methods, require the selection, and authenticate:
```csharp
await stream.WriteAsync(new byte[] { 0x05, 0x02, 0x00, 0x02 }, cts.Token);
var answer = new byte[2];
if (await stream.ReadAsync(answer, cts.Token) != 2 || answer[1] != 0x02)
    continue; // не готов: либо чужой слушатель, либо инбаунд без кредов
```
(keep the `process.HasExited` re-check, then write the RFC 1929 packet and require `01 00`).

### WR-03: the per-launch `HttpClient` is never disposed

**File:** `src/Wizard.Launcher.Core/Sessions.cs:733-746`
**Issue:** `EgressClient` allocates a `SocketsHttpHandler` + `HttpClient` on every launch and nothing ever disposes them: `plan.EgressClient` is a plain property, it is not on `SessionRecord`, and the `finally` only disposes `preflight`. Each launch leaks a handler and its pooled sockets, which point at a port that dies with the session.
**Fix:** keep the client on the session (`SessionRecord.EgressClient`) and dispose it in `ReleaseProcess`/`StopAll`, or make `EgressClient` return an owned disposable alongside the plan and dispose it in the same `finally` that disposes `preflight`.

### WR-04: the new 30 s client timeout escapes `FindBuildAsync` as an unmapped exception → HTTP 408

**File:** `src/Wizard.Launcher.Core/ContentCache.cs:184-205`, surfaced at `src/Wizard.Launcher.Core/LauncherServer.cs:271-274`
**Issue:** `FindBuildAsync` catches `HttpRequestException` and `JsonException` but not `TaskCanceledException`. The shared client is `Timeout.InfiniteTimeSpan` (`LauncherHost.cs:51`), so that case was unreachable before; the egress client is 30 s, so a slow or dead proxy now produces a `TaskCanceledException` that travels out of `PrepareEngineAsync` and is mapped to **408 `request_canceled` / "Запрос отменён."** although nothing was cancelled. `DownloadAsync` already handles this correctly (`:261`).
**Fix:** add `catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { }` next to the `HttpRequestException` catch so the next manifest is tried, and let the existing `engine_missing` 502 report it.

### WR-05: the token refresh still goes out from the home IP

**File:** `src/Wizard.Launcher.Core/Sessions.cs:904`
**Issue:** `_auth.RefreshAsync(profile.AuthUrl, profile.Token, cancellationToken)` runs in the launch path (line 641), after `/info` and with the tunnel already up, but `IAuthClient.RefreshAsync` takes no client, so the request leaves from the home IP and reaches the game's own auth host — the same class of leak 4.2 closed for `/info`.
**Fix:** thread the optional `HttpClient?` through `IAuthClient.RefreshAsync` the same way as `IServerInfoSource.GetInfoAsync` and pass `egressHttp`.

### WR-06: the mandatory leak-check command no longer works, and 4.4's named regression test does not exist

**File:** `PLAN.md:54` and `PLAN.md:293`
**Issue:** the verification contract still prescribes `python tools/poc/socks5-udp-test.py --proxy 127.0.0.1:<port> --target 1.1.1.1:53`. The tool *does* support `--user/--pass` (`socks5-udp-test.py:108-109,117`), but the documented command omits them, so against the now-authenticated inbound it exits 1 with "Сервер требует аутентификацию, но логин/пароль не указаны". The credentials exist only in the in-memory runner and in `tunnels/<profile>/sing-box-*.json`; nothing prints them, so an operator cannot follow the plan as written. Separately, 4.4 promises `Proxy_env_carries_credentials` "(regression, already green)" — the only test of that name-ish is `Launch_plan_sets_proxy_env_and_hides_it_when_disabled` (`LauncherTests.cs:2022`), which exercises `ApplyProxyEnv` and **not** the tunnel branch in `Sessions.cs:282-289` where the credentials actually matter.
**Fix:** update the command to `--proxy 127.0.0.1:<port> --user <user> --pass <pass>` and say where to read the pair (or log the username — not the password — at start), and add a test asserting the tunnel env carries `socks5://wiz-…:<pass>@127.0.0.1:<port>` plus `NO_PROXY`.

### WR-07: the pid file is per profile, not per tunnel, and `CleanupDir` deletes a live sibling's

**File:** `src/Wizard.Launcher.Core/SingBoxRunner.cs:30, 400-417`
**Issue:** `_pidPath` is the fixed `sing-box.pid` inside `tunnels/<profileId>`, a directory shared by every launch of that profile. Two windows on one profile (allowed — `_reserved` is keyed by profile *and* server) mean the second overwrites the pid, and when either disposes, `CleanupDir` deletes **all** `*.json` and `*.pid` in the directory — including the survivor's. The survivor then has no pid file, so `CleanStaleTunnelFiles` cannot reap it after a launcher crash. Pre-existing, but this phase is the tunnel-lifetime phase.
**Fix:** name the pid after the config (`sing-box-<same guid>.pid`) and delete only the pair that belongs to this runner.

### WR-08: the loopback UDP relay port is still unauthenticated

**File:** `src/Wizard.Launcher.Core/UdpRelay.cs:110-130`, `:397-436`
**Issue:** 4.4's goal is "a foreign process cannot ride the tunnel", but only the TCP inbound is protected. The relay listens on `127.0.0.1:<random>` with no credentials and accepts **any** loopback sender; `ClientEndpoints.TryAccept` switches the destination after two consecutive datagrams, so a local process can both ride the tunnel and steal the window's server responses by sending two packets. The TCP side got the fix; the UDP side did not.
**Fix:** either document the residual exposure or gate the relay on a shared secret (e.g. accept only the game's pid/port, or require a first-packet token the launcher passes in the connect address).

### WR-09: no test covers the reuse branch, the tunnel env, or cancellation-vs-502

**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs:2493-2570`, `:2576-2640`
**Issue:** per-test notes:
- `Preflight_scope_is_disposed_on_failure` (`:2519`) uses a `PreflightResult` with a `Tunnel` but **no `LocalProxy`** and a runner that throws immediately, so `StartEgressCoreAsync`'s reuse branch is never entered — the `local!` NRE path (CR-02.3) and the double dispose (WR-01) are both untested.
- Nothing proves the tunnel is **reused** rather than re-raised; E12 ("one sing-box per profile") has no regression test after a refactor that touches exactly that.
- `Info_uses_profile_egress` (`:2550`) asserts on `SessionManager.EgressProxy(fake.Result, profile)` — the same helper the production path calls — but never inspects the client actually handed to `_info` (`LastClient` is only asserted `NotNull`), so a regression that passes `null` to `GetInfoAsync` while `EgressProxy` stays correct would pass.
- `Content_download_uses_profile_egress` (`:2576`) uses `FakeRunner` and only asserts `Assert.Same(_info.LastClient, plan.EgressClient)` — nothing downloads, so `ContentCache`'s new `http` parameter is never exercised.
- No test asserts that a caller cancellation surfaces as `OperationCanceledException` rather than the 502 (`Servers.cs:57-60`).
**Fix:** add the reuse test (tunnel + a runner that records `preflight`, assert one `StartAsync` on the runner and the tunnel disposed once), assert the proxy on `_info.LastClient` via its handler, run one real `PrepareContentAsync` against a local server through a local socks5, and add `Info_cancellation_is_not_a_502`.

### WR-10: a reused tunnel keeps the preflight's log sink, so the window loses sing-box diagnostics

**File:** `src/Wizard.Launcher.Core/EgressPreflight.cs:114-115` vs `src/Wizard.Launcher.Core/Sessions.cs:261-267`
**Issue:** the self-start path relays sing-box stderr to `relay.log` and to the progress line; the preflight path only calls `_log?.Invoke`, and that sink cannot be replaced after `StartAsync`. On the main path (tunnel raised by preflight, reused) sing-box's stderr therefore reaches neither `relay.log` nor the UI, which is a diagnostics regression in exactly the path the phase makes canonical.
**Fix:** give `SingBoxRunner` an addable log sink (or an event) and attach the relay/progress sink in `StartEgressCoreAsync` even when the runner is reused.

## Info

### IN-01: `PreflightResult` encodes "Tunnel ⇒ LocalProxy" only by convention
**File:** `src/Wizard.Launcher.Core/EgressPreflight.cs:16-27`
`Status` is `required`, `Tunnel` and `LocalProxy` are independent optionals, and the doc comment only says the session takes the tunnel. Two of the three `return` sites set both, one sets neither — nothing prevents the broken pair. Typing `Tunnel` as `SingBoxRunner?` and folding `LocalProxy` into it (see CR-02) would make the invariant structural.

### IN-02: style nits in `Sessions.cs`
**File:** `src/Wizard.Launcher.Core/Sessions.cs:2-4`, `:746-747`
`using System.Net;` was inserted between `System.Collections.Concurrent` and `System.Diagnostics`, breaking the alphabetical order the file had; and `public void Stop` now follows `EgressClient`'s closing brace with no blank line.

### IN-03: magic numbers and a duplicated message
**File:** `src/Wizard.Launcher.Core/Sessions.cs:745`, `src/Wizard.Launcher.Core/Servers.cs:43,56`
`TimeSpan.FromSeconds(30)` is inline, and the timeout text "8 секунд" hard-codes what `InfoTimeout` already says. Hoist both (`EgressHttpTimeout`, and build the message from `InfoTimeout.TotalSeconds`).

### IN-04: `UseProxy = true` is redundant when `Proxy` is set
**File:** `src/Wizard.Launcher.Core/Sessions.cs:742`
`SocketsHttpHandler` proxies whenever `Proxy` is non-null; the flag only matters for the `Proxy = null` + `UseProxy = false` combination.

### IN-05: `LaunchPlan.EgressClient` is the only mutable property among `init`s
**File:** `src/Wizard.Launcher.Core/LaunchPlan.cs:12`
Every other member is `init`; this one is `set` only so `SessionManager` can patch the plan after `Build`. Either add it to `Build`'s parameters or note why it is mutable.

### IN-06: the UI "check server" call still goes direct even with a profile
**File:** `src/Wizard.Launcher.Core/LauncherServer.cs:125-137`
`InspectAsync` accepts a `profileId` and never uses the profile's exit, so the host of the server being inspected sees the home IP from the UI path. Out of the launch path, but it is the same leak surface.

### IN-07: test helpers without timeouts and a dead throw
**File:** `tests/Wizard.Launcher.Tests/EgressTests.cs:42-68`, `tests/Wizard.Launcher.Tests/LauncherTests.cs:2615-2621`
`GreetingAsync`/`AuthAsync` do raw socket I/O with no deadline, so a wedged sing-box hangs the test instead of failing it; `HangHandler.SendAsync`'s `throw new InvalidOperationException()` is unreachable after `Task.Delay(Timeout.Infinite)`.

### IN-08: `Preflight_scope_survives_caller_after_return` has no caller in it
**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs:2493`
It drives the fake preflight and disposes the result itself; `SessionManager` is not involved, so the name overstates what is proven (that `CheckAsync` does not dispose and `PreflightResult` does).

### IN-09: `Preflight_scope_is_disposed_on_failure` proves the wrong layer
**File:** `tests/Wizard.Launcher.Tests/LauncherTests.cs:2519`
It fails in the runner, i.e. before any egress work, so it covers only `SessionManager`'s `finally`. The `catch` inside `StartEgressCoreAsync` — the layer that will actually run first once the reuse branch is live — is not reached (see WR-09).

### IN-10: 4.2's file list is not what was implemented
**File:** `PLAN.md:276`
The plan names `LauncherHost.cs` for the "per-profile client"; the client is instead created ad hoc inside `SessionManager` and dropped after the launch (WR-03). Either the plan or the code should follow the other.

---

_Reviewed: 2026-11-08T12:19:57Z_
_Reviewer: gsd-code-reviewer_
_Depth: deep_
