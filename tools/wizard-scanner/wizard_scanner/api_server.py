# layer: ops | responsibility: closed HTTP API for feed + radar (token-gated writes/reads)
from __future__ import annotations

import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlparse

from .feed_store import RadarStore, read_json


def _json_bytes(obj: Any, status: int = 200) -> tuple[int, bytes, str]:
    return status, json.dumps(obj, ensure_ascii=False).encode("utf-8"), "application/json; charset=utf-8"


class ScannerApiState:
    def __init__(self, *, feed_path: Path, radar: RadarStore, token: str) -> None:
        self.feed_path = feed_path
        self.radar = radar
        self.token = (token or "").strip()
        self.lock = threading.Lock()


def make_handler(state: ScannerApiState) -> type[BaseHTTPRequestHandler]:
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt: str, *args: Any) -> None:  # quieter
            pass

        def _auth_ok(self) -> bool:
            if not state.token:
                return True
            auth = self.headers.get("Authorization") or ""
            if auth.lower().startswith("bearer "):
                return auth[7:].strip() == state.token
            return (self.headers.get("X-Wizard-Scanner") or "").strip() == state.token

        def _send(self, status: int, body: bytes, ctype: str) -> None:
            self.send_response(status)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def _read_json(self) -> Any:
            length = int(self.headers.get("Content-Length") or "0")
            raw = self.rfile.read(length) if length > 0 else b"{}"
            return json.loads(raw.decode("utf-8"))

        def do_GET(self) -> None:  # noqa: N802
            u = urlparse(self.path)
            path = u.path.rstrip("/") or "/"
            qs = parse_qs(u.query)

            if path == "/health":
                st, body, ct = _json_bytes({"ok": True})
                return self._send(st, body, ct)

            if path in ("/servers", "/v1/servers"):
                # Public-ish for local closed API; still require token if configured
                if not self._auth_ok():
                    st, body, ct = _json_bytes({"error": "unauthorized"}, 401)
                    return self._send(st, body, ct)
                feed = read_json(state.feed_path, {"generated_at": None, "servers": []})
                # Optional filters
                q = (qs.get("q") or [None])[0]
                hub = (qs.get("hub") or [None])[0]
                online_only = (qs.get("online") or ["0"])[0] in ("1", "true", "yes")
                fork = (qs.get("fork") or [None])[0]
                servers = list(feed.get("servers") or [])
                if online_only:
                    servers = [s for s in servers if s.get("online")]
                if hub:
                    servers = [s for s in servers if hub in (s.get("hubs") or [])]
                if fork:
                    servers = [
                        s
                        for s in servers
                        if ((s.get("build") or {}).get("fork_id") or "").lower() == fork.lower()
                    ]
                if q:
                    ql = q.lower()
                    servers = [
                        s
                        for s in servers
                        if ql in str(s.get("name") or "").lower()
                        or ql in str(s.get("address") or "").lower()
                        or ql in str((s.get("build") or {}).get("fork_id") or "").lower()
                    ]
                out = {**feed, "servers": servers, "filtered_count": len(servers)}
                st, body, ct = _json_bytes(out)
                return self._send(st, body, ct)

            if path in ("/radar", "/esp-plus/feed", "/v1/radar"):
                if not self._auth_ok():
                    st, body, ct = _json_bytes({"error": "unauthorized"}, 401)
                    return self._send(st, body, ct)
                st, body, ct = _json_bytes(state.radar.snapshot())
                return self._send(st, body, ct)

            st, body, ct = _json_bytes({"error": "not_found"}, 404)
            self._send(st, body, ct)

        def do_POST(self) -> None:  # noqa: N802
            u = urlparse(self.path)
            path = u.path.rstrip("/") or "/"
            if not self._auth_ok():
                st, body, ct = _json_bytes({"error": "unauthorized"}, 401)
                return self._send(st, body, ct)

            if path in ("/radar/ingest", "/esp-plus/ingest", "/v1/radar/ingest"):
                try:
                    payload = self._read_json()
                except (json.JSONDecodeError, UnicodeDecodeError):
                    st, body, ct = _json_bytes({"error": "invalid_json"}, 400)
                    return self._send(st, body, ct)
                entities = payload.get("entities") if isinstance(payload, dict) else None
                if not isinstance(entities, list):
                    st, body, ct = _json_bytes({"error": "entities_required"}, 400)
                    return self._send(st, body, ct)
                server_address = None
                if isinstance(payload, dict):
                    server_address = payload.get("serverAddress") or payload.get("server_address")
                n = state.radar.upsert(entities, server_address=server_address if isinstance(server_address, str) else None)
                st, body, ct = _json_bytes({"ok": True, "upserted": n})
                return self._send(st, body, ct)

            st, body, ct = _json_bytes({"error": "not_found"}, 404)
            self._send(st, body, ct)

    return Handler


def start_api(
    *,
    bind: str,
    port: int,
    feed_path: Path,
    radar: RadarStore,
    token: str,
) -> tuple[ThreadingHTTPServer, threading.Thread]:
    state = ScannerApiState(feed_path=feed_path, radar=radar, token=token)
    httpd = ThreadingHTTPServer((bind, port), make_handler(state))
    t = threading.Thread(target=httpd.serve_forever, name="wizard-scanner-api", daemon=True)
    t.start()
    return httpd, t
