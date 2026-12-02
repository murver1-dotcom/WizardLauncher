<!-- refreshed: 2026-11-06 -->
# Egress Subsystem

**Analysis Date:** 2026-11-06
**Scope:** `src/Wizard.Launcher.Core/{VpnLink,SingBoxRunner,Socks5Probe,UdpRelay,ProxyTester,Sessions,EgressSignature,EgressProbe,EgressPreflight,EgressAddress}.cs`, the egress routes and helpers in `LauncherServer.cs`, the egress mutations and projections in `ProfileStore.cs`, the egress UI in `src/Wizard.Launcher.App/wwwroot/app.js`, and the transport of the resulting plan through `LaunchPlan.cs`.
**Out of scope:** HWID, auth, content cache, server browser, plugin loading.

## Purpose

Every game window must leave the machine through its own exit address, so a ban or a per-IP limit aimed at one window does not touch the others. The launcher does not implement any tunnel protocol: it validates user config text, hands the result to a **per-profile `sing-box` child process**, and serves the window through a **loopback-only SOCKS5 endpoint** (the tunnel) or through the **profile's own SOCKS5/HTTP proxy**. Game UDP is never sent natively to the server while an egress is active — it is always wrapped by `UdpRelay` into RFC 1928 UDP packets and sent to a local SOCKS5 endpoint.

Two independent halves:

| Half | Carried by | TCP | Game UDP |
|---|---|---|---|
| `direct` | nothing | OS default route | native, no relay |
| `socks5` (type `socks5` + `http` proxy) | profile proxy | `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY` env | native (`TryStartUdpRelayAsync` requires `Type == "socks5"`) |
| `socks5` (type `socks5` + `socks5` proxy) | profile proxy | env proxy | `UdpRelay` → proxy UDP ASSOCIATE |
| `wireguard`/`vless`/`vmess`/`trojan`/`shadowsocks`/`hysteria2` | `SingBoxRunner` child | env proxy pointing at the child's loopback SOCKS5 | `UdpRelay` → child's loopback SOCKS5 |

The design statement lives in `docs/vault/egress.md`; the phase contracts in `.planning/phases/03-egress-isolation/*` and `.planning/phases/03.1-egress-hardening/*`.

## File Ownership Map

| File | Owns |
|---|---|
| `src/Wizard.Launcher.Core/Models.cs:6-31` | `EgressTypes` closed set, `IsTunnel`, `Normalize` |
| `src/Wizard.Launcher.Core/Models.cs:63-69` | `Profile.Proxy`, `ProxyCheck`, `VpnConfig`, `VpnEnabled`, `EgressType` |
| `src/Wizard.Launcher.Core/VpnLink.cs` | config text → sing-box outbound JSON, per-protocol prefix check |
| `src/Wizard.Launcher.Core/SingBoxRunner.cs` | child process, config file, free port, readiness probe, kill |
| `src/Wizard.Launcher.Core/Socks5Probe.cs` | RFC 1928 handshake + UDP ASSOCIATE, association lifetime anchor |
| `src/Wizard.Launcher.Core/UdpRelay.cs` | RFC 1928 UDP framing, loopback socket, bounded sender table, TCP keep-alive watchdog, association ownership |
| `src/Wizard.Launcher.Core/ProxyTester.cs` | egress IP probe, proxy URL/`WebProxy` construction, ipwho.is parsing |
| `src/Wizard.Launcher.Core/EgressSignature.cs` | exit identity: type + route fields, password excluded |
| `src/Wizard.Launcher.Core/EgressProbe.cs` | the single check entry (`CheckAsync`/`CheckDraftAsync`) and `EgressDraft` payload parsing |
| `src/Wizard.Launcher.Core/EgressPreflight.cs` | `IEgressPreflight` gate check, skip env, UDP-vs-HTTP decision |
| `src/Wizard.Launcher.Core/EgressAddress.cs` | connect-address normalization, default port 1212, scheme whitelist |
| `src/Wizard.Launcher.Core/Sessions.cs:200-267` | egress scope per window (`RealSessionRunner` start path) |
| `src/Wizard.Launcher.Core/Sessions.cs:345-410` | `SessionTeardown`: kill-then-wait, tunnel watchdog, "без egress" announcement |
| `src/Wizard.Launcher.Core/Sessions.cs:412-773` | window lifecycle that owns the scope indirectly and holds the preflight |
| `src/Wizard.Launcher.Core/Sessions.cs:500-520` | preflight under the profile gate, after the slot reservation |
| `src/Wizard.Launcher.Core/LauncherServer.cs:636-714` | `POST …/proxy/test`, `POST …/egress/test` (draft), shared `CheckAsync` |
| `src/Wizard.Launcher.Core/LauncherServer.cs:718-768` | `GET /v1/egress/system`, `GET …/egress` |
| `src/Wizard.Launcher.Core/LauncherServer.cs:1007-1016` | `POST /v1/sessions` — profile lookup only, no preflight |
| `src/Wizard.Launcher.Core/ProfileStore.cs:288-337` | `SetEgress`/`SetProxy`/`SetVpn` |
| `src/Wizard.Launcher.Core/ProfileStore.cs:352-368` | `SetProxyCheck` — signature compare, refuses a stale write |
| `src/Wizard.Launcher.Core/ProfileStore.cs:423-450` | `SaveProfile` — re-checks the signature across a token refresh |
| `src/Wizard.Launcher.Core/ProfileStore.cs:528-585` | `Public`/`Detail` egress projections |
| `src/Wizard.Launcher.Core/ProfileStore.cs:693-722` | one-time `EgressType` backfill |
| `src/Wizard.Launcher.Core/LaunchPlan.cs:91-132` | connect-address rewrite, proxy env |
| `src/Wizard.Launcher.App/wwwroot/app.js:2417-2574` | egress/proxy/VPN editor and its draft test button |
| `src/Wizard.Launcher.App/wwwroot/app.js:1496-1531` | egress IP card block |
| `src/Wizard.Launcher.App/wwwroot/app.js:1156-1163` | system-VPN banner |

## Data Model

```csharp
// Models.cs:6-31 — closed set; Normalize maps "hy2"→hysteria2, "ss"→shadowsocks, null/""→direct
public static readonly string[] All = [Direct, Socks5, Wireguard, Vless, Vmess, Trojan, Shadowsocks, Hysteria2];
public static bool IsTunnel(string? type) => Normalize(type) is Wireguard or Vless or Vmess or Trojan or Shadowsocks or Hysteria2;
```

`Profile` (`Models.cs:46-80`) carries five egress fields: `Proxy` (`ProxySettings?`), `ProxyCheck` (`ProxyStatus?`), `VpnConfig` (raw text, secret), `VpnEnabled` (derived, kept for old clients), `EgressType` (nullable string; `null` is read as `direct`).

`ProxySettings` (`Models.cs:82-90`): `Type` (`"http"` default, `"socks5"`), `Host`, `Port`, `Username`, `Password`, `Enabled` (default true).

`ProxyStatus` (`Models.cs:92-104`): `Alive`, `LatencyMs`, `EgressIp`, `CountryCode`, `Country`, `Flag`, `Error`, `CheckedAt`, and `Signature` — the exit identity the check was taken for. Written only through `SetProxyCheck` (`ProfileStore.cs:352-368`).

`EgressSignature.Of` (`EgressSignature.cs:11-24`) returns `normalizedType + "|" + lower(hex(sha256(material)))` over an ordinal `\u001f`-joined `material`: `"direct"` for `direct`, `host/port/username` for `socks5`, the trimmed config for every tunnel type. **The proxy password is not part of the identity** (`:17-20`) — rotating a password keeps the check; changing host, port, username, type or config drops it.

**Persistence.**
- Profiles live in `profiles.enc` (DPAPI-wrapped AES-GCM key in `key.bin`, `ProfileStore.cs:29-61`). Egress secrets are inside that file.
- The backfill of `EgressType` writes `profiles.enc.bak` once (`ProfileStore.cs:44-60`); the migration is gated on `changed`, so a second open does not re-backup.
- Every started tunnel additionally writes **plaintext** `%LOCALAPPDATA%\WizardLauncher\tunnels\<profileId:N>\sing-box-<guid>.json` containing private keys / UUIDs / passwords (`SingBoxRunner.cs:152-165`).
- Egress diagnostics append to `%LOCALAPPDATA%\WizardLauncher\logs\relay.log` (`Sessions.cs:269-285`), independent of the host's configured data directory.

**Check persistence.** A check is written by `SetProxyCheck` only when its `Signature` equals the profile's current one; a mismatch returns `false` and leaves the stored status untouched (`ProfileStore.cs:357-361`). A status without a signature is stamped with the current one before writing (`:358-359`). `SaveProfile` re-checks after `CopyOnto`, so a snapshot captured before an egress change (login, token refresh) neither resurrects its old check under the new egress nor wipes a fresh check of the same egress (`:438-444`). `SetEgress`/`SetProxy`/`SetVpn` still null `ProxyCheck` outright (`:247`, `:260`, `:332`). Three call sites write: `POST …/proxy/test` (`LauncherServer.cs:640`), `GET …/egress` (`:749`) and the preflight (`Sessions.cs:519`) — each once, each through `EgressProbe`/`EgressPreflight`, each returning `stored` to the client. `POST …/egress/test` never writes and answers `stored: false` (`LauncherServer.cs:686`, `:703`).

**Projections.** `Public` emits `egressType`, `hasVpn`, `vpnEnabled`, `proxy` (with `hasPassword`, never the password) and the whole `proxyCheck` **including its `signature`** (`ProfileStore.cs:528-546`, `CloneStatus` `:665-676`). `Detail` additionally emits **`vpnConfig` in cleartext** (`ProfileStore.cs:548-574`) — asymmetric: a vless UUID or a WireGuard private key is readable from the detail route, a proxy password is not readable from any route. The UI does not compare the projected signature; it drops the card's cached IP block on save instead (`app.js:2633`).

## Invariants

Enforced by the store unless noted. "Breaks" = what a violation causes.

1. **`EgressType` is always one of the eight.** `SetEgress` normalizes then rejects anything outside `All` with 400 (`ProfileStore.cs:290-293`). Breaking it: downstream branches (`StartEgressCoreAsync`, `paintEgress`) fall into `direct`/tunnel fallbacks silently.
2. **A tunnel type ⇒ non-empty `VpnConfig` that parses as that same protocol, and `Proxy == null`.** `ProfileStore.cs:320-327`; the parse call is `VpnLink.TryBuild(normalized, config, null, …)` (`:323`), prefix/section checked at `VpnLink.cs:48-76`.
3. **`socks5` ⇒ `Proxy` non-null, `Type ∈ {http, socks5}`, valid host/port, `Enabled = true`, and `VpnConfig == null`.** `ProfileStore.cs:305-317`, `ValidateProxy` `:400-411`.
4. **`direct` ⇒ `Proxy == null` and `VpnConfig == null`.** `ProfileStore.cs:300-303`.
5. **`VpnEnabled == EgressTypes.IsTunnel(EgressType)`.** Written only in `SetEgress` (`:331`) and the backfill (`:717`); never accepted from the client.
6. **A tunnel ignores the stored proxy at launch.** `StartEgressCoreAsync` takes the tunnel branch on `profile.VpnEnabled` alone (`Sessions.cs:215-256`) and sets the env proxy to its own loopback child (`:239-246`).
7. **UDP relay exists only for `socks5` + enabled proxy.** `Sessions.cs:258`, `:320`.
8. **No window starts without a passing preflight** for `socks5` and for tunnel profiles, unless `WIZARD_EGRESS_SKIP_CHECK=1`. The check runs inside `SessionManager.StartAsync`, under the profile gate and after the slot reservation (`Sessions.cs:513-520`); `LauncherServer.StartSessionAsync` only resolves the profile (`LauncherServer.cs:1007-1016`). Only `alive` (and a non-empty IP) is required — an egress identical to the machine IP passes.
9. **Both loopback surfaces are loopback-only.** Relay socket binds `IPAddress.Loopback` (`UdpRelay.cs:39`); sing-box inbound declares `"listen": "127.0.0.1"` (`SingBoxRunner.cs:219-221`).
10. **A relay serves one client endpoint at a time, out of at most four remembered loopback senders.** The current endpoint changes only after the current has been silent ≥1 s or a different sender has produced two consecutive packets inside the 1 s window; eviction takes the coldest non-current entry, and replies go to `Current` (`UdpRelay.cs:113-116`, `ClientEndpoints` `:335-434`, `:138-142`).
11. **The SOCKS5 TCP control channel outlives the association.** Closing it ends UDP (`UdpRelay.cs:149-172`), so the relay never outlives its tunnel or proxy session.
12. **`--connect-address` is rewritten only by an egress scope.** `LaunchPlan.WithConnectAddress` (`LaunchPlan.cs:93-111`) is called at `Sessions.cs:55-57` and nowhere else.
13. **Config text cannot inject arbitrary JSON structure.** Values are inserted through `JsonObject` (`VpnLink.cs` throughout), so escaping is handled by the serializer; only the *values* are attacker-influenced.
14. **The declared type must match the pasted text.** WireGuard requires `[Interface]` (`VpnLink.cs:58-66`), the URI types require their own scheme prefix (`:47-76`).
15. **An empty proxy password field means "keep the old one"**, and only when host, port and username are unchanged (`ProfileStore.cs:311-316`, UI `app.js:2534`).
16. **A stored check belongs to the exit it was taken for.** `SetProxyCheck` compares `ProxyStatus.Signature` with `EgressSignature.Of(profile)` under the store gate and refuses a mismatch (`ProfileStore.cs:357-361`); `SaveProfile` re-applies the rule after copying a snapshot (`:438-444`). Breaking it: a green "IP выхода" for a node the profile no longer uses.
17. **A dead tunnel closes the window; scope disposal happens once.** `SessionTeardown.WatchTunnel` fires on the first `UnexpectedExit` (or an already-set `HasExited`), kills the client tree and disposes the scope (`Sessions.cs:370-398`); `EgressScope.DisposeAsync` ignores a second call (`:302-307`) and `KillTreeAsync` returns early for an already-dead process (`:353`).

## End-to-End Flows

### 1. `direct`

1. UI sends `PATCH /v1/profiles/{id}` with `{ egress: { type: "direct" } }` (`app.js:2612-2613`).
2. Route takes the `hasEgress` branch and calls `SetEgress(id, "direct", null, null)` (`LauncherServer.cs:461-466`), which nulls proxy and VPN (`ProfileStore.cs:300-303`).
3. `POST /v1/sessions` (`LauncherServer.cs:1007`) → the preflight returns `null` for `direct` without probing (`EgressPreflight.cs:69`).
4. `LaunchPlan.Build` finds `profile.Proxy == null`, so `ApplyProxyEnv` writes nothing (`LaunchPlan.cs:123-126`).
5. `RealSessionRunner` sees no tunnel and no socks5 proxy, returns `null` scope (`Sessions.cs:258-259`), the client keeps the real `--connect-address` (`LaunchPlan.cs:24`) and its own IP. `AnnounceNoEgress` stays quiet because the profile has no egress (`Sessions.cs:403-404`).

### 2. `socks5` with an `http` proxy

1. `SetEgress` validates and stores the `http` proxy (`ProfileStore.cs:305-316`).
2. Preflight under the gate: `ProxyTester.TestAsync(profile.Proxy)` for IP proof; `Socks5Probe.AssociateUdpAsync` is skipped because `UsesUdpRelay` is false for `http` (`EgressPreflight.cs:12-14`, `:52-53`). The window can start; TCP is proxied.
3. `LaunchPlan.ApplyProxyEnv` writes `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY` from `ProxyTester.ProxyUrl` and `NO_PROXY=127.0.0.1,localhost` (`LaunchPlan.cs:123-132`).
4. `StartEgressCoreAsync` returns `null` because `Type != "socks5"` (`Sessions.cs:258`), so game UDP goes out natively — behind a proxy, i.e. from the machine IP. `AnnounceNoEgress` now logs and progresses "без egress" because a proxy is enabled (`Sessions.cs:203-205`, `:401-409`).

### 3. `socks5` with a `socks5` proxy

1. Store validation as above, then preflight: `ProxyTester.TestAsync` for IP proof plus `Socks5Probe.AssociateUdpAsync` for UDP capability (`EgressPreflight.cs:51-53`); either throwing becomes 502 (`:55-61`). The probe association is thrown away (`Socks5Probe.cs:30-35`), so the check is not the session's association.
2. The status is stamped (`EgressPreflight.cs:63`) and `_store.SetProxyCheck(profileId, check)` persists it from `SessionManager` (`Sessions.cs:519`).
3. `LaunchPlan.Build` writes the env proxy (TCP).
4. `TryStartUdpRelayAsync` → `UdpRelay.StartAsync` (`Sessions.cs:334`): handshake and UDP ASSOCIATE (`UdpRelay.cs:64` → `Socks5Probe.cs:38-85`), `_remote.Connect(endpoint)` (`UdpRelay.cs:69`), three pump tasks (`:81-86`).
5. The relay returns `udp://127.0.0.1:<ephemeral>` (`UdpRelay.cs:46`); `WithConnectAddress` replaces the client's destination (`Sessions.cs:55-57`).
6. **Relay failure here is soft**: catch at `Sessions.cs:336-341` logs, shows a progress line, returns `null` → window starts with native UDP, and `AnnounceNoEgress` adds the "без egress" line (`:203-205`).
7. `EgressScope` is returned (`:266`) and disposed when the game process exits (`:120-133`).

### 4. Tunnel types (shared path)

1. `SetEgress(type, null, config)` parses via `VpnLink` and stores the trimmed text (`ProfileStore.cs:320-327`); error text from the parser becomes 400 `bad_request`.
2. Preflight: config parsed again (`EgressPreflight.cs:23-25`), then `SingBoxRunner.StartAsync` — **a full sing-box instance is started and stopped inside the gated launch, before the server info is fetched** (`:27-28`, disposed by `await using`).
3. `ProxyTester.TestAsync` through `127.0.0.1:<childPort>` (`:29-35`); the status is stamped (`:36`), not alive or no IP → 502 `egress_unreachable` (`:37-39`). `SessionManager` persists it (`Sessions.cs:519`).
4. `RealSessionRunner` takes the tunnel branch (`Sessions.cs:215`), builds the outbound again (`:217`), starts a **second** sing-box instance for the same profile and the same config path (`:220`).
5. `ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = runner.Port }` is synthesized (`:229-235`) and used for the relay only (`:236`).
6. Since the store nulls `Proxy` for tunnels, `:239` is always true and the three proxy env vars are overwritten with the child's loopback URL (`:241-245`) — this is what carries TCP.
7. `RelayLog` records the mapping (`:248`), the scope returns (`:249`) and the watchdog is armed once the patch gate has passed (`:115-117`).
8. Failure inside the try disposes the runner and rethrows (`:251-255`) — **hard failure**, unlike socks5.

### 5. Per-protocol config builders

| Type | Builder | Emitted shape | Notable validation |
|---|---|---|---|
| `wireguard` | `VpnLink.cs:380-473` | `{type:"wireguard", tag:"vpn", address:[…], private_key, peers:[{address, port, public_key, allowed_ips, pre_shared_key?}]}`, wrapped as `endpoints[]` + `route.final="vpn"` because outbound WireGuard is gone in sing-box ≥1.13 (`SingBoxRunner.cs:66-71`) | `[Interface]` required (`:60`); `Address`, `PrivateKey`, `PublicKey`, `Endpoint` required (`:425-429`); endpoint must be `host:port` (`:431-437`); `AllowedIPs` must cover the endpoint, else 400 (`:442-448`, `WireGuardRoutes` `:539-591`) |
| `vless` | `VpnLink.cs:147-211` | `{type:"vless", server, server_port, uuid, tls?, flow?, transport?}` | UUID, host, port required (`:153`); `security=reality` requires `pbk` (`:170-177`); `security=none` emits no TLS at all (`:160-168`) |
| `vmess` | `VpnLink.cs:323-378` | `{type:"vmess", server, server_port, uuid, security, transport?, tls?}` | base64 JSON with `add`, `id`, `port` (`:327-344`); `net=ws` and `tls=tls` drive optional blocks (`:355-374`) |
| `trojan` | `VpnLink.cs:213-241` | `{type:"trojan", server, server_port, password, tls}` | password, host, port required (`:217-221`); TLS is unconditional |
| `shadowsocks` | `VpnLink.cs:243-287` | `{type:"shadowsocks", server, server_port, method, password, plugin?, plugin_opts?}` | `method:password` split on the last `:` (`:251`); SIP002 `plugin` split on `;` — first segment to `plugin`, rest `;`-joined into `plugin_opts`, neither key for a plugin-free link (`:273-284`) |
| `hysteria2` | `VpnLink.cs:275-307` | `{type:"hysteria2", server, server_port, password, tls, obfs?}` | password, host, port required (`:279-283`); `obfs` needs both `obfs` and `obfs-password` (`:302-305`) |

`AddTransport` (`VpnLink.cs:475-495`) maps `type=ws|grpc`; `Query` (`:497-510`) is case-insensitive on keys and unescapes both halves. WireGuard parsing cuts every line at its first `#`, as wg-quick does (`:389-392`), and accumulates `AllowedIPs` across repeated lines so a dual-stack pair survives (`:413-421`).

### 6. `POST /v1/profiles/{id}/proxy/test`

- One path for every type: `CheckAsync(profile)` → `EgressProbe.CheckAsync` (`LauncherServer.cs:639`, `:657-675`; probe `EgressProbe.cs:9-14`). A tunnel parses, starts a throwaway sing-box and probes through it (`EgressProbe.cs:26-40`); everything else calls `ProxyTester.TestEgressAsync` with the stored proxy or `null` (`:42`), so direct profiles probe the machine IP.
- Every result is stamped with `EgressSignature.Of` before it leaves the probe (`EgressProbe.cs:12`), then persisted once by `SetProxyCheck` (`LauncherServer.cs:640`).
- The response is the flattened status plus `stored` (`:641-653`): `false` means the profile's egress changed during the probe and the value was dropped.
- Error mapping: `OperationCanceledException` and `ApiException` rethrown, everything else 502 `proxy_unreachable` (`:663-674`).
- The UI "Проверить соединение" button no longer PATCHes; it posts a draft to section 6a (`app.js:2560-2568`).

### 6a. `POST /v1/profiles/{id}/egress/test` (draft)

- Route registered before the `DELETE …/egress` branch (`LauncherServer.cs:348-349`). The profile id is only checked for existence (`:680`) — the body is authoritative.
- `EgressDraft.Apply` (`EgressProbe.cs:47-98`) accepts either the modal's `{ egress: {...} }` envelope or a bare object (`:52-54`), requires a string `type` (`:56-59`), rejects an unknown type (`:62-63`), and re-validates host/port or config exactly as `SetEgress` would (`:71-95`). A non-string `type` is a 400, not a cast error (`:58-59`).
- `EgressProbe.CheckDraftAsync` probes the temporary `Profile` and stamps it (`EgressProbe.cs:17-22`).
- Response carries `stored: false` (`LauncherServer.cs:703`); **nothing is written to the store**. Error mapping is the same 502 `proxy_unreachable` (`:696-699`).

### 7. `GET /v1/profiles/{id}/egress`

- Same shared probe (`LauncherServer.cs:748`), and the result **is** now persisted (`:749`) — the earlier asymmetry with `/proxy/test` is gone.
- Response: `profileId, proxy, vpn, proxyType, stored, alive, egressIp, country, countryCode, flag, latencyMs, error, checkedAt` (`:752-767`) — no `signature` field and no `systemVpn` field.
- Because it is a `GET` with side effects, every press of "Проверить IP" (`app.js:1519`) spawns and kills a sing-box process for a tunnel profile and rewrites `ProxyCheck`.

### 8. `GET /v1/egress/system`

`SystemVpn()` (`LauncherServer.cs:718-741`) enumerates `Up` interfaces, skips names starting `wizard-`, and matches the substrings `wireguard, wintun, openvpn, tap-, tailscale, amnezia, hiddify` against name+description. The UI shows a one-line warning on the accounts view only (`app.js:1156-1163`).

### 9. UI edit flow

Modal construction `app.js:2417-2574`: a `<select>` over the eight types, a SOCKS5-only proxy section, a tunnel-only textarea. `paintEgress` (`:2490-2505`) toggles both sections per type and rewrites the hint and placeholder. `buildProxy` (`:2519-2536`) refuses a missing host or a non-numeric port, drops an empty password so the server keeps the old one. The test button (`:2542-2573`) builds the same `egress` payload the save path builds and posts it to `/egress/test` with `timeoutMs: 0`, then renders `checkText` plus "(черновик — профиль не изменён)" (`:2568`); it no longer refreshes the profile list. Save (`:2600-2640`) PATCHes `egress` unconditionally and deletes the card's cached IP block (`:2633`). Card view: the proxy block renders only for `socks5` (`:1710`), everything else gets an "Изменить VPN / прокси" button (`:1712-1717`); the IP block is always appended (`:1719`).

## Process and Socket Lifecycle

### sing-box child (`SingBoxRunner`)

| Phase | Code | State |
|---|---|---|
| resolve binary | `:81-103` (cached getter), `:105-121` (`ResolveExecutable`) | `PATH` scan, then recursive walk of `%LOCALAPPDATA%\Microsoft\WinGet\Packages`; result cached statically under a lock, **misses stay uncached** (`:98`), `ResetExecutableCache` for tests (`:124-128`); miss → 409 `singbox_missing` (`:136-137`) |
| lease port | `:143`, `:364-389` | `SingBoxPortLease.Take()` binds `TcpListener(127.0.0.1, 0)`; the listener is held through config build and write |
| write config | `:152-165` | `tunnels/<id:N>/sing-box-{guid}.json` — a name per attempt, so concurrent starts of one profile do not overwrite each other; non-atomic `WriteAllTextAsync`; `DirectoryNotFound` is retried once after re-`CreateDirectory` |
| release + spawn | `:175-178` | lease released immediately before `Process.Start`; `ProcessStartInfo(exe)`, single argv string `run -c "<path>"`, no window, stdout+stderr redirected |
| readiness | `:251-289` | child-alive check per iteration, TCP connect + SOCKS greeting `05 01 00` every 150 ms (500 ms per connect), 8 s deadline; **child-alive re-check after the `0x05` answer** — a foreign listener does not count (`:272-276`) |
| retry | `:139-207`, `:292-298` | ≤3 attempts; retryable only `ApiException` `singbox_died` and `SocketException`; `singbox_missing` and cancellation never retry; a failed attempt is disposed before the next |
| steady | `:239-249` | stderr lines → log callback with `sing-box: ` prefix; **stdout subscribed but discarded** (`:246`) |
| exit signal | `:38-55` | `EnableRaisingEvents` + `Exited` handler; `UnexpectedExit` fires once for an exit we did not cause, including one that races `Dispose` (`_reported` guard, `:50-51`); the exit code is snapshotted into `_exitCode` (`:49`, `:57-61`) so `ExitCode` still answers after `Process.Dispose`; subscriber exceptions isolated per handler (`:67-71`); `HasExited` set for every exit (`:42`) |
| dispose | `:317-358` | idempotent via `_disposed`; a natural exit that raced here is classified, not swallowed (`:324-331`); else `_expectedExit = true`, `Kill(entireProcessTree)`, `WaitForExit(2000)` (`:339`), `Dispose()`; then `CleanupDir` (`:300-315`) deletes its own `*.json` and the directory only when empty |

The lease narrows the free-port window rather than closing it; the retry on a fresh port is the real guarantee (comment at `:361-363`). The tunnel directory is now removed on dispose, so `tunnels/` does not accumulate and no config with keys or UUIDs survives a closed window — the plaintext file still exists for the lifetime of the run, and a concurrent start of the same profile keeps the shared directory alive.

### SOCKS5 association (`Socks5Probe`)

`AssociateAsync` opens `TcpClient` (`:49`), greets (`:87-102`), optionally authenticates with RFC 1929 (`:104-122`), sends `UDP ASSOCIATE` with `0.0.0.0:0` (`:124-127`), parses `BND.ADDR`/`BND.PORT` (`:128-160`). A literal `0.0.0.0` reply is replaced by the TCP peer address (`:61-64`). Total budget 5 s (`:23`, `:46-47`). The returned `TcpClient` is the association's lifetime; `Socks5Association.Dispose` closes it (`:13-16`).

### Relay (`UdpRelay`)

| Phase | Code | Notes |
|---|---|---|
| construct | `:26-46` | local `UdpClient` on `127.0.0.1:0`; remote `UdpClient` family chosen by "does the endpoint contain `:`" (`:40-42`) |
| association ownership | `:66-94` | internal overload takes a ready association; any failure after the handshake disposes it before rethrowing (`:86-93`), success leaves the relay as sole owner |
| connect | `:81` | `UdpClient.Connect(host, port)` — synchronous DNS |
| pumps | `:96-101` | three detached tasks: client→relay, relay→client, TCP watchdog |
| sender table | `:113-116`, `:335-434` | loopback-only, capacity 4, 1 s sticky window, switch needs two consecutive packets or a silent current, coldest non-current evicted |
| replies | `:138-142` | sent to `_clients.Current`, never to the datagram's own source |
| watchdog | `:149-172` | reads the control socket; 0 bytes or socket error cancels the relay |
| dispose | `:174-184` | idempotent, cancels, closes all three sockets — including the association's `TcpClient` (`:181`) |

The relay port is ephemeral and **unauthenticated**: any local process that finds it can inject datagrams into the profile's tunnel. The sender table bounds that to the four most recent loopback senders, keeps a speaking client in place against a single stray packet, and follows a reconnect on a new port within two packets. Two limits stay: the two-packet rule is rate-blind, so a stray stream above roughly 20 Hz still takes the window while the game speaks, and the constructor allocates `_local` (`:39`) before `_remote` (`:40`) — a throw from the second socket leaves `_local` to the finalizer, while the association itself is still closed by the caller's catch (`:86-93`).

### Ownership chain

`EgressScope` (`Sessions.cs:287-312`) holds `(relay, tunnel?)` and disposes relay before tunnel; `_disposed` makes a second `DisposeAsync` a no-op (`:302-307`), because the watchdog and the exit task can race.

Two closers exist:

1. The normal one — a detached `Task.Run(WaitForExitAsync → DisposeAsync)` (`:120-133`), so relay teardown is not on the session's critical path.
2. The failure one — `SessionTeardown.WatchTunnel` (`:115-117`, `:370-398`), armed **after** the HWID patch gate has passed. It subscribes to `UnexpectedExit` first, then replays `HasExited` for a tunnel that died before the subscription (`:392-395`), so a death in the patch window is not lost. One `Interlocked` guard (`:373`, `:377-378`) makes it fire once; it logs and progresses the exit code, calls `KillTreeAsync`, then disposes the scope. The handler is detached from the event when the client exits (`:396-397`).

`KillTreeAsync` (`:349-367`) kills the tree and awaits `WaitForExitAsync` under a 2 s `CancellationTokenSource`, logging either the timeout (`:363-366`) or a `Win32Exception`/`InvalidOperationException` (`:359-362`). It is also used by the patch-gate catch (`:108`) and the cancelled-egress path (`:58-63`), where the client would otherwise keep running against a relay that is being torn down.

`SessionManager.Stop`/`StopProfile`/`Sweep` kill and dispose the game `Process` through `ReleaseProcess` (`:577-591`, `:592-609`, `:692-706`, `:734-762`, kill+`WaitForExit(2000)` at `:742-746`) but hold no reference to the scope — closing the window still relies on the detached exit task, not on the manager.

## Trust Boundaries

| # | Boundary | Crosses | Validated by | Gap |
|---|---|---|---|---|
| B1 | WebView2 UI → loopback API | JSON bodies incl. proxy passwords and tunnel configs | token (`LauncherServer.cs:302`), Origin (`:299`), Host (`:290`), media type (`:305-310`), 1 MB cap (`:1078-1081`) | static files are served before the token gate (`:291-295`, only Host checked) |
| B2 | UI values → store | eight types, hosts, ports, config text | `SetEgress` + `ValidateProxy` + `VpnLink` | field lengths unbounded; proxy password has no length cap |
| B3 | config text → sing-box JSON | every pasted URI / `.conf` | prefix/scheme test, required-key presence | no schema authority on either side; sing-box is the only real arbiter |
| B4 | launcher → `sing-box.exe` | `run -c <configPath>` argv, JSON file | none | binary found via `PATH` first (`SingBoxRunner.cs:105-112`) — a planted `sing-box.exe` wins over WinGet |
| B5 | launcher → proxy / provider | proxy credentials, tunnel secrets | TLS only if the protocol says so | an `http` proxy sends credentials in cleartext; `security=none` VLESS sends the UUID in clear |
| B6 | proxy → relay | `BND.ADDR`, `BND.PORT`, relayed payload | SOCKS5 version/REP checks (`Socks5Probe.cs:128-133`), RSV and ATYP checks (`UdpRelay.cs:279-307`) | relay endpoint host is trusted as-is; FRAG is not |
| B7 | any local process → relay port | raw datagrams | none | spoofed/competing senders can stall or inject |
| B8 | any local process → sing-box SOCKS port | SOCKS requests | none (no inbound auth, `SingBoxRunner.cs:217-222`) | the window's tunnel is usable by every local process while up |
| B9 | disk | `sing-box-<guid>.json` with keys, `profiles.enc` with all secrets | DPAPI+AES-GCM for the store only | the tunnel file is plaintext for the lifetime of the run; it is deleted on dispose (`SingBoxRunner.cs:356`) but a hard launcher kill leaves it behind |
| B10 | game process env | `HTTP_PROXY` with an escaped password, `WIZARD_HWID`, auth token | none | readable by same-user processes |
| B11 | IP-check services | the exit IP and the fact of the probe | HTTPS to `ipwho.is` (`ProxyTester.cs:12`) | fallbacks are plain HTTP (`:89`) |

## Failure Modes

| Trigger | Where it surfaces | Blast radius | Recovery |
|---|---|---|---|
| sing-box absent | 409 `singbox_missing` (`SingBoxRunner.cs:136-137`) | launch and both check routes fail | `winget install SagerNet.sing-box` |
| sing-box exits during readiness | 502 `singbox_died` incl. exit code (`:256-258`, `:274-276`) | that attempt; retried on a fresh port up to 3 times | fix config |
| config does not parse | 400 `vpn_invalid` (`Sessions.cs:217-218`, `EgressPreflight.cs:23-25`, draft `EgressProbe.cs:91-92`) | that launch / check | re-paste |
| port stolen between release and spawn | sing-box bind error → 502 `singbox_failed` | that launch | retry by hand |
| preflight IP dead / empty | 502 `egress_unreachable` (`EgressPreflight.cs:37-39`, `:64-65`) | window does not start; the throw unwinds through `SessionManager` and releases the reserved slot (`Sessions.cs:552-560`) | fix node; `WIZARD_EGRESS_SKIP_CHECK=1` to bypass |
| socks5 proxy without UDP ASSOCIATE | 502 `egress_unreachable` from preflight (`EgressPreflight.cs:52-53`, `:55-61`) | window does not start | pick a UDP-capable proxy or a tunnel. An `http` proxy no longer needs UDP ASSOCIATE (`:12-14`) |
| relay start fails **after** preflight (socks5) | log + progress line, `null` (`Sessions.cs:336-341`), then "без egress" (`:203-205`) | window runs with **native UDP** | none automatic |
| relay start fails (tunnel) | rethrow after runner dispose (`Sessions.cs:251-255`) | window does not start | retry |
| control channel drops mid-game | watchdog cancels both pumps (`UdpRelay.cs:170-172`) | only the relay: game UDP silently goes nowhere, TCP survives | relaunch the window |
| tunnel process killed mid-game | `SessionTeardown.WatchTunnel` (`Sessions.cs:370-398`): log + progress, client tree killed, scope disposed | window closes instead of falling back to the home IP | relaunch; the window is gone by design |
| game process start throws | scope disposed (`Sessions.cs:89-95`) | that launch | retry |
| launch cancelled during egress start | `KillTreeAsync` not yet needed; scope disposed (`Sessions.cs:58-63`) | that launch | retry |
| proxy pending wrong scheme | UI accepts `http`, launcher only relays for `socks5` (`app.js:2437-2444` vs `Sessions.cs:258`) | UDP goes out natively — now announced as "без egress" | choose SOCKS5 |
| egress check hits 429/abusive provider | fallback services (`ProxyTester.cs:41-58`, `:78-116`) | check may still pass on a plain-HTTP answer | — |
| user sets `WIZARD_EGRESS_SKIP_CHECK=1` | both preflight branches skipped (`EgressPreflight.cs:18-19`) | nothing proves the exit before the window starts | unset it |

A failed launch always releases the reserved slot and clears the progress entry (`Sessions.cs:552-560`); the reserved-slot bookkeeping itself is correct.

## Where Each Concern Lives

| Concern | Location |
|---|---|
| closed type set, alias normalization | `Models.cs:6-31` |
| exit identity, password exclusion | `EgressSignature.cs:11-24` |
| type → config validation, config → JSON, `AllowedIPs` coverage | `VpnLink.cs:11-104` (dispatch), per-protocol builders `:147-473`, `WireGuardRoutes` `:539-591` |
| port lease, spawn, readiness, retry, kill, tunnel-dir cleanup | `SingBoxRunner.cs:130-358` |
| SOCKS5 greeting, auth, UDP ASSOCIATE parsing | `Socks5Probe.cs:87-161` |
| association ownership across `StartAsync` | `UdpRelay.cs:53-94` |
| UDP framing / deframing | `UdpRelay.cs:227-320` |
| loopback binding, bounded sender table, reply target, watchdog | `UdpRelay.cs:38-46`, `ClientEndpoints` `:335-434`, `:138-142`, `:149-172` |
| IP probe, proxy URL, `WebProxy` creds | `ProxyTester.cs:16-116`, `:160-179` |
| single check entry, draft probe, draft payload parsing | `EgressProbe.cs:9-43`, `EgressDraft` `:47-107` |
| preflight gate, skip env, UDP-vs-HTTP decision | `EgressPreflight.cs:12-70` |
| connect-address normalization, default port, scheme whitelist | `EgressAddress.cs:8-30` |
| scope selection, env proxy, soft/hard failure split | `Sessions.cs:200-267`, `:314-342` |
| scope disposal on exit, tunnel watchdog, kill-then-wait, "без egress" | `Sessions.cs:120-133`, `:302-311`, `:345-410` |
| preflight under the profile gate | `Sessions.cs:500-520` |
| test / draft test / egress / system-VPN routes | `LauncherServer.cs:636-768` |
| PATCH precedence (`egress` wins) | `LauncherServer.cs:461-467`, `:515-526` |
| store transitions, password retention | `ProfileStore.cs:288-337` |
| check write guard, signature re-check on save | `ProfileStore.cs:352-368`, `:423-450` |
| list/detail projections | `ProfileStore.cs:528-585`, `CloneStatus` `:665-676` |
| one-time backfill + `.bak` | `ProfileStore.cs:44-60`, `:693-722` |
| env proxy from the plan | `LaunchPlan.cs:121-132` |
| connect-address rewrite | `LaunchPlan.cs:91-111` |
| selector, conditional sections, draft test button | `app.js:2417-2574` |
| IP card block, check button | `app.js:1496-1531` |
| system-VPN banner | `app.js:1156-1163` |
| relay log | `Sessions.cs:269-285` |

## Open Risks

Audit register. IDs E3, E13, E14, E17, E18, E20, E22 and E25 are the ones the hardening plans (`03.1-01`, `03.1-02`) cite explicitly; the remaining rows are ordered around them and may shift by one against the parent audit.

`03.1-01`, `03.1-02` and `03.1-03` are merged: the rows they close are marked below. The plans' citations do not line up with this register. From `03.1-01`: its **E22** is the executable scan (here **E12**) and its **E20** is the tunnel directory (here **E11**). From `03.1-03`: its **E7/E23** are the stale checks (here **E24**), its **E12** is the preflight gate (here **E2**), its **E15** is address normalization (here **E1**), its **E9** is the draft endpoint (here **E25**) and its **E5** is kill-before-dispose (here **E20**). `03.1-02` cites this register's own **E14**, **E17**, **E18** and **E25**, so those rows carry both readings where they collide. Every colliding row is annotated.

| E | Risk | Where |
|---|---|---|
| E1 | ~~An unparsable `--connect-address` silently yields no egress at all~~ **Closed by 03.1-03** (the plan files this as E15). `EgressAddress.TryNormalize` replaces the inline `Uri.TryCreate`: schemes other than `udp`/`ss14`/`ss14s` are rejected, a missing port becomes 1212, and a profile that carries an egress but ends with no scope logs and progresses "без egress" instead of returning silently | `EgressAddress.cs:8-30`, `Sessions.cs:203-205`, `:401-409` |
| E2 | **Half closed by 03.1-03** (the plan files this as E12). The preflight moved out of the HTTP handler into `SessionManager.StartAsync`, under the profile gate and after the slot reservation, with its own "Проверяю выход…" progress line; it still runs before any session exists, so `launch-status` remains the only channel for up to ~18 s | `Sessions.cs:513-520`, `LauncherServer.cs:1007-1016` |
| E3 | ~~Free-port TOCTOU: the listener is stopped before spawn~~ **Closed by 03.1-01.** `SingBoxPortLease` holds the port until immediately before `Process.Start`; a lost race retries on a fresh port (≤3 attempts), and readiness re-checks that the child is alive after the `0x05` greeting | `SingBoxRunner.cs:139-207`, `:251-289`, `:364-389` |
| E4 | Two sing-box instances per launch — preflight and session — with two handshakes and two config writes | `EgressPreflight.cs:27-28`, `Sessions.cs:220` |
| E5 | **Half closed by 03.1-01.** The config name is per attempt (`sing-box-{guid}.json`), so concurrent starts of one profile no longer overwrite each other's port; the write itself is still non-atomic | `SingBoxRunner.cs:152-165` |
| E6 | Readiness accepts a SOCKS greeting from anything listening; it never proves the listener is our child | `SingBoxRunner.cs:251-289` |
| E7 | sing-box stdout is swallowed, so diagnostics that go there are lost (in `03.1-03` this ID means the stale check — see E24) | `SingBoxRunner.cs:246` |
| E8 | `run -c "<path>"` is one argv string rather than an `ArgumentList` | `SingBoxRunner.cs:167` |
| E9 | Dispose kills the tree and now waits, but the wait is still not independently proven. `WaitForExit(2000)` runs after `Kill` (`:338-341`); `Dispose_kills_the_child_before_returning` (`EgressTests.cs:857-882`) asserts the child is gone when `DisposeAsync` returns, yet nothing exercises the 2 s expiry — a child that ignores the kill is untested, so "never leaves an orphan" rests on a fast-dying child (in `03.1-03` this ID means the draft endpoint — see E25) | `SingBoxRunner.cs:333-349` |
| E10 | No retry or backoff on start failure; readiness deadline is 8 s flat | `SingBoxRunner.cs:130-131` — retry now exists, but the deadline is still a flat 8 s with no backoff |
| E11 | **Deletion closed by 03.1-01** (the plan files this as E20). `tunnels/<id>/sing-box-{guid}.json` is still plaintext (keys, UUIDs) for the lifetime of the run; `DisposeAsync` deletes its own `*.json` and removes the directory only when empty | `SingBoxRunner.cs:300-315`, `:356` |
| E12 | ~~Every start re-walks the whole WinGet package tree~~ **Closed by 03.1-01** (the plan files this as E22; in `03.1-03` this ID means the preflight gate — see E2). Lock-guarded static cache, successful resolutions only, misses uncached so a later `winget install` is picked up | `SingBoxRunner.cs:78-128` |
| E13 | ~~`UnexpectedExit` had no subscriber~~ **Closed.** 03.1-01 made the exit report exact-once and isolated subscriber errors; 03.1-03 added the consumer: `WatchTunnel` subscribes right after the patch gate and replays `HasExited` for a tunnel that died during that gate, fires once, kills the client tree with `KillTreeAsync` and disposes the scope. **The helpers are tested in isolation** (`LauncherTests.cs:2271-2367`); the `RealSessionRunner` call sites — the cancel path, the patch-gate catch and the subscription itself (`Sessions.cs:58-63`, `:108`, `:115-117`) — have no direct test | `Sessions.cs:370-398`, `SingBoxRunner.cs:35`, `:38-55` |
| E14 | ~~Relay latched the first loopback sender forever; a client restart on a new port lost UDP~~ **Closed by 03.1-02.** `ClientEndpoints` keeps at most four loopback senders under a 1 s sticky window; a different sender becomes current only after two consecutive packets inside the window, or once the current has been silent for ≥1 s. Eviction takes the coldest non-current entry, the current is never evicted, and a switch is logged once instead of per packet. **Honest limit: the two-packet rule is rate-blind** — a stray burst at roughly ≥20 Hz still takes the window while the game speaks | `UdpRelay.cs:113-116`, `ClientEndpoints` `:335-434`, replies `:138-142` |
| E15 | Relay accepts datagrams from any loopback port with no auth (in `03.1-03` this ID means address normalization — see E1); the sender table only bounds *which* loopback sender is answered, it does not authenticate it | `UdpRelay.cs:110-111`, `:378-379` |
| E16 | Fragmented SOCKS5 UDP (`FRAG != 0`) is dropped without reassembly | `UdpRelay.cs:282-283` |
| E17 | ~~`AllowedIPs` was not compared with the peer endpoint, so a config that routes around the tunnel still reported healthy~~ **Closed by 03.1-02.** `WireGuardRoutes.Covers` parses IPv4 and IPv6 CIDR including prefix 0 and the full prefix, compares masked bytes, and answers `NotCovered` — a 400 at save time through `TryBuild` (`ProfileStore.cs:323-324`). A domain endpoint, an unparseable entry or another address family is `Unknown` and accepted, because DNS is not resolved at build time. Inline `#` comments are stripped line-wise, as wg-quick does | `VpnLink.cs:442-448`, `WireGuardRoutes` `:539-591`, comment strip `:389-392`, `EgressTests.cs:269-312` |
| E18 | ~~Shadowsocks SIP002 `plugin`/`plugin_opts` were dropped, so obfs-only nodes broke~~ **Closed by 03.1-02.** `plugin` becomes `plugin` plus a `;`-joined `plugin_opts`; a plugin-free link gets neither key, and the already-correct vmess ws transport is pinned by a regression test so it cannot be dropped quietly | `VpnLink.cs:273-284`, `EgressTests.cs:317-353`, `:100-109` |
| E19 | Multiple `Address` values collapse to the first, and the default `allowed_ips` is IPv4-only | `VpnLink.cs:408`, `:439-440` |
| E20 | **Half closed by 03.1-03.** A socks5 relay failure still degrades to native UDP while the same failure on a tunnel aborts the launch, but it is no longer silent: `AnnounceNoEgress` writes relay.log and a progress line, and the cancel path now kills the client tree before disposing the scope | `Sessions.cs:336-341` vs `:251-255`, `:401-409` |
| E21 | **Association half closed by 03.1-02** (see E25): every post-handshake failure disposes the association before rethrowing, so the `TcpClient` no longer leaks. **Residual:** the constructor allocates `_local` (`UdpRelay.cs:39`) before `_remote` (`:40`); if the second socket throws, `_local` is left to the finalizer, while the association is still closed by the caller's catch (`:86-93`) | `UdpRelay.cs:39-42`, `:86-93` |
| E22 | `Socks5Probe` substitutes the TCP peer for a literal `0.0.0.0` reply — wrong for proxies that relay elsewhere (in the plan `03.1-01` this ID means the executable scan — see E12) | `Socks5Probe.cs:61-64` |
| E23 | IP proof can rest on plain-HTTP `ipify`/`ifconfig` answers (in `03.1-03` this ID means the stale check — see E24) | `ProxyTester.cs:89` |
| E24 | ~~`ProxyCheck` is written by whichever probe finishes last, with no config fingerprint~~ **Closed by 03.1-03** (the plan files this as E7/E23). `ProxyStatus.Signature` is stamped from `EgressSignature.Of` (type + route, password excluded) by the one probe both real paths go through; `SetProxyCheck` returns `false` and keeps the stored value on a mismatch; `SaveProfile` re-checks so a token refresh can neither resurrect nor wipe a check | `EgressSignature.cs:11-24`, `EgressProbe.cs:9-22`, `ProfileStore.cs:352-368`, `:438-444` |
| E25 | ~~The test button PATCHes before testing, so an exploratory check persists values~~ **Closed by 03.1-03** (the plan files the endpoint as E9). The modal posts a draft to `/egress/test`, which proves it with `stored:false` and writes nothing; the card's cached IP block is dropped on save. An `http` proxy is still offered, but it no longer has to answer UDP ASSOCIATE — `UsesUdpRelay` gates that on the proxy type, so the window starts. **The same ID is closed a second time by 03.1-02, where E25 is the association leak:** the internal `StartAsync(association, …)` disposes the association on every post-handshake failure before rethrowing, success hands ownership to the relay, and `DisposeAsync` stays idempotent | `app.js:2560-2568`, `:2633`, `LauncherServer.cs:678-714`, `EgressPreflight.cs:12-14`, `UdpRelay.cs:66-94`, `:174-177`, `EgressTests.cs:357-433` |

## References

- `docs/vault/egress.md` — design, live evidence, stated limits.
- `docs/status.md:38-41`, `:122-123` — shipped state and the audit's remaining items.
- `docs/spec-udp-relay.md` — RFC 1928 contract for `Socks5Probe`/`UdpRelay`.
- `.planning/phases/03-egress-isolation/03-01-PLAN.md`, `03-02-PLAN.md` — typed egress and preflight contracts.
- `.planning/phases/03.1-egress-hardening/03.1-01-PLAN.md`, `03.1-02-PLAN.md`, `03.1-03-PLAN.md` — hardening contracts and E-id citations.
- `tests/Wizard.Launcher.Tests/EgressTests.cs` — closed set, type/text mismatch, tls-off, vmess shape (`:100-109`), backfill, signature stability and mutation (`:146-255`), `AllowedIPs` coverage and inline comments (`:269-312`), SS plugin shapes (`:317-353`), association dispose on failure / ownership on success / idempotent dispose (`:357-433`), the sender table (`:439-560`), address normalization (`:562-605`), port lease, retry classifier, tunnel-dir cleanup, exit reporting, `Dispose` wait (`:857-882`).
- `tests/Wizard.Launcher.Tests/LauncherTests.cs:1851-1920` — framing only; `:2087-2144` — draft endpoint (no store write, envelope, type mismatch); `:2146-2249` — shared persistence, preflight under the gate, UDP-vs-HTTP, skip env; `:2251-2390` — kill-then-wait, both watchdog cases, "без egress"; `:2392-2400` — `FakePreflight`.
- `tests/Wizard.Launcher.Tests/SingBoxExecutableCollection.cs` — serializes the tests that swap `SingBoxRunner.ExecutableOverride`.

---

*Egress analysis: 2026-11-06*
