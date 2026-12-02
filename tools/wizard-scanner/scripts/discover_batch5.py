#!/usr/bin/env python3
from __future__ import annotations

import json
import re
import concurrent.futures
import urllib.request
from urllib.parse import urljoin

UA = {"User-Agent": "WizardDiscover/0.1"}


def get_bytes(u: str, max_bytes: int = 2_000_000, timeout: float = 15.0):
    req = urllib.request.Request(u, headers=UA)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return r.status, dict(r.headers.items()), r.read(max_bytes)
    except Exception as e:
        body = b""
        try:
            body = e.read(max_bytes)  # type: ignore[attr-defined]
        except Exception:
            pass
        return getattr(e, "code", None), {}, body


def fetch_json(u: str):
    st, hdr, body = get_bytes(u, max_bytes=500_000)
    j = None
    text = None
    try:
        j = json.loads(body) if body else None
    except Exception:
        text = body[:800].decode("utf-8", "replace") if body else None
    return {
        "url": u,
        "http": st,
        "ct": hdr.get("Content-Type"),
        "bytes": len(body) if body else 0,
        "json": j,
        "text": text,
    }


def main() -> None:
    st, hdr, html_b = get_bytes("https://ministation.ru/")
    html = html_b.decode("utf-8", "replace")
    scripts = re.findall(r'src=["\']([^"\']+\.js[^"\']*)', html)
    abs_scripts = []
    for s in scripts:
        if s.startswith("//"):
            s = "https:" + s
        elif s.startswith("/"):
            s = "https://ministation.ru" + s
        elif not s.startswith("http"):
            s = urljoin("https://ministation.ru/", s)
        abs_scripts.append(s)

    api_paths = set(re.findall(r'["\'](/api/[A-Za-z0-9_./\-?=&%]+)', html))
    fetch_calls = set()
    for s in abs_scripts:
        if "ministation.ru" not in s:
            continue
        st2, _, body = get_bytes(s, max_bytes=3_000_000, timeout=20)
        if not body:
            continue
        t = body.decode("utf-8", "replace")
        for m in re.findall(r'["\'](/api/[A-Za-z0-9_./\-?=&%]+)', t):
            api_paths.add(m)
        # fetch('/api/...') and axios patterns
        for m in re.findall(r'fetch\(\s*[`\'"](/api/[^`\'"]+)', t):
            fetch_calls.add(m)
            api_paths.add(m.split("?")[0] if "?" in m else m)
        for m in re.findall(r'[`\'"](/api/[A-Za-z0-9_\-/]+)', t):
            api_paths.add(m)
        # template literals with ${}
        for m in re.findall(r'`(/api/[^`]+)`', t):
            api_paths.add(m)

    # expand templated paths with samples
    expanded = set()
    for p in sorted(api_paths):
        expanded.add(p)
        if "${" in p or "{" in p:
            # crude expansions
            base = re.sub(r"\$\{[^}]+\}", "1", p)
            base = re.sub(r"\{[^}]+\}", "1", base)
            expanded.add(base)
            expanded.add(re.sub(r"\$\{[^}]+\}", "test", p))

    # also common shop/player variants
    extra = [
        "/api/server-status",
        "/api/stats",
        "/api/donations/promo",
        "/api/donations",
        "/api/donations/packages",
        "/api/donations/history",
        "/api/shop",
        "/api/shop/items",
        "/api/shop/catalog",
        "/api/store",
        "/api/tokens",
        "/api/leaderboard",
        "/api/leaderboard/tokens",
        "/api/leaderboard/playtime",
        "/api/rating",
        "/api/players",
        "/api/players/online",
        "/api/player",
        "/api/user",
        "/api/user/me",
        "/api/users/me",
        "/api/me",
        "/api/auth",
        "/api/auth/login",
        "/api/auth/logout",
        "/api/auth/session",
        "/api/auth/callback",
        "/api/bans",
        "/api/bans/my",
        "/api/notes",
        "/api/rounds",
        "/api/round/current",
        "/api/maps",
        "/api/presets",
        "/api/vote",
        "/api/votes",
        "/api/achievements",
        "/api/profile",
        "/api/profile/me",
        "/api/characters",
        "/api/ckey",
        "/api/connect",
        "/api/launcher",
        "/api/links",
        "/api/discord",
        "/api/telegram",
        "/api/news",
        "/api/changelog",
        "/api/health",
        "/api/version",
        "/api/config",
        "/api/public",
        "/api/public/stats",
        "/api/public/players",
        "/api/public/server-status",
    ]
    for p in extra:
        expanded.add(p)

    urls = ["https://ministation.ru" + p for p in sorted(expanded) if not p.startswith("http")]
    results = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=16) as ex:
        for fr in ex.map(fetch_json, urls):
            results.append(fr)

    # CDN page scrape for build listing API
    st, _, cdn_html_b = get_bytes("https://cdn.ministation.ru/")
    cdn_html = cdn_html_b.decode("utf-8", "replace")
    cdn_apis = sorted(set(re.findall(r'["\'](/[^"\']*(?:api|fork|version|build)[^"\']*)', cdn_html)))
    cdn_scripts = re.findall(r'src=["\']([^"\']+\.js[^"\']*)', cdn_html)
    for s in cdn_scripts[:20]:
        su = s if s.startswith("http") else urljoin("https://cdn.ministation.ru/", s)
        _, _, body = get_bytes(su, max_bytes=2_000_000)
        t = body.decode("utf-8", "replace") if body else ""
        for m in re.findall(r'["\'](/[A-Za-z0-9_./\-?=&%]+)', t):
            if any(x in m for x in ("api", "fork", "version", "build", "manifest")):
                cdn_apis.append(m)
        for m in re.findall(r'["\'](https://cdn\.ministation\.ru[^"\']+)', t):
            cdn_apis.append(m)

    cdn_urls = []
    for p in sorted(set(cdn_apis)):
        if p.startswith("http"):
            cdn_urls.append(p)
        else:
            cdn_urls.append("https://cdn.ministation.ru" + p)
    with concurrent.futures.ThreadPoolExecutor(max_workers=12) as ex:
        for fr in ex.map(fetch_json, cdn_urls[:80]):
            results.append(fr)

    # Discord invite full
    results.append(fetch_json("https://discord.com/api/v10/invites/mini-station?with_counts=true&with_expiration=true"))

    # Game status again for player delta
    results.append(fetch_json("http://ss14.ministation.ru:1214/status"))
    results.append(fetch_json("https://ministation.ru/api/server-status"))
    results.append(fetch_json("https://ministation.ru/api/stats"))

    interesting = [
        r
        for r in results
        if r.get("http") not in (None, 404)
        and (
            r.get("json") is not None
            or r.get("http") in (200, 401, 403, 405, 301, 302)
            and (r.get("ct") or "").startswith("application/json")
        )
    ]

    out = {
        "scripts": abs_scripts,
        "api_paths_raw": sorted(api_paths),
        "api_paths_expanded": sorted(expanded),
        "cdn_apis": sorted(set(cdn_apis)),
        "all_results": results,
        "interesting": interesting,
    }
    path = r"C:\WizardLauncher\tools\wizard-scanner\data\discover_batch5.json"
    open(path, "w", encoding="utf-8").write(json.dumps(out, ensure_ascii=False, indent=2, default=str)[:700000])

    print("api_paths_raw", sorted(api_paths))
    print("expanded_n", len(expanded))
    for r in interesting:
        j = r.get("json")
        preview = json.dumps(j, ensure_ascii=False)[:220] if j is not None else (r.get("text") or "")[:220]
        print("HIT", r.get("http"), r.get("url"), preview.replace("\n", " "))
    print("wrote", path, "interesting", len(interesting), "total", len(results))


if __name__ == "__main__":
    main()
