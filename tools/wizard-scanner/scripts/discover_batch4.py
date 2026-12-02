#!/usr/bin/env python3
import json
import re
import urllib.request

UA = {"User-Agent": "WizardDiscover/0.1"}


def get(u: str, max_bytes: int = 200_000):
    req = urllib.request.Request(u, headers=UA)
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            return r.status, r.headers.get("Content-Type"), r.read(max_bytes)
    except Exception as e:
        body = b""
        try:
            body = e.read(max_bytes)  # type: ignore[attr-defined]
        except Exception:
            pass
        return getattr(e, "code", None), None, body


def head(u: str):
    req = urllib.request.Request(u, headers=UA, method="HEAD")
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            return {
                "http": r.status,
                "ct": r.headers.get("Content-Type"),
                "cl": r.headers.get("Content-Length"),
                "hdr": {k: r.headers.get(k) for k in ("ETag", "Last-Modified", "Accept-Ranges", "Server")},
            }
    except Exception as e:
        return {"http": getattr(e, "code", None), "error": f"{type(e).__name__}: {e}"}


def main() -> None:
    st, ct, body = get("https://ministation.ru/")
    html = body.decode("utf-8", "replace")
    scripts = re.findall(r'src=["\']([^"\']+\.js[^"\']*)', html)
    apis = sorted(set(re.findall(r'["\'](/api/[A-Za-z0-9_./\-?=&%]+)', html)))
    print("scripts", len(scripts), "inline_api", apis[:40])

    found = set(apis)
    for s in scripts[:40]:
        if s.startswith("//"):
            s = "https:" + s
        elif s.startswith("/"):
            s = "https://ministation.ru" + s
        elif not s.startswith("http"):
            s = "https://ministation.ru/" + s
        try:
            _, _, b2 = get(s)
            t = b2.decode("utf-8", "replace")
            for m in re.findall(r'["\'](/api/[A-Za-z0-9_./\-?=&%]+)', t):
                found.add(m)
            for m in re.findall(r"https?://[A-Za-z0-9._\-:/]+ministation[^\"'\s]*", t):
                if any(x in m.lower() for x in ("api", "status", "player", "build", "fork")):
                    found.add(m)
        except Exception as e:
            print("script_fail", s, e)

    candidates = [
        "/api/status",
        "/api/servers",
        "/api/server",
        "/api/players",
        "/api/player",
        "/api/stats",
        "/api/leaderboard",
        "/api/rating",
        "/api/donate",
        "/api/donation",
        "/api/donations",
        "/api/shop",
        "/api/store",
        "/api/auth",
        "/api/user",
        "/api/users",
        "/api/me",
        "/api/health",
        "/api/v1",
        "/api/v1/status",
        "/api/v1/players",
        "/api/online",
        "/api/round",
        "/api/rounds",
        "/api/map",
        "/api/preset",
        "/api/builds",
        "/api/cdn",
        "/status.json",
        "/server.json",
        "/players.json",
        "/static/config.json",
        "/builds",
        "/donate",
        "/shop",
        "/store",
        "/stats",
        "/leaderboard",
        "/account",
        "/profile",
        "/login",
        "/rules",
        "/bans",
    ]
    cdn_cands = [
        "https://cdn.ministation.ru/api",
        "https://cdn.ministation.ru/api/builds",
        "https://cdn.ministation.ru/fork/ministation/versions",
        "https://cdn.ministation.ru/fork/ministation/latest",
        "https://cdn.ministation.ru/builds.json",
    ]

    results = {}
    for p in sorted(found) + candidates:
        u = p if p.startswith("http") else "https://ministation.ru" + p
        st2, ct2, b = get(u)
        preview = b[:500].decode("utf-8", "replace") if b else ""
        results[u] = {"http": st2, "ct": ct2, "bytes": len(b) if b else 0, "preview": preview}

    for u in cdn_cands:
        st2, ct2, b = get(u)
        results[u] = {
            "http": st2,
            "ct": ct2,
            "bytes": len(b) if b else 0,
            "preview": b[:300].decode("utf-8", "replace") if b else "",
        }

    zip_url = (
        "https://cdn.ministation.ru/fork/ministation/version/"
        "123e708b191eac05339ac40c6c8dcaefbeb25c85/file/SS14.Client.zip"
    )
    results[zip_url + "#HEAD"] = head(zip_url)

    invites = set(re.findall(r"discord\.(?:gg|com/invite)/([A-Za-z0-9\-_]+)", html, re.I))
    print("discord_invites_from_home", invites)
    for inv in list(invites) + ["mini_station", "MiniStation", "ministation", "mini-station"]:
        u = f"https://discord.com/api/v10/invites/{inv}?with_counts=true&with_expiration=true"
        st2, ct2, b = get(u)
        try:
            j = json.loads(b)
        except Exception:
            j = None
        results["discord:" + inv] = {"http": st2, "json": j}

    for u in [
        "https://auth.spacestation14.com/api/query/name?name=Wizard",
        "https://central.spacestation14.io/auth/api/query/name?name=Wizard",
        "https://auth.spacestation14.com/api/query/userid?userid=00000000-0000-0000-0000-000000000000",
    ]:
        st2, ct2, b = get(u)
        try:
            j = json.loads(b) if b else None
        except Exception:
            j = {"text": b[:500].decode("utf-8", "replace") if b else None}
        results[u] = {"http": st2, "ct": ct2, "body": j}

    # Hub servers list entry for MiniStation only (cap read; list can be large)
    st2, ct2, b = get("https://hub.spacestation14.com/api/servers", max_bytes=5_000_000)
    try:
        hub = json.loads(b)
    except Exception:
        hub = None
    if isinstance(hub, list):
        hits = [s for s in hub if "mini" in json.dumps(s, ensure_ascii=False).lower()]
        results["hub_ministation_entries"] = {"http": st2, "n": len(hub), "hits": hits}
    elif isinstance(hub, dict) and "servers" in hub:
        servers = hub["servers"]
        hits = [s for s in servers if "mini" in json.dumps(s, ensure_ascii=False).lower()]
        results["hub_ministation_entries"] = {"http": st2, "n": len(servers), "hits": hits}
    else:
        results["hub_ministation_entries"] = {
            "http": st2,
            "raw_type": type(hub).__name__,
            "preview": (b[:200].decode("utf-8", "replace") if b else None),
        }

    # ss14.info page HTML for extra embedded data
    st2, ct2, b = get("https://ss14.info/servers/98-mini-stantsiya")
    results["ss14info_page"] = {
        "http": st2,
        "ct": ct2,
        "bytes": len(b) if b else 0,
        "preview": b[:800].decode("utf-8", "replace") if b else "",
    }

    out = {"found_paths": sorted(found), "results": results}
    path = r"C:\WizardLauncher\tools\wizard-scanner\data\discover_batch4.json"
    open(path, "w", encoding="utf-8").write(json.dumps(out, ensure_ascii=False, indent=2)[:450000])

    for k, v in results.items():
        http = v.get("http")
        if http in (None, 404):
            continue
        preview = v.get("preview") or str(v.get("json") or v.get("body") or v.get("hits") or "")[:200]
        if (
            "api" in k.lower()
            or "discord" in k.lower()
            or "auth" in k.lower()
            or "hub_" in k
            or (v.get("ct") or "").startswith("application/json")
            or (isinstance(preview, str) and preview.startswith("{"))
            or http in (200, 301, 302, 401, 403)
        ):
            print("HIT", http, k, str(preview)[:180].replace("\n", " "))
    print("done found", len(found), "results", len(results))


if __name__ == "__main__":
    main()
