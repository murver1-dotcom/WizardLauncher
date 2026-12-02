<!-- layer: doc | responsibility: label PoC/debug tools so collaborators do not delete them -->
# DEBUG TOOLS — `tools/poc/`

**Keep these.** They are intentional debug / PoC utilities for launcher development. Collaborators and vibe-coding passes must **not** delete this folder “as cleanup” unless a PR explicitly replaces the tool.

| Tool | Safe to keep in private repo? | Notes |
|------|-------------------------------|--------|
| `hwid-probe.ps1` | **Yes** | Registry backup/show/set/restore for Robust HWID sources. No owner secrets in script. |
| `socks5-udp-test.py` | **Yes** | Checks SOCKS5 UDP ASSOCIATE. Pass proxy on CLI; do not hardcode live proxies. |
| `cdn-probe/` (`Program.cs`, `cdn-probe.csproj`) | **Yes** (source only) | One-off CDN HTTP/1.1 vs 2 probe via `PROBE_URL` env. Do not commit `bin/` / `obj/`. |
| `__pycache__/` | **No** | Bytecode cache — should not be tracked. |

Related write-up: [`docs/poc.md`](../../docs/poc.md).

Publish-time secret gate (not a PoC, but related): `tools/publish/secrets-scan.ps1`.
