#!/usr/bin/env python3
"""Faster MiniStation surrounding-surface probes."""
from __future__ import annotations

import json
import re
import concurrent.futures
import urllib.request

UA = {"User-Agent": "WizardDiscover/0.1"}


def fetch(u: str, method: str = "GET", max_bytes: int = 120_000, timeout: float = 12.0):
    req = urllib.request.Request(u, headers=UA, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            body = b"" if method == "HEAD" else r.read(max_bytes)
            return {
                "url": u,
                "method": method,
                "http": r.status,
                "ct": r.headers.get("Content-Type"),
                "cl": r.headers.get("Content-Length"),
                "bytes": len(body),
                "preview": body[:500].decode("utf-8", "replace") if body else None,
                "hdr": {
                    k: r.headers.get(k)
                    for k in ("ETag", "Last-Modified", "Accept-Ranges", "Server", "Location", "WWW-Authenticate")
                },
            }
    except Exception as e:
        body = b""
        try:
            body = e.read(max_bytes)  # type: ignore[attr-defined]
        except Exception:
            pass
        preview = None
        j = None
        if body:
            try:
                j = json.loads(body)
            except Exception:
                preview = body[:400].decode("utf-8", "replace")
        return {
            "url": u,
            "method": method,
            "http": getattr(e, "code", None),
            "error": f"{type(e).__name__}: {e}",
            "bytes": len(body),
            "json": j,
            "preview": preview,
        }


def main() -> None:
    req = urllib.request.Request("https://ministation.ru/", headers=UA)
    with urllib.request.urlopen(req, timeout=15) as r:
        html = r.read(500_000).decode("utf-8", "replace")

    scripts = re.findall(r'src=["\']([^"\']+\.js[^"\']*)', html)
    found = set(re.findall(r'["\'](/api/[A-Za-z0-9_./\-?=&%]+)', html))
    invites = set(re.findall(r"discord\.(?:gg|com/invite)/([A-Za-z0-9\-_]+)", html, re.I))
    abs_links = sorted(
        set(
            re.findall(
                r"https?://(?:cdn|wiki|ss14|auth|api)[A-Za-z0-9._\-:/]*ministation[A-Za-z0-9._\-:/?=&%]*",
                html,
                re.I,
            )
        )
    )

    # pull a few local scripts only
    for s in scripts[:15]:
        if s.startswith("//"):
            s = "https:" + s
        elif s.startswith("/"):
            s = "https://ministation.ru" + s
        elif not s.startswith("http"):
            continue
        if "ministation.ru" not in s and "cdn.ministation" not in s:
            continue
        fr = fetch(s, max_bytes=300_000, timeout=10)
        t = fr.get("preview") or ""
        # need more than preview for path extract — limited ok
        if fr.get("bytes", 0) and fr.get("http") == 200:
            # second read already truncated; use preview only if small scripts
            for m in re.findall(r'["\'](/api/[A-Za-z0-9_./\-?=&%]+)', t):
                found.add(m)

    urls = []
    for p in sorted(found):
        urls.append("https://ministation.ru" + p)
    guesses = [
        "https://ministation.ru/api/status",
        "https://ministation.ru/api/servers",
        "https://ministation.ru/api/players",
        "https://ministation.ru/api/stats",
        "https://ministation.ru/api/leaderboard",
        "https://ministation.ru/api/rating",
        "https://ministation.ru/api/donate",
        "https://ministation.ru/api/shop",
        "https://ministation.ru/api/health",
        "https://ministation.ru/api/online",
        "https://ministation.ru/api/rounds",
        "https://ministation.ru/api/builds",
        "https://ministation.ru/static/config.json",
        "https://ministation.ru/status.json",
        "https://ministation.ru/donate",
        "https://ministation.ru/shop",
        "https://ministation.ru/stats",
        "https://ministation.ru/leaderboard",
        "https://ministation.ru/login",
        "https://cdn.ministation.ru/api",
        "https://cdn.ministation.ru/api/builds",
        "https://cdn.ministation.ru/fork/ministation/versions",
        "https://cdn.ministation.ru/fork/ministation/latest",
        "https://cdn.ministation.ru/builds.json",
        "https://auth.spacestation14.com/api/query/name?name=Wizard",
        "https://central.spacestation14.io/auth/api/query/name?name=Wizard",
        "https://ss14.info/api/v1/servers/98/history?range=24h",
        "https://ss14.fyi/",
        "https://ss14.fyi/index.php?search=Mini",
        "http://ss14.ministation.ru:1214/status",
    ]
    urls.extend(guesses)
    urls.extend(abs_links)
    for inv in sorted(invites | {"mini_station", "ministation", "MiniStation", "mini-station"}):
        urls.append(f"https://discord.com/api/v10/invites/{inv}?with_counts=true&with_expiration=true")

    # unique preserve order
    seen = set()
    uniq = []
    for u in urls:
        if u not in seen:
            seen.add(u)
            uniq.append(u)

    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=12) as ex:
        futs = [ex.submit(fetch, u) for u in uniq]
        futs.append(ex.submit(fetch, "https://cdn.ministation.ru/fork/ministation/version/123e708b191eac05339ac40c6c8dcaefbeb25c85/file/SS14.Client.zip", "HEAD"))
        for fut in concurrent.futures.as_completed(futs):
            results.append(fut.result())

    # hub info already known; pull listing entry via info only
    hub_info = fetch("https://hub.spacestation14.com/api/servers/info?url=ss14s://ss14.ministation.ru")
    results.append(hub_info)

    # wiki stats + allpages continue for portal/player titles
    results.append(
        fetch(
            "https://wiki.ministation.ru/api.php?action=query&meta=siteinfo&siprop=statistics&format=json"
        )
    )
    results.append(
        fetch(
            "https://wiki.ministation.ru/api.php?action=query&list=allpages&aplimit=max&apfilterredir=nonredirects&format=json"
        )
    )
    from urllib.parse import quote

    results.append(
        fetch(
            "https://wiki.ministation.ru/api.php?action=query&list=search&srsearch="
            + quote("игрок")
            + "&srlimit=20&format=json"
        )
    )

    # parse JSON bodies where possible for interesting hits
    enriched = []
    for r in results:
        item = dict(r)
        prev = item.get("preview")
        if prev and prev.lstrip().startswith(("{", "[")):
            try:
                item["json"] = json.loads(prev if item["bytes"] <= 500 else prev)
            except Exception:
                pass
        # for wiki allpages need full body - re-fetch key ones if truncated badly
        enriched.append(item)

    out = {
        "scripts_found": scripts[:40],
        "api_paths_found": sorted(found),
        "discord_invites": sorted(invites),
        "abs_links": abs_links,
        "results": enriched,
    }
    path = r"C:\WizardLauncher\tools\wizard-scanner\data\discover_batch4b.json"
    open(path, "w", encoding="utf-8").write(json.dumps(out, ensure_ascii=False, indent=2)[:500000])

    print("api_paths", sorted(found))
    print("invites", sorted(invites))
    print("abs", abs_links)
    for r in enriched:
        http = r.get("http")
        if http in (None, 404):
            continue
        mark = "HIT" if http in (200, 201, 301, 302, 401, 403, 405) else "OTH"
        print(mark, http, r.get("method"), r.get("url"), (r.get("preview") or str(r.get("json")) or "")[:160].replace("\n", " "))
    print("wrote", path, "n", len(enriched))


if __name__ == "__main__":
    main()
