# layer: ops | responsibility: JSON HTTP GET/POST with timeouts (stdlib)
from __future__ import annotations

import json
import urllib.error
import urllib.request
from typing import Any

UA = "WizardLauncher-wizard-scanner/1.0"


def get_json(url: str, timeout: float = 12.0, headers: dict[str, str] | None = None) -> Any:
    hdrs = {"User-Agent": UA, "Accept": "application/json"}
    if headers:
        hdrs.update(headers)
    req = urllib.request.Request(url, headers=hdrs)
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read().decode("utf-8", errors="replace")
        if not raw.strip():
            return None
        return json.loads(raw)


def get_json_safe(
    url: str, timeout: float = 12.0, headers: dict[str, str] | None = None
) -> tuple[Any | None, str | None]:
    try:
        return get_json(url, timeout=timeout, headers=headers), None
    except urllib.error.HTTPError as ex:
        body = ""
        try:
            body = ex.read().decode("utf-8", errors="replace")[:200]
        except Exception:  # noqa: BLE001
            pass
        return None, f"HTTP {ex.code} {body}".strip()
    except (urllib.error.URLError, TimeoutError, ValueError, OSError, json.JSONDecodeError) as ex:
        return None, str(ex)


def post_json(
    url: str,
    payload: dict[str, Any],
    timeout: float = 15.0,
    headers: dict[str, str] | None = None,
) -> tuple[int, Any]:
    hdrs = {"User-Agent": UA, "Content-Type": "application/json", "Accept": "application/json"}
    if headers:
        hdrs.update(headers)
    body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    req = urllib.request.Request(url, data=body, headers=hdrs, method="POST")
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read().decode("utf-8", errors="replace")
        data: Any = None
        if raw.strip():
            try:
                data = json.loads(raw)
            except json.JSONDecodeError:
                data = raw
        return resp.status, data
