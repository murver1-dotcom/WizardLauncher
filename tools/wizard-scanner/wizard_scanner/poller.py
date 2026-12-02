# layer: ops | responsibility: concurrent hub discovery + live /status + /info polling
from __future__ import annotations

import concurrent.futures
from datetime import datetime, timezone
from typing import Any

from .hubs import fetch_hub, merge_by_address
from .http_util import get_json_safe
from .normalize import build_record, sort_servers, wrap_feed
from .uris import info_url, status_url


def _now() -> str:
    return datetime.now(timezone.utc).isoformat()


def poll_server(
    *,
    address: str,
    hubs: list[str],
    hub_status: dict[str, Any] | None,
    fetch_status_live: bool,
    fetch_info: bool,
    timeout: float,
) -> dict[str, Any]:
    live_status = None
    live_err = None
    info = None
    info_err = None

    if fetch_status_live:
        try:
            live_status, live_err = get_json_safe(status_url(address), timeout=timeout)
            if live_status is not None and not isinstance(live_status, dict):
                live_err = "status not object"
                live_status = None
        except ValueError as ex:
            live_err = str(ex)

    if fetch_info:
        try:
            info, info_err = get_json_safe(info_url(address), timeout=timeout)
            if info is not None and not isinstance(info, dict):
                info_err = "info not object"
                info = None
        except ValueError as ex:
            info_err = str(ex)

    return build_record(
        address=address,
        hubs=hubs,
        hub_status=hub_status if isinstance(hub_status, dict) else None,
        live_status=live_status if isinstance(live_status, dict) else None,
        live_status_error=live_err,
        info=info if isinstance(info, dict) else None,
        info_error=info_err,
        fetched_at=_now(),
    )


def run_cycle(cfg: dict[str, Any]) -> dict[str, Any]:
    hubs = cfg.get("hubs") or []
    hub_timeout = float(cfg.get("hub_timeout_sec") or 25)
    server_timeout = float(cfg.get("server_timeout_sec") or 12)
    concurrency = max(1, int(cfg.get("concurrency") or 32))
    fetch_info = bool(cfg.get("fetch_info", True))
    fetch_status_live = bool(cfg.get("fetch_status_live", True))
    sort_keys = (cfg.get("sort") or {}).get("by") or ["players_desc", "name_asc"]

    all_entries: list[dict[str, Any]] = []
    hubs_ok: list[str] = []
    hubs_err: dict[str, str] = {}

    for hub in hubs:
        entries, err = fetch_hub(hub, timeout=hub_timeout)
        hub_id = str(hub.get("id") or hub.get("name") or hub.get("url"))
        if err:
            hubs_err[hub_id] = err
        else:
            hubs_ok.append(hub_id)
            all_entries.extend(entries)

    # Manual extras: { "address": "ss14://...", "id": "optional" }
    for extra in cfg.get("extra_servers") or []:
        if not isinstance(extra, dict):
            continue
        addr = extra.get("address")
        if not isinstance(addr, str) or not addr.strip():
            continue
        all_entries.append(
            {
                "address": addr.strip(),
                "hub_id": str(extra.get("id") or "extra"),
                "hub_status": None,
                "hub_raw": None,
            }
        )

    merged = merge_by_address(all_entries)

    records: list[dict[str, Any]] = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=concurrency) as pool:
        futs = [
            pool.submit(
                poll_server,
                address=row["address"],
                hubs=row["hubs"],
                hub_status=row.get("hub_status"),
                fetch_status_live=fetch_status_live,
                fetch_info=fetch_info,
                timeout=server_timeout,
            )
            for row in merged.values()
        ]
        for fut in concurrent.futures.as_completed(futs):
            try:
                records.append(fut.result())
            except Exception as ex:  # noqa: BLE001
                records.append(
                    {
                        "address": "unknown",
                        "name": "unknown",
                        "online": False,
                        "hubs": [],
                        "players": None,
                        "errors": {"status": str(ex), "info": None},
                        "fetched_at": _now(),
                        "raw": {},
                    }
                )

    records = sort_servers(records, sort_keys)
    return wrap_feed(records, hubs_ok=hubs_ok, hubs_err=hubs_err)
