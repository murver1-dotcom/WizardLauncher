# layer: ops | responsibility: CLI entry — poll loop + optional closed API + Discord digest
from __future__ import annotations

import argparse
import json
import os
import sys
import time
from pathlib import Path

from . import __version__
from .api_server import start_api
from .discord_consumer import maybe_post_webhook
from .feed_store import RadarStore, atomic_write_json
from .poller import run_cycle

ROOT = Path(__file__).resolve().parent.parent


def load_config(path: Path) -> dict:
    cfg = json.loads(path.read_text(encoding="utf-8"))
    # Env overrides
    tok = os.environ.get("WIZARD_SCANNER_API_TOKEN")
    if tok:
        cfg.setdefault("api", {})["token"] = tok
    webhook = os.environ.get("WIZARD_SCANNER_DISCORD_WEBHOOK") or os.environ.get("SCANNER_DISCORD_WEBHOOK")
    if webhook:
        cfg.setdefault("discord", {})["webhook_url"] = webhook
    interval = os.environ.get("WIZARD_SCANNER_INTERVAL_SEC") or os.environ.get("SCANNER_INTERVAL_SEC")
    if interval:
        cfg["interval_sec"] = float(interval)
    return cfg


def resolve_path(cfg: dict, key: str, default: str) -> Path:
    paths = cfg.get("paths") or {}
    rel = paths.get(key) or default
    p = Path(rel)
    if not p.is_absolute():
        p = ROOT / p
    return p


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=f"Wizard universal SS14 scanner v{__version__}")
    ap.add_argument("--config", type=Path, default=ROOT / "config.json")
    ap.add_argument("--once", action="store_true", help="Single poll cycle then exit")
    ap.add_argument("--no-api", action="store_true", help="Do not start closed HTTP API")
    ap.add_argument("--interval", type=float, default=None)
    args = ap.parse_args(argv)

    if not args.config.exists():
        print(f"missing config: {args.config}", file=sys.stderr)
        return 2

    cfg = load_config(args.config)
    feed_path = resolve_path(cfg, "feed", "data/feed.json")
    radar_path = resolve_path(cfg, "radar", "data/radar.json")
    interval = float(args.interval if args.interval is not None else cfg.get("interval_sec") or 60)

    radar = RadarStore(radar_path)
    httpd = None
    api_cfg = cfg.get("api") or {}
    if not args.no_api and api_cfg.get("enabled", True):
        bind = str(api_cfg.get("bind") or "127.0.0.1")
        port = int(api_cfg.get("port") or 8790)
        token = str(api_cfg.get("token") or "")
        httpd, _ = start_api(bind=bind, port=port, feed_path=feed_path, radar=radar, token=token)
        print(f"api: http://{bind}:{port}  (token={'set' if token else 'open'})")

    print(f"scanner: hubs={len(cfg.get('hubs') or [])} → {feed_path}")
    cycle = 0
    discord = cfg.get("discord") or {}
    digest_every = max(1, int(discord.get("digest_every_cycles") or 1))
    max_lines = int(discord.get("max_lines") or 40)

    while True:
        cycle += 1
        t0 = time.time()
        try:
            feed = run_cycle(cfg)
            atomic_write_json(feed_path, feed)
            summary = feed.get("summary") or {}
            print(
                f"scanner: cycle={cycle} servers={summary.get('servers')} "
                f"online={summary.get('online')} info_ip={summary.get('with_info_connect_address')} "
                f"in {time.time() - t0:.1f}s"
            )
            if discord.get("webhook_url") and cycle % digest_every == 0:
                err = maybe_post_webhook(
                    str(discord["webhook_url"]), feed, max_lines=max_lines
                )
                if err:
                    print(f"scanner: discord failed: {err}", file=sys.stderr)
        except Exception as ex:  # noqa: BLE001
            print(f"scanner: cycle error: {ex}", file=sys.stderr)

        if args.once:
            if httpd is not None:
                httpd.shutdown()
            return 0
        time.sleep(max(5.0, interval))


if __name__ == "__main__":
    raise SystemExit(main())
