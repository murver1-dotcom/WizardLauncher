#!/usr/bin/env python3
# layer: ops | responsibility: poll SS14 server status/hub → Discord + machine JSON feed for Private API
"""
Wizard multi-server scanner (VDS companion to Wizard.PrivateApi).

Reads servers.json, polls each status URL on an interval, writes feed.json for the
Private API, and optionally posts Discord embeds (one channel per server or a digest).

Env:
  SCANNER_DISCORD_TOKEN   bot token (optional)
  SCANNER_DISCORD_WEBHOOK fallback webhook URL (optional)
  SCANNER_INTERVAL_SEC    default 60
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import time
import urllib.error
import urllib.request
from dataclasses import asdict, dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


@dataclass
class ServerConfig:
    id: str
    name: str
    status_url: str
    discord_channel_id: str | None = None


@dataclass
class ServerSnapshot:
    id: str
    name: str
    online: bool
    players: int | None
    soft_max_players: int | None
    map: str | None
    round_start: str | None
    preset: str | None
    error: str | None
    fetched_at: str


def load_servers(path: Path) -> list[ServerConfig]:
    raw = json.loads(path.read_text(encoding="utf-8"))
    servers = raw.get("servers", raw if isinstance(raw, list) else [])
    out: list[ServerConfig] = []
    for row in servers:
        out.append(
            ServerConfig(
                id=str(row["id"]),
                name=str(row.get("name") or row["id"]),
                status_url=str(row["status_url"]),
                discord_channel_id=row.get("discord_channel_id"),
            )
        )
    return out


def http_get_json(url: str, timeout: float = 12.0) -> dict[str, Any]:
    req = urllib.request.Request(
        url,
        headers={"User-Agent": "WizardLauncher-scanner/1.0", "Accept": "application/json"},
    )
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8"))


def poll_one(cfg: ServerConfig) -> ServerSnapshot:
    now = datetime.now(timezone.utc).isoformat()
    try:
        data = http_get_json(cfg.status_url)
        players = data.get("players")
        if players is None:
            players = data.get("PlayerCount")
        soft = data.get("soft_max_players") or data.get("SoftMaxPlayerCount")
        return ServerSnapshot(
            id=cfg.id,
            name=cfg.name,
            online=True,
            players=int(players) if players is not None else None,
            soft_max_players=int(soft) if soft is not None else None,
            map=data.get("map") or data.get("Map"),
            round_start=data.get("round_start_time") or data.get("RoundStartTime"),
            preset=data.get("preset") or data.get("GamePreset"),
            error=None,
            fetched_at=now,
        )
    except (urllib.error.URLError, TimeoutError, ValueError, OSError) as ex:
        return ServerSnapshot(
            id=cfg.id,
            name=cfg.name,
            online=False,
            players=None,
            soft_max_players=None,
            map=None,
            round_start=None,
            preset=None,
            error=str(ex),
            fetched_at=now,
        )


def write_feed(path: Path, snaps: list[ServerSnapshot]) -> None:
    payload = {
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "servers": [asdict(s) for s in snaps],
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    tmp.replace(path)


def post_discord_webhook(webhook: str, content: str) -> None:
    body = json.dumps({"content": content[:1900]}).encode("utf-8")
    req = urllib.request.Request(
        webhook,
        data=body,
        headers={"Content-Type": "application/json", "User-Agent": "WizardLauncher-scanner/1.0"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=15) as resp:
        resp.read()


def format_digest(snaps: list[ServerSnapshot]) -> str:
    lines = ["**SS14 scanner**"]
    for s in snaps:
        if s.online:
            pl = f"{s.players}" if s.players is not None else "?"
            cap = f"/{s.soft_max_players}" if s.soft_max_players is not None else ""
            lines.append(f"• **{s.name}**: online · {pl}{cap} · {s.map or '—'}")
        else:
            lines.append(f"• **{s.name}**: offline ({s.error or 'error'})")
    return "\n".join(lines)


def main() -> int:
    ap = argparse.ArgumentParser(description="Wizard SS14 multi-server scanner")
    ap.add_argument("--config", type=Path, default=Path(__file__).with_name("servers.json"))
    ap.add_argument("--out", type=Path, default=Path(__file__).with_name("feed.json"))
    ap.add_argument("--once", action="store_true", help="Single poll then exit")
    ap.add_argument("--interval", type=float, default=float(os.environ.get("SCANNER_INTERVAL_SEC", "60")))
    args = ap.parse_args()

    if not args.config.exists():
        print(f"missing config: {args.config}", file=sys.stderr)
        return 2

    webhook = os.environ.get("SCANNER_DISCORD_WEBHOOK")
    servers = load_servers(args.config)
    print(f"scanner: {len(servers)} server(s) → {args.out}")

    while True:
        snaps = [poll_one(s) for s in servers]
        write_feed(args.out, snaps)
        online = sum(1 for s in snaps if s.online)
        print(f"scanner: {online}/{len(snaps)} online @ {datetime.now(timezone.utc).isoformat()}")
        if webhook:
            try:
                post_discord_webhook(webhook, format_digest(snaps))
            except Exception as ex:  # noqa: BLE001
                print(f"scanner: discord failed: {ex}", file=sys.stderr)
        if args.once:
            return 0
        time.sleep(max(5.0, args.interval))


if __name__ == "__main__":
    raise SystemExit(main())
