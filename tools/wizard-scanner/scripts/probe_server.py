#!/usr/bin/env python3
"""Probe one SS14 address for scanner-visible HTTP surfaces."""
from __future__ import annotations

import json
import sys
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from wizard_scanner.uris import api_base, info_url, status_url  # noqa: E402


def fetch(url: str, timeout: float = 12.0):
    req = urllib.request.Request(
        url,
        headers={"User-Agent": "WizardLauncher-wizard-scanner/1.0", "Accept": "*/*"},
    )
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read()
        ct = resp.headers.get("Content-Type") or ""
        return resp.status, ct, raw


def main() -> int:
    addr = sys.argv[1] if len(sys.argv) > 1 else "ss14://ss14.ministation.ru:1214"
    base = api_base(addr)
    print("address", addr)
    print("base", base)

    report = {
        "address": addr,
        "api_base": base,
        "endpoints": {},
        "status": None,
        "info": None,
        "status_keys": [],
        "info_keys": [],
        "status_extras": {},
        "has_connect_address": False,
    }

    for path in (
        "/",
        "status",
        "info",
        "admin/info",
        "metrics",
        "prometheus",
        "api",
        "hub",
    ):
        url = base + path
        try:
            st, ct, raw = fetch(url)
            head = raw[:120]
            report["endpoints"][path or "/"] = {
                "http": st,
                "content_type": ct,
                "bytes": len(raw),
                "head": head.decode("utf-8", "replace"),
            }
            print(f"{st} /{path} ct={ct} bytes={len(raw)}")
        except urllib.error.HTTPError as e:
            report["endpoints"][path or "/"] = {"http": e.code}
            print(f"{e.code} /{path}")
        except Exception as ex:  # noqa: BLE001
            report["endpoints"][path or "/"] = {"error": f"{type(ex).__name__}: {ex}"}
            print(f"ERR /{path} {type(ex).__name__}: {ex}")

    for label, url in (("status", status_url(addr)), ("info", info_url(addr))):
        try:
            st, ct, raw = fetch(url)
            data = json.loads(raw.decode("utf-8"))
            report[label] = data
            report[f"{label}_keys"] = sorted(data.keys()) if isinstance(data, dict) else []
            print(f"==== {label.upper()} ====")
            print(json.dumps(data, ensure_ascii=False, indent=2)[:6000])
        except Exception as ex:  # noqa: BLE001
            print(f"==== {label.upper()} FAIL {ex}")

    status = report.get("status") or {}
    known = {
        "name",
        "short_name",
        "players",
        "soft_max_players",
        "tags",
        "map",
        "preset",
        "round_id",
        "round_start_time",
        "panic_bunker",
        "engine",
        "engine_type",
    }
    if isinstance(status, dict):
        report["status_extras"] = {k: status[k] for k in status if k not in known}

    info = report.get("info") or {}
    if isinstance(info, dict):
        ca = info.get("connect_address") or info.get("connect_addrees")
        report["has_connect_address"] = bool(ca)
        build = info.get("build") if isinstance(info.get("build"), dict) else {}
        report["fork_id"] = build.get("fork_id")
        report["engine_version"] = build.get("engine_version")
        report["version"] = build.get("version")

    out = ROOT / "data" / "fork-profiles" / "ministation.json"
    if "ministation" not in addr and isinstance(report.get("fork_id"), str):
        out = ROOT / "data" / "fork-profiles" / f"{report['fork_id']}.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print("wrote", out)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
