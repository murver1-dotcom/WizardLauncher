# Radar capability matrix (ghost / crew bot)

Radar = in-game client (cheat overlay + optional ghost worker) that **reads replicated ECS / UI packets** and POSTs snapshots to the closed scanner API (`POST /radar/ingest`). It is **not** part of the launcher binary.

## Transport

| Path | Auth | Role |
|------|------|------|
| `POST /radar/ingest` (alias `/esp-plus/ingest`) | Bearer / `X-Wizard-Scanner` | Upsert entities |
| `GET /radar` (alias `/esp-plus/feed`) | same | Snapshot for Discord / PrivateApi / ESP++ client |

Entity key convention: prefer `net:{NetEntity}` or `session:{UserId}` so merges stay stable across ticks.

## What the client can see

Legend: **L** living crew, **G** ghost observer, **C** raw ECS (cheat bypasses HUD gates), **A** admin session packets, **S** server-only.

| Signal | L | G | C (in PVS) | A | Notes |
|--------|---|---|------------|---|-------|
| Position / sprite / mob state | yes | yes | yes | yes | Bound by PVS + eye range |
| Display name | yes | yes | yes | yes | MetaData |
| Ckey (session) | rare | rare | if `Actor` / PlayerList match | yes | Often null without admin list |
| Job icon / ID card job | HUD / ID | ghost icons | networked ID + icons | yes | Forged IDs possible |
| Mindshield | sec HUD | ghost | networked on mob | yes | |
| Wanted / criminal icon | sec HUD | ghost | `CriminalRecordComponent` icon | yes | Not full record DB |
| Antag status icons | equipment / ShowAntagIcons | many `VisibleToGhosts` | whatever replicated | yes | Session-specific antags gated |
| Body antag comps (nuke ops, ungated forks) | sometimes | sometimes | if GetState allows | yes | Fork-dependent |
| Others' mind roles / objectives | no | no | **no** (minds not in PVS) | PlayerInfo | Server truth |
| Full player antag roster | no | no | no | `FullPlayerListEvent` | Admin only |
| Staff AdminFlags | no | no | self only | yes | Not other admins' flags |
| Ghost role menu (open roles) | — | EUI | same | yes | Roles available, not who is antag |
| Map-wide ESP | no | no | no without PVS hacks | tools | See pentest D1 PVS scale |

## Practical bot modes

1. **Ghost + cheat overlays** — best default: roam / observe, collect PVS entities, apply chrono-visor-style Show* components locally, ingest badges (job, mindshield, wanted, antag icons).
2. **Living crew + cheat** — same PVS limits; some antag comps only replicate to role members unless fork opens GetState.
3. **Admin account** — only if you control an admin: PlayerList gives Antag + job for everyone; do not rely on this for a public product path.
4. **Fork adapters** — optional Prometheus / `/admin/info` remain **out of band** (Lust-style); wire as extra_servers + custom poll later, not in the universal hub loop.

## Ingest schema (pull everything, filter later)

```json
{
  "serverAddress": "ss14://host:1212",
  "viewer": { "mode": "ghost|crew|admin", "ckey": "..." },
  "entities": [
    {
      "entityKey": "net:123",
      "name": "...",
      "ckey": "...",
      "antag": "Traitor",
      "antagBadges": ["Traitor"],
      "job": "Assistant",
      "mindShield": false,
      "wanted": false,
      "carp": false,
      "isAdmin": false,
      "isGhost": false,
      "mobState": "Alive",
      "hpLeft": 100,
      "ssd": false,
      "map": "...",
      "x": 0,
      "y": 0,
      "extras": {}
    }
  ]
}
```

Unknown fields go under `extras`. PrivateApi / ESP++ currently maps the stable subset (`entityKey`, `name`, `antag`, `mindShield`, `wanted`, `carp`, `job`, `hpLeft`); wizard-scanner radar.json keeps the full document.

## Gaps vs “everything”

- No global antag truth without admin packets or server leak.
- PVS-bound: far players invisible until observed (or PVS scale exploit — fork/server dependent).
- Player connection IPs are **not** available from the game client; only from reverse-proxy Prometheus (Lust-style), which is optional and out of scope for universal hub scan.
- Evac shuttle / storyteller metrics: fork Prometheus only.

See also: `docs/vault/pentest/attack-surface.md` (info-leak surfaces D1–D6).
