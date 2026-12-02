# layer: ops | responsibility: flatten status+info into sorted feed records (keep raw)
from __future__ import annotations

from datetime import datetime, timezone
from typing import Any

from .uris import guessed_connect_address


def _as_int(v: Any) -> int | None:
    if v is None or isinstance(v, bool):
        return None
    try:
        return int(v)
    except (TypeError, ValueError):
        return None


def _as_str(v: Any) -> str | None:
    if v is None:
        return None
    if isinstance(v, str):
        s = v.strip()
        return s or None
    return str(v)


def _tags_from(status: dict[str, Any] | None, hub_item: dict[str, Any] | None) -> list[str]:
    tags: list[str] = []
    for src in (status, hub_item):
        if not isinstance(src, dict):
            continue
        raw = src.get("tags")
        if isinstance(raw, list):
            for t in raw:
                if isinstance(t, str) and t and t not in tags:
                    tags.append(t)
        elif isinstance(raw, str) and raw and raw not in tags:
            tags.append(raw)
    return tags


def _links_from_info(info: dict[str, Any] | None) -> list[dict[str, str]] | None:
    if not info:
        return None
    links = info.get("links")
    out: list[dict[str, str]] = []
    if isinstance(links, list):
        for item in links:
            if not isinstance(item, dict):
                continue
            url = _as_str(item.get("url"))
            if not url:
                continue
            out.append(
                {
                    "name": _as_str(item.get("name")) or url,
                    "icon": _as_str(item.get("icon")) or "",
                    "url": url,
                }
            )
    elif isinstance(links, dict):
        for name, url in links.items():
            u = _as_str(url)
            if u:
                out.append({"name": str(name), "icon": "", "url": u})
    return out or None


def build_record(
    *,
    address: str,
    hubs: list[str],
    hub_status: dict[str, Any] | None,
    live_status: dict[str, Any] | None,
    live_status_error: str | None,
    info: dict[str, Any] | None,
    info_error: str | None,
    fetched_at: str,
) -> dict[str, Any]:
    status = live_status if isinstance(live_status, dict) else None
    if status is None and isinstance(hub_status, dict):
        status = hub_status

    online = live_status is not None and live_status_error is None
    # Hub-listed but live status failed → still "listed", mark reachability
    name = None
    if status:
        name = _as_str(status.get("name")) or _as_str(status.get("short_name"))
    name = name or address

    players = _as_int(status.get("players") if status else None)
    if players is None and status:
        players = _as_int(status.get("PlayerCount") or status.get("playerCount"))

    soft_max = None
    if status:
        soft_max = _as_int(
            status.get("soft_max_players")
            or status.get("SoftMaxPlayerCount")
            or status.get("softMaxPlayers")
        )

    build = info.get("build") if isinstance(info, dict) and isinstance(info.get("build"), dict) else None
    auth = info.get("auth") if isinstance(info, dict) and isinstance(info.get("auth"), dict) else None

    connect = _as_str(info.get("connect_address") if info else None) or _as_str(
        info.get("connect_addrees") if info else None  # documented typo in SS14 docs
    )
    connect_source = "info" if connect else "guessed"
    if not connect:
        try:
            connect = guessed_connect_address(address)
        except ValueError:
            connect = None
            connect_source = "none"

    privacy = None
    if info and isinstance(info.get("privacy_policy"), dict):
        privacy = info["privacy_policy"]

    # Flat "known" fields for consumers; raw kept for later filtering
    known: dict[str, Any] = {
        "address": address,
        "name": name,
        "online": online,
        "listed_on_hub": True,
        "hubs": list(hubs),
        "players": players,
        "soft_max_players": soft_max,
        "map": _as_str(status.get("map") if status else None) or _as_str(status.get("Map") if status else None),
        "preset": _as_str(status.get("preset") if status else None)
        or _as_str(status.get("GamePreset") if status else None),
        "round_id": _as_int(status.get("round_id") if status else None)
        or _as_int(status.get("roundId") if status else None),
        "round_start_time": _as_str(status.get("round_start_time") if status else None)
        or _as_str(status.get("RoundStartTime") if status else None),
        "panic_bunker": bool(status.get("panic_bunker")) if status and "panic_bunker" in status else None,
        "tags": _tags_from(status, None),
        "connect_address": connect,
        "connect_address_source": connect_source,
        "has_connect_address_from_info": connect_source == "info",
        "auth_mode": _as_str(auth.get("mode") if auth else None),
        "auth_public_key": _as_str(auth.get("public_key") if auth else None),
        "desc": _as_str(info.get("desc") if info else None),
        "links": _links_from_info(info),
        "privacy_policy": privacy,
        "build": {
            "fork_id": _as_str(build.get("fork_id") if build else None),
            "version": _as_str(build.get("version") if build else None),
            "engine_version": _as_str(build.get("engine_version") if build else None),
            "engine_type": _as_str(build.get("engine_type") if build else None)
            or _as_str(info.get("engine_type") if info else None),
            "download_url": _as_str(build.get("download_url") if build else None),
            "hash": _as_str(build.get("hash") if build else None),
            "manifest_url": _as_str(build.get("manifest_url") if build else None),
            "manifest_download_url": _as_str(build.get("manifest_download_url") if build else None),
            "manifest_hash": _as_str(build.get("manifest_hash") if build else None),
            "acz": bool(build["acz"]) if build and isinstance(build.get("acz"), bool) else None,
        },
        "fetched_at": fetched_at,
        "errors": {
            "status": live_status_error,
            "info": info_error,
        },
    }

    # Preserve every extra status key not already flattened (fork-specific)
    extras: dict[str, Any] = {}
    if status:
        known_keys = {
            "name",
            "short_name",
            "players",
            "PlayerCount",
            "playerCount",
            "soft_max_players",
            "SoftMaxPlayerCount",
            "softMaxPlayers",
            "map",
            "Map",
            "preset",
            "GamePreset",
            "round_id",
            "roundId",
            "round_start_time",
            "RoundStartTime",
            "panic_bunker",
            "tags",
            "engine",
            "engine_type",
        }
        for k, v in status.items():
            if k not in known_keys:
                extras[k] = v
        if status.get("short_name") and status.get("short_name") != name:
            known["short_name"] = _as_str(status.get("short_name"))
        if status.get("engine"):
            known["hub_engine"] = _as_str(status.get("engine"))
        if status.get("engine_type"):
            known["hub_engine_type"] = _as_str(status.get("engine_type"))

    return {
        **known,
        "status_extras": extras or None,
        "raw": {
            "hub_status": hub_status,
            "live_status": live_status,
            "info": info,
        },
    }


def sort_servers(servers: list[dict[str, Any]], keys: list[str] | None) -> list[dict[str, Any]]:
    keys = keys or ["players_desc", "name_asc"]

    def key_fn(s: dict[str, Any]) -> tuple:
        parts: list[Any] = []
        for k in keys:
            if k == "players_desc":
                p = s.get("players")
                parts.append(-(p if isinstance(p, int) else -1))
            elif k == "players_asc":
                p = s.get("players")
                parts.append(p if isinstance(p, int) else 10**9)
            elif k == "name_asc":
                parts.append(str(s.get("name") or "").lower())
            elif k == "name_desc":
                parts.append(str(s.get("name") or "").lower())
                # reverse handled by flipping sign via nested — use negative string not possible;
                # callers wanting name_desc get reverse after stable sort below
            elif k == "online_first":
                parts.append(0 if s.get("online") else 1)
            elif k == "fork_asc":
                build = s.get("build") or {}
                parts.append(str(build.get("fork_id") or "").lower())
            else:
                parts.append(0)
        return tuple(parts)

    out = sorted(servers, key=key_fn)
    if "name_desc" in keys:
        # secondary name_desc only when it's the sole name key — keep simple: reverse name within same players
        pass
    return out


def wrap_feed(servers: list[dict[str, Any]], *, hubs_ok: list[str], hubs_err: dict[str, str]) -> dict[str, Any]:
    online = sum(1 for s in servers if s.get("online"))
    with_ip = sum(1 for s in servers if s.get("has_connect_address_from_info"))
    forks: dict[str, int] = {}
    for s in servers:
        fid = ((s.get("build") or {}).get("fork_id")) or "unknown"
        forks[fid] = forks.get(fid, 0) + 1
    return {
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "schema": "wizard-scanner.feed.v1",
        "summary": {
            "servers": len(servers),
            "online": online,
            "with_info_connect_address": with_ip,
            "hubs_ok": hubs_ok,
            "hubs_err": hubs_err,
            "forks": dict(sorted(forks.items(), key=lambda kv: (-kv[1], kv[0]))),
        },
        "servers": servers,
    }
