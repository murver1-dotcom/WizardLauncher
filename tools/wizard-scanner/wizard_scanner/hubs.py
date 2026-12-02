# layer: ops | responsibility: fetch and merge SS14 hub api/servers lists
from __future__ import annotations

from typing import Any
from urllib.parse import urljoin

from .http_util import get_json_safe


def ensure_slash(url: str) -> str:
    u = (url or "").strip()
    return u if u.endswith("/") else u + "/"


def hub_servers_url(hub_url: str) -> str:
    return urljoin(ensure_slash(hub_url), "api/servers")


def parse_hub_entries(raw: Any, hub_id: str) -> list[dict[str, Any]]:
    """Normalize hub JSON array into [{address, hub_status, hub_id}, ...]."""
    if not isinstance(raw, list):
        return []
    out: list[dict[str, Any]] = []
    for item in raw:
        if not isinstance(item, dict):
            continue
        address = item.get("address")
        if not isinstance(address, str) or not address.strip():
            continue
        status = item.get("statusData")
        if isinstance(status, str):
            try:
                import json

                status = json.loads(status)
            except (json.JSONDecodeError, TypeError):
                status = None
        if not isinstance(status, dict):
            status = None
        out.append(
            {
                "address": address.strip(),
                "hub_id": hub_id,
                "hub_status": status,
                "hub_raw": {k: v for k, v in item.items() if k != "statusData"},
            }
        )
    return out


def fetch_hub(hub: dict[str, Any], timeout: float) -> tuple[list[dict[str, Any]], str | None]:
    hub_id = str(hub.get("id") or hub.get("name") or hub.get("url") or "hub")
    url = hub_servers_url(str(hub["url"]))
    data, err = get_json_safe(url, timeout=timeout)
    if err:
        return [], f"{hub_id}: {err}"
    return parse_hub_entries(data, hub_id), None


def merge_by_address(entries: list[dict[str, Any]]) -> dict[str, dict[str, Any]]:
    """Dedupe by address; collect hub ids; keep richest hub_status."""
    merged: dict[str, dict[str, Any]] = {}
    for e in entries:
        addr = e["address"]
        cur = merged.get(addr)
        if cur is None:
            merged[addr] = {
                "address": addr,
                "hubs": [e["hub_id"]],
                "hub_status": e.get("hub_status"),
                "hub_raw": e.get("hub_raw"),
            }
            continue
        if e["hub_id"] not in cur["hubs"]:
            cur["hubs"].append(e["hub_id"])
        # Prefer hub_status with more keys / higher player count
        hs = e.get("hub_status")
        if isinstance(hs, dict):
            old = cur.get("hub_status")
            if not isinstance(old, dict) or len(hs) >= len(old):
                cur["hub_status"] = hs
    return merged
