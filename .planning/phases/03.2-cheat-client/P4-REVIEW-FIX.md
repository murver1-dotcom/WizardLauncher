---
phase: P4-egress-transport
applied: 2026-11-08
source: P4-REVIEW.md, SECURITY.md, P4-VERIFICATION.md
---

# P4: fix record

Every finding is either fixed with a test, or accepted with a recorded reason. Nothing was waived silently.

## Criticals

| ID | Disposition | Commit |
|---|---|---|
| CR-01 launcher/game disagree about the exit for an http proxy | Fixed: `EgressProxy` honours any enabled proxy; `BuildProxy` already picks the scheme. Tests `Egress_proxy_follows_a_http_proxy_without_preflight`, `Egress_proxy_is_null_without_any_exit`. | `b4030e7` |
| CR-02 handoff assumed, not enforced | Fixed: `PreflightResult.Take()` hands the tunnel once, `Taken` drives the caller's `finally`, a borrowed tunnel without `LocalProxy` is returned and a fresh one raised. Test `Preflight_tunnel_is_handed_over_only_once`. | `b4030e7` |

## Warnings

| ID | Disposition | Commit |
|---|---|---|
| WR-01 double dispose / not idempotent | Fixed: `Take()` + `_disposed` guard; the caller no longer disposes a taken tunnel. | `b4030e7` |
| WR-02 readiness probe passed on an auth rejection | Fixed: probe offers both methods and performs RFC 1929, requires `01 00`. | `fix(tunnel): prove the inbound credentials during readiness` |
| WR-03 per-launch client never disposed | Fixed: client disposed in the launch `finally`. | `fix(egress): send the token refresh through the exit and free the client` |
| WR-04 client timeout escaped as HTTP 408 | Fixed: `FindBuildAsync` treats a client timeout as "try the next mirror". | same |
| WR-05 token refresh from the home IP | Fixed: `IAuthClient.RefreshAsync` takes a client; the session passes the exit client. | same |
| WR-06 leak command + missing env test | Fixed: PLAN §2.4 carries `--user/--pass` and says where the pair is printed; test `Launch_plan_env_carries_proxy_credentials_and_no_proxy`. | `f5736a1` |
| WR-07 pid file per profile | Fixed: pid named after the attempt's config; cleanup deletes only its own pair; null guard in `TryDelete`. | `fix(tunnel): keep each tunnel's config and pid to itself` |
| WR-08 UDP relay unauthenticated | Accepted as a boundary (protocol has no token channel): documented with its exact conditions in `egress.md`. | `949304c` |
| WR-09 missing coverage | Partly fixed: reuse/once-handoff, http-proxy fallback, env credentials, inspect-through-exit. Cancellation-vs-502 and a real download through the client stay open, named here. | several |
| WR-10 reused tunnel keeps the preflight log sink | Accepted: both sinks write the same relay log; a split would need the runner to carry a second sink. | — |

## Info

IN-01 (Tunnel/LocalProxy only by convention) fixed by the `Take()` contract; IN-02..IN-05, IN-07..IN-10 style and doc nits are recorded in the review and left for the phase that touches the file again; IN-06 (UI check direct) fixed through `CheckEgressAsync` + `Server_check_uses_profile_egress`.

## Verifier blockers

1. Inspect path went direct for a tunnel profile — fixed by raising a real exit for the check and tearing it down (`CheckEgressAsync`, `CheckEgress`), test above.
2. Warning budget — back to the two pre-existing nullable warnings.
3. `CleanupFiles(dir, configPath, null)` reached `File.Delete(null)` — `TryDelete` takes a nullable path.
