# Wizard universal VPS scanner

Standalone folder you copy/run on a VPS. **Not embedded in the launcher.**

Pulls **all public hub + `/status` + `/info` fields** from configured hubs (any fork/build), sorts them, writes `data/feed.json`, and exposes a **closed HTTP API**. Optional Discord webhook digest. Separate **radar** ingest for an in-game ghost/crew bot.

## Layout

```
tools/wizard-scanner/
  run.py                 # entry
  config.json            # local (token); start from config.example.json
  config.example.json
  data/feed.json         # machine feed (PrivateApi GET /servers)
  data/radar.json        # radar entities
  wizard_scanner/        # package (stdlib only)
  scripts/radar_ingest_example.py
  docs/RADAR.md          # ghost/crew capability matrix
```

## Run (VPS)

```bash
cd tools/wizard-scanner
cp config.example.json config.json   # set api.token
python run.py                        # loop + API on 127.0.0.1:8790
python run.py --once                 # one cycle
python run.py --no-api               # feed only
```

Env overrides:

- `WIZARD_SCANNER_API_TOKEN`
- `WIZARD_SCANNER_DISCORD_WEBHOOK` / `SCANNER_DISCORD_WEBHOOK`
- `WIZARD_SCANNER_INTERVAL_SEC` / `SCANNER_INTERVAL_SEC`

## Closed API

Bind defaults to loopback. Put nginx/Caddy + TLS + firewall in front for remote test.

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/health` | — | liveness |
| GET | `/servers` | Bearer / `X-Wizard-Scanner` | full feed (+ `?q=&hub=&fork=&online=1`) |
| GET | `/radar` | same | radar snapshot |
| POST | `/radar/ingest` | same | ghost/crew upsert `{ entities, serverAddress }` |

Aliases: `/esp-plus/feed`, `/esp-plus/ingest` (compat with PrivateApi / ESP++ client).

## What is collected (universal)

From each hub `GET {hub}/api/servers`, then per server:

- Live `GET …/status` — name, players, soft_max, tags, plus **all fork extras** under `status_extras` / `raw.live_status`
- Live `GET …/info` — `connect_address` (or guessed), auth, build (fork_id, engine, hashes, manifests), desc, links, privacy_policy; full JSON under `raw.info`

Sort default: players desc, name asc. Summary counts online + how many published real `connect_address`.

## PrivateApi bridge

Point `Wizard.PrivateApi` `ScannerFeedPath` at `tools/wizard-scanner/data/feed.json`. Launcher still uses public hubs for the browser; this feed is for closed test / Discord / future consumers — **scanner code stays out of the launcher**.

## Discord

Set `discord.webhook_url` or env webhook. Each cycle (or `digest_every_cycles`) posts a short online digest.

## Radar

See [docs/RADAR.md](docs/RADAR.md). Example:

```bash
python scripts/radar_ingest_example.py --api http://127.0.0.1:8790
```

## Legacy

`tools/scanner/ss14_scanner.py` is the older manual `servers.json` poller. Prefer this package for hub-wide scans.
