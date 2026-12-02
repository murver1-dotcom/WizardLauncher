<!-- layer: doc | responsibility: EN+RU howto for patcher, VPN bypass, HWID, docs hygiene -->
# Patcher, HWID spoofing, VPN bypass, and docs

Bilingual howto for collaborators. No live credentials, account names, or machine HWIDs belong in this file.

---

## English

### How the patcher works

1. The launcher builds a `LaunchPlan` and starts the SS14 client process with env vars (including `WIZARD_HWID`).
2. Before the game calls `Main`, the loader applies in-process hooks (`HwidPatch` in `src/Wizard.Launcher.Core/HwidPatch.cs`) via **MonoMod.RuntimeDetour** (not Harmony — Robust kills processes that load an assembly named `0Harmony`).
3. Plugin DLLs under `%LOCALAPPDATA%\WizardLauncher\plugins\` load next (`IWizardPlugin`). Optional content mounts apply **before** server content so local assets can override.
4. Fail-closed: if required HWID sites are not hooked, the window must not stay up (`hwid_patch_failed`). Logs go to `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log` (secrets masked).

Primary code: `LoaderHost`, `HwidPatch`, `CheatLoader` / plugin host, `LaunchPlan`.

### How HWID spoofing works

1. Each profile gets a unique 64-hex HWID (`Hwid.Generate` / store backfill). Duplicates → `409 duplicate_hwid`.
2. On launch, `WIZARD_HWID` is set in the client environment from that profile.
3. `HwidPatch` detours four sites: `BasicHWId.GetLegacy` / `GetModern` and `DummyHWId.GetLegacy` / `GetModern`. Legacy → game server; modern → auth.
4. Incomplete patch → process exit / session error; do not fall back to the real machine HWID.

Debug (does not ship game changes by itself): `tools/poc/hwid-probe.ps1` — **DEBUG TOOL**.

### How VPN / egress bypass works

Per-profile egress type: `direct`, `socks5`, or tunnel types (`vless`, `vmess`, `trojan`, `shadowsocks`, `hysteria2`, `wireguard`, …).

1. **Parse** — `VpnLink` turns the user’s URI / WireGuard text into a sing-box outbound JSON (we do not reimplement the protocols).
2. **Preflight** — probe egress IP before start; fail if the tunnel/proxy is dead.
3. **Start** — for tunnel types, one **sing-box** per window; TCP via local SOCKS from sing-box; game UDP via `UdpRelay` so traffic does not leak past the tunnel.
4. **Watch** — if sing-box dies, the client window is closed (no silent direct fallback).
5. **SOCKS5** — env `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` for TCP; UDP ASSOCIATE + `UdpRelay` for game UDP. Credentials use `WebProxy.Credentials`, not only the URI.

Primary code: `Sessions` (`StartEgressCoreAsync`), `VpnLink`, `UdpRelay`, `EgressPreflight` / `EgressProbe`, `LaunchPlan.ApplyProxyEnv`.

### How to add or remove docs

| Do | Don’t |
|----|--------|
| Add public/collab docs under `docs/*.md` with a short HTML comment layer line | Put live tokens, account names, real HWIDs, proxy IPs, or `C:\Users\…` paths in docs |
| Link new docs from this file and from `README.md` | Commit `.cursor/mcp.json`, `.env`, or `profiles.enc` |
| Keep internal scratch in `docs/vault/` **redacted**; prefer deleting sensitive live-test dumps | Treat `docs/vault/` as publishable product docs |
| Label debug scripts in `tools/poc/README.md` | Delete labeled debug tools without an explicit replacement PR |

Suggested layout: `docs/howto-*.md` (howtos), `docs/spec-*.md` / `docs/plugin-api.md` (contracts), `docs/vault/` (owner log only).

---

## Русский

### Как работает патчер

1. Лаунчер собирает `LaunchPlan` и стартует клиент с env (в т.ч. `WIZARD_HWID`).
2. До `Main` игры ставятся хуки (`HwidPatch`) через **MonoMod.RuntimeDetour** (не Harmony: Robust убивает процесс при сборке `0Harmony`).
3. Затем грузятся плагины из `%LOCALAPPDATA%\WizardLauncher\plugins\`. Монты контента — **перед** серверным контентом.
4. Fail-closed: неполный HWID-патч → окно нельзя оставлять. Лог: `logs\patcher.log`.

### Как работает подмена HWID

1. У каждого профиля свой 64-hex HWID; дубликаты отклоняются.
2. В процесс уходит `WIZARD_HWID`.
3. Детуры на четыре метода `BasicHWId` / `DummyHWId` (`GetLegacy` / `GetModern`).
4. Без полного патча — ошибка сессии, не «тихий» реальный HWID машины.

Отладка: `tools/poc/hwid-probe.ps1` (**DEBUG TOOL**).

### Как работает обход / выход VPN

Тип выхода у профиля: direct / socks5 / туннель (vless, vmess, …).

1. `VpnLink` → outbound для **sing-box**.
2. Preflight IP до старта.
3. Туннель: свой sing-box на окно + `UdpRelay` для игрового UDP; падение sing-box → закрытие окна (без прямого fallback).
4. SOCKS5: proxy-env для TCP + UDP ASSOCIATE / релей для UDP.

### Как добавлять и убирать доки

- Новые howto/спеки — в `docs/`, ссылка из `README.md` и этого файла.
- В доки **нельзя** живые токены, ники, HWID, IP прокси, домашние пути.
- `docs/vault/` — внутренний журнал владельца, только в редактированном виде.
- Debug-скрипты помечай в `tools/poc/README.md`; не вычищай их «за компанию».
