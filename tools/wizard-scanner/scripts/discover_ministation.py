#!/usr/bin/env python3
"""Discovery probe for MiniStation — print raw findings (source / method / data)."""
from __future__ import annotations

import json
import socket
import ssl
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timezone

UA = {"User-Agent": "WizardDiscovery/1.0", "Accept": "*/*"}


def fetch(url: str, timeout: float = 15.0, method: str = "GET", data: bytes | None = None, headers: dict | None = None):
    h = dict(UA)
    if headers:
        h.update(headers)
    req = urllib.request.Request(url, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            body = r.read()
            return {
                "ok": True,
                "status": r.status,
                "headers": {k: v for k, v in r.headers.items()},
                "body": body,
            }
    except urllib.error.HTTPError as e:
        body = e.read()
        return {
            "ok": False,
            "status": e.code,
            "headers": {k: v for k, v in e.headers.items()},
            "body": body,
        }
    except Exception as ex:
        return {"ok": False, "error": f"{type(ex).__name__}: {ex}"}


def report(source: str, method: str, raw, note: str):
    print("\n" + "=" * 72)
    print("SOURCE:", source)
    print("METHOD:", method)
    print("NOTE:", note)
    print("RAW:")
    if isinstance(raw, (dict, list)):
        print(json.dumps(raw, ensure_ascii=False, indent=2)[:12000])
    elif isinstance(raw, bytes):
        try:
            text = raw.decode("utf-8")
            try:
                print(json.dumps(json.loads(text), ensure_ascii=False, indent=2)[:12000])
            except json.JSONDecodeError:
                print(text[:8000])
        except Exception:
            print(repr(raw[:500]))
    else:
        print(str(raw)[:8000])


def main():
    print("discovery start", datetime.now(timezone.utc).isoformat())

    # --- game status/info ---
    base = "http://ss14.ministation.ru:1214"
    for path in (
        "/status",
        "/info",
        "/admin/info",
        "/metrics",
        "/health",
        "/version",
        "/build.json",
        "/client.zip",
        "/robots.txt",
        "/favicon.ico",
        "/.well-known/security.txt",
        "/api",
        "/watchdog",
        "/update",
        "/shutdown",
    ):
        r = fetch(base + path)
        body = r.get("body", b"")
        preview = {
            "http": r.get("status"),
            "error": r.get("error"),
            "content_type": (r.get("headers") or {}).get("Content-Type"),
            "bytes": len(body) if isinstance(body, bytes) else None,
            "headers_subset": {
                k: (r.get("headers") or {}).get(k)
                for k in (
                    "Server",
                    "Date",
                    "Content-Type",
                    "Content-Length",
                    "WWW-Authenticate",
                    "Access-Control-Allow-Origin",
                )
                if (r.get("headers") or {}).get(k)
            },
        }
        if isinstance(body, bytes) and body:
            try:
                preview["json"] = json.loads(body.decode("utf-8"))
            except Exception:
                preview["text_head"] = body[:400].decode("utf-8", "replace")
        report(base + path, "HTTP GET", preview, "Game HTTP surface probe")

    # OPTIONS / weird methods on /status
    for method in ("OPTIONS", "HEAD", "POST"):
        r = fetch(base + "/status", method=method, data=b"{}" if method == "POST" else None)
        report(
            base + "/status",
            f"HTTP {method}",
            {"http": r.get("status"), "error": r.get("error"), "headers": r.get("headers"), "body_head": (r.get("body") or b"")[:200]},
            "Method variance on /status",
        )

    # DNS / TCP ports
    host = "ss14.ministation.ru"
    try:
        ips = socket.getaddrinfo(host, None)
        uniq = sorted({x[4][0] for x in ips})
        report(host, "DNS getaddrinfo", {"ips": uniq}, "Resolved A/AAAA for game host")
    except Exception as ex:
        report(host, "DNS getaddrinfo", {"error": str(ex)}, "DNS failed")

    for port in (80, 443, 1212, 1214, 3000, 8080, 9090, 25565):
        s = socket.socket()
        s.settimeout(2)
        try:
            s.connect((host, port))
            open_ = True
        except Exception as ex:
            open_ = False
            err = str(ex)
        else:
            err = None
        finally:
            s.close()
        report(f"{host}:{port}", "TCP connect", {"open": open_, "error": err}, "Port reachability from this host")

    # Hub listing entry
    r = fetch("https://hub.spacestation14.com/api/servers")
    if r.get("ok") and isinstance(r.get("body"), bytes):
        servers = json.loads(r["body"].decode("utf-8"))
        hits = [s for s in servers if "ministation" in str(s.get("address", "")).lower()]
        report(
            "https://hub.spacestation14.com/api/servers",
            "HTTP GET + filter address contains ministation",
            hits,
            "Official hub listing row(s) for MiniStation",
        )

    r = fetch("https://hub.spacestation14.com/api/servers/info?url=" + urllib.parse.quote("ss14s://ss14.ministation.ru"))
    report(
        "hub /api/servers/info?url=ss14s://ss14.ministation.ru",
        "HTTP GET",
        r.get("body") if isinstance(r.get("body"), bytes) else r,
        "Hub proxy of server /info",
    )

    # CDN / build
    info = fetch(base + "/info")
    if info.get("ok"):
        j = json.loads(info["body"].decode("utf-8"))
        build = j.get("build") or {}
        for key in ("manifest_url", "manifest_download_url", "download_url"):
            url = build.get(key)
            if not url:
                continue
            r = fetch(url, timeout=25)
            body = r.get("body", b"")
            preview = {
                "http": r.get("status"),
                "bytes": len(body) if isinstance(body, bytes) else None,
                "ct": (r.get("headers") or {}).get("Content-Type"),
                "head": (body[:300].decode("utf-8", "replace") if isinstance(body, bytes) else None),
            }
            report(url, "HTTP GET from /info.build", preview, f"Build artifact via {key}")

    # Site APIs from pentest notes
    site_paths = [
        "https://ministation.ru/",
        "https://ministation.ru/api/donations/promo",
        "https://ministation.ru/api/balance",
        "https://ministation.ru/api/transfer",
        "https://ministation.ru/api/lottery",
        "https://ministation.ru/api/donations",
        "https://ministation.ru/api/user",
        "https://ministation.ru/api/me",
        "https://ministation.ru/api/players",
        "https://ministation.ru/api/stats",
        "https://ministation.ru/api/rounds",
        "https://ministation.ru/api/bans",
        "https://ministation.ru/robots.txt",
        "https://ministation.ru/sitemap.xml",
    ]
    for url in site_paths:
        r = fetch(url)
        body = r.get("body", b"")
        preview = {
            "http": r.get("status"),
            "error": r.get("error"),
            "ct": (r.get("headers") or {}).get("Content-Type"),
            "bytes": len(body) if isinstance(body, bytes) else None,
        }
        if isinstance(body, bytes) and body:
            try:
                preview["json"] = json.loads(body.decode("utf-8"))
            except Exception:
                preview["text_head"] = body[:500].decode("utf-8", "replace")
        report(url, "HTTP GET", preview, "ministation.ru web/API surface")

    # ss14.info public API guesses
    info_urls = [
        "https://ss14.info/api",
        "https://ss14.info/api/servers",
        "https://ss14.info/api/v1/servers",
        "https://ss14.info/api/servers/98-mini-stantsiya",
        "https://ss14.info/servers/98-mini-stantsiya.json",
        "https://ss14.info/api/stats",
        "https://ss14.info/hubs",
        "https://ss14.fyi/server.php?id=4235328",
        "https://ss14.fyi/api/server/4235328",
    ]
    for url in info_urls:
        r = fetch(url)
        body = r.get("body", b"")
        preview = {
            "http": r.get("status"),
            "error": r.get("error"),
            "ct": (r.get("headers") or {}).get("Content-Type"),
            "bytes": len(body) if isinstance(body, bytes) else None,
        }
        if isinstance(body, bytes) and body:
            try:
                preview["json"] = json.loads(body.decode("utf-8"))
            except Exception:
                preview["text_head"] = body[:800].decode("utf-8", "replace")
        report(url, "HTTP GET", preview, "Third-party SS14 monitor / API guess")

    # HTML scrape ss14.info for __NEXT_DATA__ or similar
    r = fetch("https://ss14.info/servers/98-mini-stantsiya")
    if isinstance(r.get("body"), bytes):
        text = r["body"].decode("utf-8", "replace")
        markers = []
        for needle in ("__NEXT_DATA__", "application/json", "/api/", "round", "peak", "uptime"):
            if needle in text:
                markers.append(needle)
        # extract script type=application/json blobs
        blobs = []
        idx = 0
        while True:
            a = text.find("<script", idx)
            if a < 0:
                break
            b = text.find(">", a)
            c = text.find("</script>", b)
            if b < 0 or c < 0:
                break
            chunk = text[b + 1 : c]
            if chunk.strip().startswith("{") or "rounds" in chunk[:200]:
                blobs.append(chunk[:4000])
            idx = c + 1
        report(
            "https://ss14.info/servers/98-mini-stantsiya",
            "HTTP GET HTML + script extract",
            {"markers": markers, "script_json_blobs": blobs[:3], "html_bytes": len(text)},
            "Public monitor page for MiniStation — may embed stats JSON",
        )

    # auth wizards public
    for url in (
        "https://auth.spacestation14.com/",
        "https://auth.spacestation14.com/api/query_auth_server",
    ):
        r = fetch(url)
        report(url, "HTTP GET", {"http": r.get("status"), "error": r.get("error"), "bytes": len(r.get("body") or b"")}, "Wizards auth surface (not Mini-specific)")

    print("\n" + "=" * 72)
    print("discovery end", datetime.now(timezone.utc).isoformat())


if __name__ == "__main__":
    main()
