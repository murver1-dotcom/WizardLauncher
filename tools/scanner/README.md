# Legacy SS14 scanner (manual server list)

Prefer **`tools/wizard-scanner`** — universal hub discovery + `/status` + `/info`, closed API, radar ingest.

This folder keeps a minimal poller for a fixed `servers.json` list (compat).

```bash
python ss14_scanner.py --once
```

Private API now defaults to `tools/wizard-scanner/data/feed.json`.
