<!-- layer: doc | responsibility: PrivateApi HTTP surface — endpoints and auth -->
# Wizard.PrivateApi

Separate VDS HTTPS service next to the universal scanner. **Scanner code is not in the launcher** — this host only serves the feed file and radar/ESP++ sessions.

## Endpoints

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/health` | — | `{ ok: true }` |
| POST | `/session/claim` | — | `{ key, hwid }` → `{ token }` (binds HWID, kicks prior session) |
| POST | `/session/heartbeat` | — | `{ token }` keep-alive |
| GET | `/servers` | — | `tools/wizard-scanner` `feed.json` |
| GET | `/esp-plus/feed` / `/radar` | Bearer / `X-Wizard-Session` | radar entities |
| POST | `/esp-plus/ingest` / `/radar/ingest` | Bearer | ghost/crew upsert |

## Run

```bash
set WIZARD_LICENSE_KEYS=demo-key-1,demo-key-2
dotnet run --project src/Wizard.PrivateApi
```

Point `ScannerFeedPath` at `tools/wizard-scanner/data/feed.json` (default in `appsettings.json`).

Run the scanner on the same VPS:

```bash
cd tools/wizard-scanner
python run.py
```

See `tools/wizard-scanner/README.md` and `tools/wizard-scanner/docs/RADAR.md`.
