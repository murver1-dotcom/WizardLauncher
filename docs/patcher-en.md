<!-- layer: doc | responsibility: English technical docs for the Patcher -->
# Patcher — technical documentation (English)

Version context: launcher **1.3.5**. Companion docs: [patcher-ru.md](patcher-ru.md) · [launcher-en.md](launcher-en.md) · [plugin-api.md](plugin-api.md) · [howto-patcher-hwid-vpn.md](howto-patcher-hwid-vpn.md)

> Historical draft mentioning a separate `Wizard.Patcher` project + Harmony: [spec-patcher.md](spec-patcher.md) — **obsolete**. Current code uses **MonoMod.RuntimeDetour** inside `Wizard.Launcher.Core` (`HwidPatch`, `LoaderHost`, `CheatLoader`). Robust terminates processes that load an assembly named `0Harmony`.

---

## 1. What the Patcher is

The **Patcher** is the launcher feature that, **inside the game client process** and **before** `Main`:

1. Applies **HWID spoofing hooks** for the current profile
2. Loads **pinned cheat DLLs** and/or **plugins** that implement `IWizardPlugin` (or approved foreign entrypoints)
3. Reports status to the UI / `patcher.log`

It is **not** a separate shipped EXE. Control surface: Patcher tab in the web UI + HTTP routes under `/v1/patcher/*`. Runtime work happens in the `--loader` child process.

---

## 2. What it patches / loads

### 2.1 HWID (always when patcher master + profile allow it)

| Target (Robust) | Methods | Result |
|-----------------|---------|--------|
| `Robust.Client.HWId.BasicHWId` | `GetLegacy`, `GetModern` | Legacy → game; modern → auth (`0x00` + 32 bytes) |
| `Robust.Shared.Network.DummyHWId` (and related) | same | Same spoof path for dummy implementations |

- Value source: env `WIZARD_HWID` (64 hex from the profile)
- Implementation: `HwidPatch` via **MonoMod.RuntimeDetour**
- Incomplete hook set → **fail-closed** (window must not stay up on real machine HWID)
- Disable stage: `WIZARD_PATCH=0` (profile / LaunchPlan)

### 2.2 Cheats (DLL catalog)

| Item | Location |
|------|----------|
| DLL + sidecar | `%LOCALAPPDATA%\WizardLauncher\cheats\*.dll` and `*.dll.cheat.json` |
| Pins / master | `%LOCALAPPDATA%\WizardLauncher\patcher.json` |

Flow:

1. UI lists DLLs (`GET /v1/patcher/dlls`)
2. User **pins** selected IDs (SHA-256 of file bytes stored)
3. On launch, `CheatLoader` resolves IDs → files, checks pin hash, loads into an isolated `AssemblyLoadContext`
4. Pins are advisory: an unpinned or changed file still loads; the hash difference is logged and shown in the UI. Missing files are skipped and logged without crashing the launch.

First-party example: **Wizard.Cheats.Melee** (Melee + ESP + Aim + Slip) — build with `tools/cheats/build-melee.ps1`, then **re-pin** in the Patcher tab if you want the checksum hint refreshed.

### 2.2.1 Packages (folders)

A folder under `cheats\` becomes a cheat only after an explicit `cheat.json` (written by the "Add folder as cheat" button in the Patcher tab). Auto-detecting manifest-less folders is deliberately rejected: it would execute untrusted code without consent.

`cheat.json`: `id`, `name`, `entry` (main DLL), `kind` (`managed` / `gameclient` / `harmony`), `trusted`, `minEngine`.

- Three standards are supported: `IWizardPlugin`, Harmony/`ModuleInitializer`, `GameClient`/`InitMod`.
- The `GameClient` route uses `Assembly.LoadFrom(entry)`, which probes dependencies next to the entry itself. A fallback resolver also covers `lib\` and native DLLs in `runtimes\win-x64\native\`.
- A module counts as loaded only after `InitMod` succeeds. While queued it is reported as "in queue, not loaded".
- **Untrusted-code gate:** a package without `trusted: true` and without a `Wizard.*` / `wizard-*` name is loaded only when the profile's `AllowThirdParty` flag is enabled (`WIZARD_ALLOW_THIRD_PARTY=1`). This executes third-party code — use an isolated VM with a throwaway account.

### 2.3 Plugins (folder catalog)

| Item | Location |
|------|----------|
| Plugin tree | `%LOCALAPPDATA%\WizardLauncher\plugins\<id>\` + `plugin.json` |
| Enable | Profile field `plugins` |

Same loader pipeline after the client assembly is available; content mounts from plugins apply **before** server content. Full contract: [plugin-api.md](plugin-api.md).

---

## 3. How it works (sequence)

```
LaunchPlan (env: WIZARD_HWID, WIZARD_PATCH, …)
    → start client with --loader
        → load Robust.Client
        → HwidPatch.Apply (…)          # if WIZARD_PATCH=1
        → CheatLoader / plugins        # pinned cheats + profile plugins
        → write patch status marker
        → invoke game Main
```

### Key types

| Type | File | Role |
|------|------|------|
| `LoaderHost` | `src/Wizard.Launcher.Core/LoaderHost.cs` | Loader entry; patch + cheat stages |
| `HwidPatch` | `…/HwidPatch.cs` | Detours HWID getters |
| `CheatLoader` / `CheatPaths` | `…/CheatLoader.cs` | Discover / verify / load DLLs |
| `CheatCatalog` | `…/CheatCatalog.cs` | Scan cheats folder + pins |
| `PluginLoader` | `…/PluginLoader.cs` | Plugin manifests |
| `LaunchPlan` | `…/LaunchPlan.cs` | Sets `WIZARD_*` and proxy env |
| `LauncherServer` patcher routes | `…/LauncherServer.cs` | `/v1/patcher/dlls`, pin, master, select, open folder |
| UI | `wwwroot/app.js` | `renderPatcher`, `patcherBlock` |

### Logs

- `%LOCALAPPDATA%\WizardLauncher\logs\patcher.log` — hooks, cheat skip reasons (no secrets)
- Client stdout/stderr often under `logs\client-<profileId>-*.log`

---

## 4. HTTP API (Patcher surface)

Authenticated with `X-Wizard-Token` (same as the rest of the launcher API).

| Method | Path | Purpose |
|--------|------|---------|
| GET | `/v1/patcher/dlls` | List cheat entries, selection, enabled set, master flag |
| POST/related | pin / select / master | Persist pins and master enable (see server handlers) |
| | open-folder | Open the cheats directory in Explorer |

Exact verb/body shapes: follow `LauncherServer` handlers `PatcherDllsAsync`, `PatcherPinAsync`, `PatcherMaster*`, `PatcherSelectAsync`, `PatcherOpenFolderAsync`, and the Patcher UI in `app.js`.

---

## 5. Build and run

### 5.1 Launcher (required)

```powershell
dotnet build Wizard.Launcher.slnx -c Release
dotnet run --project src/Wizard.Launcher.App -c Release
```

Open the **Patcher** tab → ensure master is on → pin the desired cheat → launch a session.

API-only check:

```powershell
dotnet run --project src/Wizard.Launcher.App -c Release -- --api-only
# Use printed base URL + token:
# GET /v1/patcher/dlls
```

### 5.2 Build first-party Melee cheat (AIM-capable)

Requires a SS14/Goob **Content.Client** output folder for compile references (default path in the script points at a local reference tree):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/cheats/build-melee.ps1
```

Optional:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/cheats/build-melee.ps1 `
  -ClientBin "<path-to>\bin\Content.Client" `
  -Configuration Release
```

Output copy:

- `%LOCALAPPDATA%\WizardLauncher\cheats\Wizard.Cheats.Melee.dll`
- `…\Wizard.Cheats.Melee.dll.cheat.json`

Then **re-pin** in the UI (hash changed after rebuild).

### 5.3 Author a third-party plugin/cheat

1. Class library `net10.0`, reference `Wizard.PluginApi`
2. Implement `IWizardPlugin` **or** documented foreign entry (`Bootstrap.Attach`, `ModuleInitializer`, …)
3. Drop into `plugins\<id>\` or `cheats\` as appropriate
4. For cheats: pin in Patcher; for plugins: enable on the profile
5. Do not expect IoC/`EntityManager` inside `Load` — defer hooks to first frame (see samples)

Samples: `samples/HelloPlugin`, `samples/WizardLabel`, `samples/ForeignInitCheat`.

### 5.4 Tests touching Patcher

```powershell
dotnet test tests/Wizard.Launcher.Tests -c Release --filter "FullyQualifiedName~Patcher|FullyQualifiedName~CheatLoader|FullyQualifiedName~CheatPipe|FullyQualifiedName~Plugin"
```

---

## 6. Operational recommendations

- Prefer **one** pinned production cheat DLL in `cheats\` for a clean Patcher UI (archive unused DLLs outside that folder).
- After a rebuild, **re-pin** only if you want the checksum hint in the UI refreshed — pins do not block loading.
- Never place real `0Harmony.dll` beside the game client; use MonoMod paths already in Core.
- Do not log HWID hex, API tokens, or proxy passwords.

---

## 7. Troubleshooting

| Symptom | Likely cause |
|---------|----------------|
| Patcher lists 0 DLLs | Empty `cheats\` folder |
| `unpinned` chip in UI | No pin — the file still loads |
| `изменён` / integrity chip | Hash differs from the pin — the file still loads |
| `third-party package skipped` in `patcher.log` | Enable `Allow third-party DLLs` only inside a VM |
| Window dies with HWID error | Incomplete hooks / wrong engine |
| UI shows patch off | Profile `WIZARD_PATCH=0` / master off |
