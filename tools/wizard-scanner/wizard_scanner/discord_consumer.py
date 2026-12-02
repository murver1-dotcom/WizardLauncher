# layer: ops | responsibility: optional Discord webhook digest from feed summary
from __future__ import annotations

from typing import Any

from .http_util import post_json


def format_digest(feed: dict[str, Any], *, max_lines: int = 40) -> str:
    summary = feed.get("summary") or {}
    lines = [
        "**Wizard scanner**",
        f"servers: {summary.get('servers', '?')} · online: {summary.get('online', '?')} · "
        f"info IP: {summary.get('with_info_connect_address', '?')}",
    ]
    hubs_err = summary.get("hubs_err") or {}
    if hubs_err:
        lines.append("hub errors: " + ", ".join(f"{k}" for k in list(hubs_err)[:5]))

    servers = list(feed.get("servers") or [])
    shown = 0
    for s in servers:
        if shown >= max_lines:
            lines.append(f"… +{len(servers) - shown} more")
            break
        if not s.get("online"):
            continue
        pl = s.get("players")
        cap = s.get("soft_max_players")
        pl_s = f"{pl}" if pl is not None else "?"
        cap_s = f"/{cap}" if cap is not None else ""
        fork = ((s.get("build") or {}).get("fork_id")) or "—"
        ip = "IP✓" if s.get("has_connect_address_from_info") else "IP?"
        lines.append(f"• **{s.get('name')}**: {pl_s}{cap_s} · {fork} · {ip}")
        shown += 1
    return "\n".join(lines)


def maybe_post_webhook(webhook: str, feed: dict[str, Any], *, max_lines: int = 40) -> str | None:
    if not webhook:
        return None
    content = format_digest(feed, max_lines=max_lines)
    try:
        post_json(webhook, {"content": content[:1900]})
        return None
    except Exception as ex:  # noqa: BLE001
        return str(ex)
