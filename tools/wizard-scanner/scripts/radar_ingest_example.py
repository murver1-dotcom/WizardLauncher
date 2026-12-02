#!/usr/bin/env python3
# layer: ops | responsibility: example radar POST payload (ghost/crew bot → closed API)
"""
Example for an in-game radar bot (ghost or crew + cheat) posting entity snapshots.

  set WIZARD_SCANNER_API_TOKEN=dev-scanner-token
  python scripts/radar_ingest_example.py --api http://127.0.0.1:8790
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.request

UA = "WizardLauncher-radar-example/1.0"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--api", default="http://127.0.0.1:8790")
    ap.add_argument("--token", default=os.environ.get("WIZARD_SCANNER_API_TOKEN", "dev-scanner-token"))
    ap.add_argument("--server", default="ss14://example.local:1212")
    args = ap.parse_args()

    payload = {
        "serverAddress": args.server,
        "viewer": {"mode": "ghost", "ckey": "radar_bot"},
        "entities": [
            {
                "entityKey": "net:12345",
                "name": "John Doe",
                "ckey": "player1",
                "antag": "Traitor",
                "antagBadges": ["Traitor"],
                "job": "Assistant",
                "mindShield": False,
                "wanted": False,
                "carp": False,
                "isAdmin": False,
                "isGhost": False,
                "mobState": "Alive",
                "hpLeft": 100.0,
                "ssd": False,
                "map": "Station",
                "x": 12.5,
                "y": 40.0,
                "extras": {"roleProto": "Traitor"},
            }
        ],
    }
    body = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        args.api.rstrip("/") + "/radar/ingest",
        data=body,
        headers={
            "User-Agent": UA,
            "Content-Type": "application/json",
            "Authorization": "Bearer " + args.token,
        },
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=15) as resp:
        print(resp.read().decode("utf-8"))
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as ex:  # noqa: BLE001
        print(ex, file=sys.stderr)
        raise SystemExit(1)
