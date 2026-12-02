<!-- layer: doc | responsibility: English technical docs for the Wizard Launcher -->
# Wizard Launcher — technical documentation (English)

Version documented: **1.3.5**. Platform: **Windows**, **.NET 10** (`net10.0-windows` for the app and tests).

Related: [launcher-ru.md](launcher-ru.md) · [patcher-en.md](patcher-en.md) · [plugin-api.md](plugin-api.md) · [README](../README.md)

---

## 1. What it is

Wizard Launcher is a custom **Space Station 14 (SS14)** launcher:

- WinForms host with an embedded **WebView2** UI (`wwwroot/`)
- Local HTTP API for profiles, sessions, hubs, local servers, and the Patcher
- Per-profile **HWID**, auth token, and **egress** (direct / SOCKS5 / VPN tunnel types)
- In-process **Patcher** that runs hooks and optional cheat/plugin DLLs **before** the game `Main`

It does **not** replace the official SS14 account service; it orchestrates client launch against hubs and local packs.

---

## 2. Architecture

```
┌─────────────────────────────────────────────────────────┐
│  Wizard.Launcher.App (WinForms + WebView2)              │
│  Program.cs → MainForm → wwwroot (app.js / CSS / HTML)  │
└──────────────────────────┬──────────────────────────────┘
                           │ HTTP + X-Wizard-Token
┌──────────────────────────▼──────────────────────────────┐
│  Wizard.Launcher.Core                                   │
│  LauncherHost / LauncherServer / ProfileStore / Sessions│
│  LaunchPlan / LoaderHost / HwidPatch / CheatLoader      │
│  Egress (VpnLink, sing-box, UdpRelay) / ContentCache    │
└─────────────┬───────────────────────────┬───────────────┘
              │                           │
┌─────────────▼───────────┐   ┌───────────▼───────────────┐
│  Wizard.PluginApi       │   │  Client process           │
│  IWizardPlugin contract │   │  --loader → Robust.Client │
└─────────────────────────┘   └───────────────────────────┘
```

### Process modes

| Mode | Entry | Role |
|------|--------|------|
| Normal UI | `WizardLauncher.exe` | Starts `LauncherHost`, opens WebView2 on the local API origin |
| API only | `--api-only` | Same host; prints base URL + API token to stdout (no UI) |
| Loader | `--loader …` | Child path: load engine/content, run Patcher stage, invoke game `Main` |

Single-instance: a second UI start focuses the existing host.

---

## 3. Main modules

| Project / area | Path | Responsibility |
|----------------|------|----------------|
| App host | `src/Wizard.Launcher.App` | WinForms, WebView2, static UI, process entry |
| Core | `src/Wizard.Launcher.Core` | API, profiles, launch, patcher glue, egress, content |
| Plugin API | `src/Wizard.PluginApi` | `IWizardPlugin` / `IPluginContext` for authors |
| Melee cheat (first-party) | `src/Wizard.Cheats.Melee` (+ `.Logic`) | Melee / ESP / Aim / Slip; built into `%LOCALAPPDATA%\WizardLauncher\cheats\` |
| Samples | `samples/*` | HelloPlugin, WizardLabel, foreign-entry examples |
| Tests | `tests/Wizard.Launcher.Tests` | xUnit; Windows TFM |
| Publish | `tools/publish/` | Portable zip + secrets scan |

### Core building blocks (conceptual)

- **LauncherHost / LauncherServer** — loopback HTTP API; auth via `X-Wizard-Token`
- **ProfileStore** — encrypted profiles (`profiles.enc`); HWID, proxy/VPN, tokens, patcher flags
- **Sessions** — start/stop game windows; egress lifecycle; fail-closed if tunnel dies
- **LaunchPlan** — env for the client (`WIZARD_HWID`, `WIZARD_PATCH`, proxy vars, …)
- **LoaderHost** — loads `Robust.Client`, runs HWID patch + cheat/plugin load, then `Main`
- **ContentCache / ForeignLauncherCache / LocalServerHost** — engine/content and local packs
- **AppVersion / SelfUpdate** — version stamp and optional GitHub latest-release check

---

## 4. How a launch works

1. UI (or API) creates/selects a **profile** and a **server address**.
2. Optional **egress preflight** (proxy/VPN) — fail if dead; no silent direct fallback when egress is required.
3. Engine/content are prepared (download or local pack / `client.zip` bound to the listening pack).
4. `LaunchPlan.Build` sets process environment (HWID, patch flag, proxy env when needed).
5. Client starts with `--loader`. Inside the process:
   - Load client assembly
   - **HwidPatch** (MonoMod.RuntimeDetour) if `WIZARD_PATCH=1`
   - **CheatLoader** / plugins (pinned cheats only)
   - Invoke game entry `Main`
6. Status marker + `patcher.log` record hook counts and cheat integrity (secrets masked).

Fail-closed HWID: incomplete hooks → process exit / session error; do not keep a window on the real machine HWID.

---

## 5. Build instructions

### Prerequisites

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- WebView2 runtime (usually present on modern Windows)

### Build & run

```powershell
dotnet build Wizard.Launcher.slnx -c Release
dotnet run --project src/Wizard.Launcher.App -c Release
```

API-only smoke:

```powershell
dotnet run --project src/Wizard.Launcher.App -c Release -- --api-only
# stdout line 1: http://127.0.0.1:<port>
# stdout line 2: API token (do not commit)
```

### Tests

```powershell
dotnet test Wizard.Launcher.slnx -c Release
```

Tests target `net10.0-windows` and only run on Windows.

### Portable publish (owner)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/publish.ps1 -Version 1.3.5
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/secrets-scan.ps1
```

See [release.md](release.md) and [README-portable.md](README-portable.md).

---

## 6. Configuration & data directories

| Location | Purpose |
|----------|---------|
| `%LOCALAPPDATA%\WizardLauncher\` | Runtime data root |
| `profiles.enc` (+ `.bak`) | Encrypted profiles |
| `cheats\` | Cheat DLLs + `.cheat.json`; pins in `patcher.json` |
| `plugins\<id>\` | Plugin folders + `plugin.json` |
| `logs\` | `launcher.log`, `patcher.log`, `client-*.log`, … |
| `webview\` | WebView2 user data |
| App `wwwroot\` | Embedded UI shipped next to the exe |

### Important environment variables (process / launch)

| Variable | Role |
|----------|------|
| `WIZARD_HWID` | 64-hex profile HWID for the patch |
| `WIZARD_PATCH` | `1` / `0` — enable HWID patch stage |
| `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` / `NO_PROXY` | Proxy env when egress uses SOCKS/HTTP |
| `WIZARD_GITHUB_TOKEN` / `GITHUB_TOKEN` | Optional; private release probe only |
| `WIZARD_LOCAL_SERVER_PACKS` | Optional `id=path;…` pack overrides |

Do **not** commit real tokens, profile dumps, or `.env` files with secrets.

### OpenCode / agent config

Local agent config (e.g. `opencode.json`) is **optional** and should stay out of shared trees or use `{env:VAR}` placeholders only.

---

## 7. Dependencies (high level)

| Dependency | Where | Notes |
|------------|--------|------|
| .NET 10 / WinForms | App | Host UI |
| Microsoft.Web.WebView2 | App | Embedded browser |
| MonoMod.RuntimeDetour | Core | HWID / runtime hooks (avoid shipping `0Harmony` next to the client) |
| Microsoft.Data.Sqlite / SQLitePCLRaw | Core | Content / cache paths |
| NSec.Cryptography / ProtectedData | Core | Crypto / DPAPI-style protection |
| SharpZstd | Core | Compression |
| Robust / SS14 client | External | Loaded from engine install or local pack — not vendored as full game source in this repo |

Package versions live in the `.csproj` files; product version in `Directory.Build.props`.

---

## 8. Security & hygiene notes

- API token is injected into WebView2 at document create time; main-frame navigation stays on the launcher origin.
- Logs should use `SecretMask` for tokens; never paste live API tokens, account names, HWIDs, or proxy credentials into docs.
- Collaborators: fork → draft PR; owner merges and owns releases.

---

## 9. Further reading

| Topic | Doc |
|-------|-----|
| Patcher / HWID / VPN howto | [howto-patcher-hwid-vpn.md](howto-patcher-hwid-vpn.md) |
| Patcher technical (this set) | [patcher-en.md](patcher-en.md) |
| Plugin author contract | [plugin-api.md](plugin-api.md) |
| Accounts / API shapes | [spec-accounts.md](spec-accounts.md) |
