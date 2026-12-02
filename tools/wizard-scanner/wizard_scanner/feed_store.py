# layer: ops | responsibility: atomic JSON feed/radar writes + in-memory radar upsert
from __future__ import annotations

import json
import threading
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


def atomic_write_json(path: Path, payload: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    tmp.replace(path)


def read_json(path: Path, default: Any) -> Any:
    if not path.exists():
        return default
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return default


class RadarStore:
    """In-memory radar entities keyed by entityKey; also persisted to radar.json."""

    def __init__(self, path: Path) -> None:
        self.path = path
        self._lock = threading.Lock()
        self._by_key: dict[str, dict[str, Any]] = {}
        existing = read_json(path, {"entities": []})
        for ent in existing.get("entities") or []:
            if isinstance(ent, dict) and ent.get("entityKey"):
                self._by_key[str(ent["entityKey"])] = ent

    def upsert(self, entities: list[dict[str, Any]], *, server_address: str | None = None) -> int:
        now = datetime.now(timezone.utc).isoformat()
        n = 0
        with self._lock:
            for raw in entities:
                if not isinstance(raw, dict):
                    continue
                key = raw.get("entityKey") or raw.get("entity_key")
                if not key:
                    continue
                key = str(key)
                row = dict(raw)
                row["entityKey"] = key
                row["updatedAt"] = now
                if server_address:
                    row.setdefault("serverAddress", server_address)
                self._by_key[key] = row
                n += 1
            snap = self._snapshot_unlocked()
            atomic_write_json(self.path, snap)
        return n

    def snapshot(self) -> dict[str, Any]:
        with self._lock:
            return self._snapshot_unlocked()

    def _snapshot_unlocked(self) -> dict[str, Any]:
        ents = sorted(self._by_key.values(), key=lambda e: str(e.get("entityKey") or "").lower())
        return {
            "generated_at": datetime.now(timezone.utc).isoformat(),
            "schema": "wizard-scanner.radar.v1",
            "count": len(ents),
            "entities": ents,
        }
