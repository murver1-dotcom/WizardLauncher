# layer: ops | responsibility: ss14:// / ss14s:// → HTTP status/info base URLs
from __future__ import annotations

from urllib.parse import urlparse, urlunparse


def parse_ss14(address: str) -> tuple[str, str, int | None, str]:
    """Return (scheme, host, port|None, path) for ss14/ss14s address."""
    text = (address or "").strip()
    if "://" not in text:
        text = "ss14://" + text
    u = urlparse(text)
    if u.scheme not in ("ss14", "ss14s") or not u.hostname:
        raise ValueError(f"bad ss14 address: {address!r}")
    port = u.port
    path = u.path or "/"
    if not path.endswith("/"):
        path += "/"
    return u.scheme, u.hostname, port, path


def api_base(address: str) -> str:
    """HTTP(S) base for status/info (mirrors Wizard.Launcher Ss14Uris.ApiBase)."""
    scheme, host, port, path = parse_ss14(address)
    http_scheme = "https" if scheme == "ss14s" else "http"
    if port is None and scheme == "ss14":
        port = 1212
    netloc = host if port is None else f"{host}:{port}"
    return urlunparse((http_scheme, netloc, path, "", "", ""))


def status_url(address: str) -> str:
    return api_base(address) + "status"


def info_url(address: str) -> str:
    return api_base(address) + "info"


def guessed_connect_address(address: str) -> str:
    """udp://host:port when /info omits connect_address."""
    scheme, host, port, _ = parse_ss14(address)
    if port is None and scheme == "ss14":
        port = 1212
    if port is None:
        port = 443 if scheme == "ss14s" else 1212
    return f"udp://{host}:{port}"
