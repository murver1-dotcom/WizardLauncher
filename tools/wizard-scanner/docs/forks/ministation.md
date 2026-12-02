# Fork profile: ministation

| Field | Value |
|-------|-------|
| Address | `ss14://ss14.ministation.ru:1214` |
| API base | `http://ss14.ministation.ru:1214/` |
| Fork | `ministation` |
| Engine | `295.0.2` |
| Upstream | weekly from Goob-station |
| Probed | 2026-11-18 (live `/status` + `/info`) |
| Machine dump | [`data/fork-profiles/ministation.json`](../../data/fork-profiles/ministation.json) |

## Scanner (HTTP, no game client)

### Available now

| Source | Fields |
|--------|--------|
| `GET /status` | `name`, `players`, `soft_max_players`, `tags` (`region:eu_e`, `lang:ru`, `rp:med`), `map`, `preset`, `round_id`, `round_start_time`, `panic_bunker`, **`run_level`** (extra) |
| `GET /info` | `connect_address` = `udp://ss14.ministation.ru:1214` (**real IP/host published**), `auth.mode=Optional`, `auth.public_key`, full `build` (fork_id/version/engine/hash/manifest/cdn), `desc`, `links` (Discord/Wiki/Telegram) |
| Hub | Listed on Wizards hub; hub `/api/servers/info` mirrors `/info` |

### Extra status key (fork)

- `run_level` — ticker run level (lobby / in-round / etc.). Goes into `status_extras` / `raw.live_status`.

### Not exposed on this host

| Endpoint | Result | Meaning |
|----------|--------|---------|
| `/admin/info` | **401** | Exists but needs admin token — not for anonymous scanner |
| `/metrics`, `/prometheus` | 404 | No public Prometheus (unlike Lust Spectrum) |
| Player connection IPs | — | No `ss14_proxy` metrics surface |

**Verdict (scanner):** rich public status + full build/CDN + real `connect_address`. No storyteller/Prometheus depth. Admin-only HTTP gated.

## Radar (in-game ghost/crew + cheat)

Base: Goob-like content + `_Mini.*` modules. Evidence: `docs/vault/pentest/attack-surface.md`.

### Readable in PVS (cheat overlays / ingest)

| Signal | Ghost | Crew | Notes |
|--------|-------|------|-------|
| Position, name, mob state, HP/icons | yes | yes | ESP / ESP+ |
| Job / mindshield / wanted icons | often | with HUD / Show* hack | chrono-visor style |
| Antag icons / ungated comps | partial | partial | Goob rev comps often open; traitors via mind — usually **not** |
| Ckey | weak | weak | needs Actor / admin PlayerList |
| Staff admin flags of others | no | no | admin packets only |
| Full antag roster | no | no | unless admin session |

### Fork-specific radar-adjacent surfaces (need live verify)

| Surface | Use for radar |
|---------|----------------|
| `RequestCrewManifestMessage` | crew jobs/names if server answers non-admin |
| `VotePlayerListRequestEvent` | player list for votes |
| `GhostWarpsRequestEvent` | warp points (navigation) |
| `RequestPvsScaleEvent` | if ungated → map-wide entity feed |
| `ExamineSystem` far examine | name/desc through walls |
| NPC/path/HTN debug | NPC x-ray if ungated |
| Ghost role EUI | open antag/job **roles**, not who took them |
| `_Mini.AntagTokens` / coin shop | economy UI state — not other players' antag truth |

### Not available to radar via HTTP

Coins balance, antag token inventory, sponsor status — server/DB; client may show **own** UI only.

## Summary for Wizard pipeline

| Layer | MiniStation |
|-------|-------------|
| Hub discovery | yes |
| Live status richness | **high** (map/preset/round/`run_level`) |
| Connect address | **yes** (explicit) |
| Build/CDN | **yes** (cdn.ministation.ru) |
| Prometheus / proxy IPs | **no** |
| Admin HTTP | gated 401 |
| Radar PVS | standard Goob+ESP+ |
| Radar global antags | only with admin or leak (D1/D3/D4 to verify) |

Next fork: pick from feed `summary.forks` after a full scan, or name the next address.
