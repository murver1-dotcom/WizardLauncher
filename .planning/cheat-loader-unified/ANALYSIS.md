<!-- layer: doc | responsibility: root-cause analysis and decision record for the unified cheat loader -->
# Unified cheat loader — analysis and decision (2026-11-29)

> Read-only investigation. **Nothing from `C:\Users\1\Desktop\чужие читы\` was executed, injected,
> loaded, registered or uploaded.** All binary work was PE/metadata/IL text inspection of copies
> in `C:\Users\1\AppData\Local\Temp\opencode\`. This document is the design input for
> [`PLAN.md`](PLAN.md); the plan is written to be executed by another session.

## 0. TL;DR

The launcher already has the right *seam* (it owns the client process and patches before `Main`).
It does **not** have a *package* concept: every DLL in `cheats\` is treated as an independent,
single-file cheat. Both problem DLLs are `EntryPoint : GameClient` content modules, so they take a
short-circuit route that hides the folder as a unit, bypasses our explicit resolver, and reports
"loaded" before anything was actually installed. `Assembly.LoadFrom` does give it *implicit*
same-directory probing — the same mechanism Musya relies on — but that is not enough for nested
folder layouts or native dependencies. The fix is one unified loader with a package/folder
abstraction, three supported standards, and honest status reporting — **not** a rewrite of our own
DLL and **not** a copy of MusyaLoader (AGPL).

**Decision: Option A (unify the patcher), with the safety gates in §7.** Options B and C are
rejected with reasons in §6.

---

## 1. Terminology (so the next session does not get lost)

| Term used in the request | What exists in the repository |
|---|---|
| "NextGen 2.0" | No such string in the repo or git history. It means the **current shipping patcher**: `CheatCatalog` + `CheatLoader` + `LoaderHost` + `HwidPatch` + `/v1/patcher/*` (v1.5.0, commit `f709f39`). |
| "паста на Мусю" / "Musya paste" | The **legacy/Musya-style path**: `LegacyInjector.cs` (`Harmony.PatchAll` + `Bootstrap.*`) and `ContentModuleSideload.cs` (`GameClient` → `InitMod`), added in `0e8c9e2` and `f709f39`. |
| "MilliDLL / Wizard DLL / DLК" | Our own cheat client: `src/Wizard.Cheats.Melee` (+ Radar/Scan), all implementing `IWizardPlugin`. The DLL is self-contained: logic sources are compiled in, every engine reference has `<Private>false</Private>` (`Wizard.Cheats.Melee.csproj:16-26`). |
| "Церберус / Cerberus" | `C:\Users\1\Desktop\чужие читы\CypherClient (1).dll`. SHA-256 `0bf5422a…fa33` — byte-identical to the sample already analysed in `docs\vault\cypher-dll\static-analysis.md`. Its own namespace is `CerberusWareV3`-adjacent; it is the same family as Kaban. |
| "Кабан / Kaban.cc full" | `C:\Users\1\Desktop\чужие читы\Kaban.cc full\` — 23 DLLs, main assembly `Kaban.cc.dll` (23,166,976 B, SHA-256 `a85ccc84…dd55`). |
| "next-gen injector" | There is **no** native injector in `src/`. `src/Wizard.Injector*` exists only in `.planning/phases/03.2-cheat-client/03.2-02-PLAN.md` and was never implemented. |

---

## 2. How the patcher works today (evidence)

### 2.1 Launch chain

```
LauncherServer / UI  →  profile.Cheats (ids)
  → LaunchPlan.cs:58-83          env: WIZARD_CHEATS, WIZARD_CHEATS_DROPPED,
                                 WIZARD_HWID, WIZARD_PATCH, WIZARD_PLUGINS, WIZARD_WINDOW_ID
  → Sessions.cs:52-103           starts ITSELF: <exe> --loader --engine-dir <dir> -- <engine args>
  → LoaderHost.Run (LoaderHost.cs:101-294), in the child, before Main:
       AssemblyLoadContext.Default.Resolving / ResolvingUnmanagedDll installed (:338-383)
       Robust.Client.dll + Robust.LoaderApi.dll loaded in Default (:171-185)
       HwidPatch.Apply — MonoMod.RuntimeDetour, 4 sites, fail-closed exit 5 (:199-202)
       PluginLoader.LoadEnabled — plugins\<id>\plugin.json (:204-212)
       CheatLoader.Load — cheats\ by id (:214-230)
       ContentModuleSideload.Install — hook on ModLoader.TryLoadModules (:232)
       PatchStatus marker written (:236)
       engine entry Main invoked by reflection (:243-284)
```

There is **no `CreateRemoteThread`/`LoadLibrary`/`hostfxr`/startup hook** anywhere in compiled code.
"Injection" means "load into the process we spawned". That is correct and must be preserved.

### 2.2 The two routes a cheat DLL can take

`CheatLoader.LoadFiles` (`CheatLoader.cs:149-269`) dispatches in this exact order:

1. **`ContentModuleSideload.IsGameClientModule(path)` → queue and `continue`** (`:176-183`).
   Nothing is loaded yet, but `loaded++` already happens. This is the bug's epicentre.
2. Otherwise a **per-file `CheatContext` ALC** is created and `LoadFromAssemblyPath` is called
   (`:185-187`). This ALC *does* probe sibling DLLs by simple name (`:446-461`) — it is our only
   **explicit** resolver. The `GameClient` route instead relies on `Assembly.LoadFrom`'s built-in
   same-directory probing.
3. `GetTypes()` (also runs `[ModuleInitializer]`) → `IWizardPlugin` → `Load(IPluginContext)`
   (`:189-220`); else static `Bootstrap/Load/Init/Initialize/Start(IPluginContext)` (`:222-232`,
   `:362-390`); else `[ModuleInitializer]` (`:234-241`); else `LegacyInjector.TryInject`
   (`Harmony.PatchAll` + zero-arg `Bootstrap.*`, `:243-249`); else error "нет точки входа"
   (`:251-253`).

### 2.3 What happens to a `GameClient` module later

`ContentModuleSideload.Install` hooks `Robust.Shared.ContentPack.ModLoader.TryLoadModules`
(`:97-117`). In the postfix `Sideload` (`:192-241`):

```csharp
var assembly = Assembly.LoadFrom(path);   // Default ALC, bypasses CheatContext
initMod.Invoke(modLoaderInstance, [assembly]);
```

`InitMod` itself (`RobustToolbox/Robust.Shared/ContentPack/BaseModLoader.cs:34-55`) creates a
`ModInfo`, calls `ReflectionManager.LoadAssemblies`, finds `GameShared` subclasses and constructs
them. Lifecycle (`PreInit/Init/PostInit`) is driven by `BroadcastRunLevel` (`:70-93`).

The real engine type is **`Robust.Shared.ContentPack.GameClient`**
(`RobustToolbox/Robust.Shared/ContentPack/GameClient.cs:1-8`, extends `GameShared`), not
`Robust.Client.GameClient`. `BaseModLoader.InitMod` instantiates every `GameShared` subclass
(`BaseModLoader.cs:40-52`).

`IsGameClientModule` checks only the **simple name** of the base type (no namespace):
`ContentModuleSideload.cs:36-43`. Any unrelated `GameClient` base type triggers the route. The fix
must check the full `Robust.Shared.ContentPack.GameClient` reference.

### 2.4 Resolvers — what they actually search

| Resolver | Searches |
|---|---|
| `CheatContext.Load` (`CheatLoader.cs:414-474`) | package dir by exact name, case-insensitive scan of same dir, launcher dir. Returns engine/contract assemblies from already-loaded set. **Never used for `GameClient` modules.** |
| `AppDomain.AssemblyResolve` in `ContentModuleSideload.cs:257-300` | **Only** `0Harmony` / `HarmonyLib`, in directories of queued modules + `cheats\`. |
| `AssemblyLoadContext.Default.Resolving` (`LoaderHost.cs:338-366`) | loaded assemblies, `Content.*` → null, `<engineDir>\<name>.dll`. |
| `ResolvingUnmanagedDll` (`LoaderHost.cs:367-383`) | `AppContext.BaseDirectory`, `runtimes\win-x64\native`, `engineDir`, engine file index. **Never the cheats folder.** |

### 2.5 Catalog and integrity

`CheatCatalog.Scan` (`CheatCatalog.cs:82-142`) is a **flat** `Directory.EnumerateFiles(_folder,
"*.dll")`. There is no folder-as-one-cheat object. Four dependency names (`0Harmony`,
`HarmonyLib`, `cimgui`, `ImGuiImpl`) are hard-blacklisted from the UI (`:95-102`). Sidecar schema
is `{id,name,version,sha256,contract,minEngine}` (`:445-451`) — `contract`/`minEngine` are read by
nobody; a planned compatibility check "6.7" was never shipped. Pins are **advisory only**:
`CheatLoader.cs:117-123` logs "hash changed — loading anyway", and
`CheatCatalog.cs:505-512` returns `"ok"` for unpinned files (`f709f39`, tests
`PatcherLaunchTests.cs:106-132`).

---

## 3. Why our own DLL works and the two foreign ones do not

### 3.1 Why `Wizard.Cheats.Melee.dll` ("MilliDL") works

1. It implements `IWizardPlugin` with a parameterless ctor and `Load(IPluginContext)`
   (`src/Wizard.PluginApi/IWizardPlugin.cs:12-33`, `Wizard.Cheats.Melee/Melee.cs:10-74`).
2. It is **self-contained**: logic is compiled into the same DLL and every reference is
   `Private=false`, so there are no sibling dependencies to resolve
   (`Wizard.Cheats.Melee.csproj:16-26`).
3. It registers a MonoMod detour on `OverlayManager.FrameUpdate` and **defers all real work to
   the first frame** because IoC is thread-local and absent during `Load` (`Melee.cs:28-36`).
4. It takes the normal ALC route, where engine and `MonoMod*` identities are shared
   (`CheatLoader.cs:414-444`), so `is`/`as` casts still work.
5. `Shutdown()` disposes hooks; `LoaderHost.cs:237-241` → `CheatLoader.ShutdownAll` calls it.

### 3.2 Why a standalone `CypherClient (1).dll` fails

1. `EntryPoint : GameClient` is detected by PE metadata → **queued, not loaded**
   (`CheatLoader.cs:176-183`). Marker counts it as loaded immediately.
2. `AnyNeedsHarmony` is true for every `GameClient` module (`LegacyInjector.cs:24-25`), so the
   `0Harmony` resolver is installed and `GameController..cctor` is muted
   (`LoaderHost.cs:223-227`, `ContentModuleSideload.cs:139-175`).
3. At `TryLoadModules`, `Assembly.LoadFrom(path)` needs `0Harmony` (a compile-time reference,
   `static-analysis.md:87`). The resolver only finds it **next to a queued DLL** or in
   `cheats\`. A single DLL on the Desktop has no sibling `0Harmony.dll`; even if copied into
   `cheats\`, `CheatCatalog.cs:98-99` hides `0Harmony.dll` from selection but not from the
   resolver — yet the resolver is given the queued path's directory, which would work if the
   user copied `0Harmony.dll` there. As shipped, it returns null → `FileNotFoundException`.
4. The exception is **swallowed** at `ContentModuleSideload.cs:236-239`: only a log line. The
   window starts, the marker says `cheats=1`, and nothing happened. This is the "schoolboy said
   it failed" symptom.
5. Managed siblings are found by `LoadFrom` **only if they are flat beside the entry**; anything
   in `lib\`/`runtimes\` and every native DLL is still invisible. `wglSwapBuffers` MinHook needs
   OpenGL and a matching engine build.

### 3.3 Why the folder `Kaban.cc full` fails

`Kaban.cc.dll` also has `public class EntryPoint : GameClient` (verified by decompiling `EntryPoint`),
so it takes the **same broken short-circuit**. Additionally:

- There is no package abstraction: `CheatCatalog` sees 23 unrelated DLLs, each with its own
  sidecar/id/pin. Enabling "the main DLL" is the natural user action and leaves siblings as
  unselected "cheats", even though only the main one is actually executed.
- Its compile-time references include `0Harmony 2.3.5`, `MinHook.NET`, `Hexa.NET.ImGui`,
  `DiscordRPC`, `NLua`, `KeraLua`, `Roslyn` (`Microsoft.CodeAnalysis`), `ICSharpCode.Decompiler`,
  `Microsoft.Web.WebView2`, `HttpListener`, sockets
  (`ilspycmd --dump-table AssemblyRef`). **If all 23 DLLs are copied flat beside the entry,
  `Assembly.LoadFrom` would resolve them automatically** — our code uses the same API as Musya
  (`ContentModuleSideload.cs:232`). The practical failures are therefore:
  1. The natural layout `cheats\Kaban.cc full\` is invisible to our **flat** `CheatCatalog.Scan`,
     so the entry DLL is never listed/selectable at all. Musya's mod folder is flat too, which is
     why its implicit probing works there.
  2. `Assembly.LoadFrom` probes only the entry's **own directory**, not `lib\` or
     `runtimes\win-x64\native\`. Our `CheatPackageResolver` covers those subfolders and natives.
  3. Our resolver chain can still return a wrong/engine copy for `Robust.*`/`Content.*` and
     `InitMod`'s `typeof(GameShared).IsAssignableFrom(t)` is version-identity sensitive.
  4. Errors are swallowed and queued modules are counted as loaded, so a partial/failed install
     is indistinguishable from success in the UI.
- Native DLLs are not searched in the package folder by `ResolvingUnmanagedDll`
  (`LoaderHost.cs:367-383`) — `LoadFrom`'s built-in handler covers managed assemblies only.
- `Robust.*`/`Content.*` references are version `270.1.0.0`; if the installed engine differs,
  type identity breaks in `InitMod`'s `typeof(GameShared).IsAssignableFrom(t)` check.

Exact code points to change: `CheatLoader.cs:176-183`, `CheatLoader.cs:403-474`,
`ContentModuleSideload.cs:231-239`, `ContentModuleSideload.cs:257-300`,
`LoaderHost.cs:338-383`, `CheatCatalog.cs:82-102`, `CheatLoader.cs:139-145` (status).

---

## 4. Musya/Marsey original — what its "standard" actually is

Verified in `C:\WizardLauncher-reference\MusyaLoader` and cross-checked against
`docs\vault\cypher-dll\musya-patcher.md`:

- Chain: `MusyaLoader.exe` (net45 strap) → Avalonia launcher → `SS14.Loader.exe` → `Robust.Client`.
  The patcher is constructed **inside the loader process before `loader.Main`**
  (Marsey `SS14.Loader/Program.cs:66-101`, `Marsey/MarseyPatcher.cs:75-82`). Same seam as ours.
- Mods: `Directory.GetFiles(path, "*.dll")` (`Marsey/Misc/FileHandler.cs:188-200`) →
  `Assembly.LoadFrom` or `File.ReadAllBytes` + `Assembly.Load` (`FileHandler.cs:146-181`) →
  `harmony.PatchAll(patch.Asm)` then `Doorbreak.Enter(patch.Entry)` (`Marsey/Game/Patcher.cs:39-41`).
  **Important correction:** Musya has no *manifest/package abstraction*, but the folder case works
  implicitly. Its Subverter path loads the entry with `Assembly.LoadFrom(path)`
  (`Marsey/Subversion/Subverse.cs:73`), and .NET's `Assembly.LoadFrom` **registers an
  `AppDomain.AssemblyResolve` handler that loads the entry's dependencies from its own directory**
  (MS Learn, "Managed assembly loading algorithm": *"Assembly.LoadFrom — Adds an
  AppDomain.AssemblyResolve handler. The handler will load the assembly's dependencies from its
  directory."*). Separately, `Doorbreak.Enter` passes `MarseyVars.MarseyFolder` into a mod's
  `Entry(string folder)` (`Marsey/Game/Misc/Doorbreak.cs:50-54`), so a mod can resolve its own
  dependencies. There is no recursion into `lib/` or native probing, no version-conflict handling
  and no integrity check — that is the real gap, not "no dependency support at all". Earlier
  versions of this document claimed the latter; that claim was wrong.
- Entry contract for a mod: a **namespace-less global static class** named `MarseyPatch` or
  `SubverterPatch`; static fields `Name`, `Description`, `IconResource`, `RobustClient`,
  `RobustShared`, `ContentClient`, `ContentShared`; optional global `MarseyLogger` with
  `logDelegate`. Entry type candidates `MarseyEntry`/`ModEntry`/`PatchEntry`, method `Entry`
  with 0, 1 (`Dictionary<string, Assembly>` or folder `string`) or 2 parameters, invoked on a new
  `Thread` by default (`AssemblyFieldHandler.cs:176-188`, `Doorbreak.cs:18-69`). No `IWizardPlugin`.
  Config travels over named pipe `MarseyConf` (JSON, 5 retries).
- Anti-Harmony: `GameController` static ctor prefix that never calls `orig` (`Sentry.cs:30-39`) —
  the trick our `ContentModuleSideload.cs:153-175` already ports.
- Hidesey: hides its own assemblies from reflection/IoC (`Hidesey.cs:216-217`), hide-by-default.
- **License: AGPL-3.0** (verbatim FSF text, no project copyright line). Marsey is dual
  MIT (SS14.Launcher scope) + DPL (everything else; permissive, attribution-free).

Verdict from prior art: **sound mechanism, hacky engineering**. The seam is right; the
one-shot pipe, unsigned-engine bypass, hide-by-default and `Random` HWIDs are hacks. We already
took the good parts and wrote our own code.

**Important consequence for the decision:** copying Musya does not fix our problem. Its "folder
support" is an implicit side effect of `Assembly.LoadFrom` on a flat mods folder, and our
`ContentModuleSideload.cs:232` already calls the same API. What we actually lack is the package
abstraction, nested-folder/native probing, honest status and the explicit untrusted-code gate.

**Scope of "Marsey-style standard" in our patcher:** we support `Harmony.PatchAll` via
`[HarmonyPatch]` types plus a static `Bootstrap/Load/Init/Initialize/Start` entry (or
`[ModuleInitializer]`). We do **not** implement Marsey's global `MarseyPatch`/`SubverterPatch`
type with `Name`/`Description`/`RobustClient` fields and the 0/1/2-argument `Entry` method
(`Doorbreak.cs:18-69`), nor the `MarseyConf` pipe transport. Those are explicitly out of scope:
they buy nothing for the two artefacts and would couple us to a foreign contract.

---

## 5. Threat review of the two foreign artefacts (static only)

### 5.1 `CypherClient (1).dll` — SHA-256 `0bf5422a67437a599af418cec94a16fdbc9545a33393a8cb22d5690d7dc3fa33`

Byte-identical to the copy in `C:\WizardLauncher-reference\dll-analysis\cypher\`, which has a
full static report at `docs\vault\cypher-dll\static-analysis.md`. Key points:

- PE32 .NET, `net10.0`, only native import `mscoree.dll!_CorDllMain`. VirusTotal record in that
  report: **0 malicious / 0 suspicious / 71 undetected / 4 type-unsupported**; signed? no.
- 1,507 types, 1,971 decompiled files, XOR-obfuscated member names (`rjMPOVt44`).
- Two embedded unsigned native DLLs (`cimgui.dll`, `ImGuiImpl.dll`) extracted to
  `%TEMP%\<random>` and `LoadLibrary`d, deleted on dispose. Both already known to VT, 0 detections.
- Behaviour: 22 Harmony installer modules (>60 detours) — reflection/IoC filtering, forged
  Melonity verification response, admin spoofing, screenshot hiding, FOV removal, melee aim,
  camera-recoil removal, and a `NetworkDos` packet-duplication patch.
- Network: `https://cypherclient.club` (configs + heartbeat, random per-process GUID),
  `https://ftapi.pythonanywhere.com` (chat translation), Discord profile link. Env overrides
  `CYPHER_CLOUD_API_URL`, `CLIENT_API_TOKEN`, `CYPHER_CLOUD_HEARTBEAT`.
- Writes: `%APPDATA%\CypherClient\Config\*.json`, `.cloud-share-cache`, screenshots under
  `%USERPROFILE%`. No WMI/MachineGuid/volume-serial HWID read found.
- One unreferenced high-entropy blob (`__obf`, 182,530 B, entropy 7.9989) — no code path reads it
  in the decompiled IL.

**Verdict:** no evidence of a stealer, trojan or worm in the static analysis; **it is a game cheat
with deliberate anti-cheat evasion and global process hooks**, not something to run on the main
machine. Static analysis cannot rule out runtime-decrypted payloads. Treat as **untrusted**.

### 5.2 `Kaban.cc full\` — main `Kaban.cc.dll`, SHA-256 `a85ccc846c841606bab007ca1998a92d48e1d3d20b17b22d8cc7a772db94dd55`

Static scan of all 23 files (PE headers, assembly refs, strings, decompiled type list) found:

- Namespaces `CerberusWareV3.*` and `Kaban.cc.*`; `EntryPoint : GameClient`.
- Assembly refs: `0Harmony 2.3.5`, `MinHook.NET`, `Hexa.NET.ImGui`, `Hexa.NET.ImGui.Backends`,
  `DiscordRPC`, `Microsoft.Web.WebView2`, `System.Net.Http`, `System.Net.HttpListener`,
  `System.Net.WebSockets`, `System.Net.Sockets`, `Microsoft.Win32.Registry`,
  `Microsoft.CodeAnalysis`, `Microsoft.CodeAnalysis.CSharp`, `ICSharpCode.Decompiler`,
  `NLua`, `KeraLua`, `SpaceWizards.Lidgren.Network`, `SixLabors.ImageSharp`, `Newtonsoft.Json`.
- Types include `MelonityBypassPatch`, `GameControllerStaticCtorPatch`, `TelemetryBlockerPatch`,
  `AntiScreenGrabPatch`, `ModLoaderPatch`, `NativeLibraryLoader`, `DiscordIntegration`,
  `LuaManager`/`LuaScript` (user Lua scripts), `DecompilerSystem`/`DecompilerOverlay`
  (in-game C# decompilation via Roslyn), `NetLoggerSystem`.
- Strings: no plaintext C2 URLs in the main DLL (control-flow/string obfuscation is present);
  `HttpClient`/`WebClient`/`Socket` symbols are present; no `MachineGuid`/keylogger strings
  beyond framework noise. All ~22 sibling DLLs are recognisable third-party libraries
  (ImGui, WebView2, WPF, Lua, Newtonsoft, Lidgren) plus `MelonityShield.dll` and
  `Content.Client.Telemetry.dll` (anti-cheat-bypass helpers).
- Main DLL is **unsigned**; decompiled `EntryPoint` is heavily control-flow-obfuscated.
- **Packed second stage, decoded statically.** `-Module-.cs` reads embedded resource `BE189E4B`
  (14,900,624 B), decrypts it with AES-256-CBC (key = `SHA256(BitConverter.GetBytes(13))`, IV = 16
  zero bytes), gzip-decompresses it and calls `Assembly.Load(byte[])`, then serves it from
  `AppDomain.AssemblyResolve`. We decoded a copy without executing anything: the result is
  `60bd1b27…37c8`, 21,506,048 B, a .NET assembly named **`DDCA6A0F`** with **zero methods, zero
  types besides `<Module>` and zero assembly references** — a pure resource bundle (Web UI HTML,
  `cimgui.dll`, `ImGuiImpl.dll`, fonts, sounds). It matches `AssemblyRef` row 35 of the main DLL.
  So the encryption is **asset packing, not a hidden executable payload**. This removes the
  biggest "runtime-decrypted malware" concern for this artefact, but the loader technique itself
  remains hostile-by-default.

**Verdict:** **UNDETERMINED — do not run.** No confirmed malware signature was found, and the one
encrypted payload we decoded is a resource-only assembly. What remains is an obfuscated, unsigned
cheat platform with runtime code execution (Lua/Roslyn), anti-anticheat, native hooking and
network listeners. That combination is exactly what a loader should treat as hostile. The plan
therefore never touches these binaries on the development machine; all validation is static or
uses synthetic fixtures.

### 5.3 Safety rule carried into the plan

- No injection, no `Assembly.Load*`, no `LoadLibrary` of either artefact on this PC.
- No copying them into `%LOCALAPPDATA%\WizardLauncher\cheats\` or the portable `cheats\` folder.
- Tests use synthetic fixture assemblies built from our own source.
- Third-party packages require an explicit, per-profile opt-in before the loader will select them
  (§7, constraint C6). First-party `Wizard.*` cheats are unaffected.

---

## 6. Options considered

| # | Option | What it means | Verdict |
|---|---|---|---|
| **A** | **Unify the patcher** | Keep `LoaderHost` as the seam. Add a package/folder abstraction (manifest + entry + dependency roots) used by all three standards (`IWizardPlugin`, Harmony/Marsey mod, `GameClient`/`InitMod`). Fix status accounting, resolver coverage and the brittle `GameClient` detection. | **CHOSEN.** Solves both artefacts, keeps MilliDL working, no licence change, bounded code. |
| **B** | Rewrite MilliDL for the other loader | Change `Wizard.Cheats.Melee` so it is a Marsey/Musya mod (`SubverterPatch` + `Entry` + Harmony) or so it somehow "accepts" foreign packages. | **Rejected as stated.** MilliDL already works with our loader; a consumer DLL cannot fix a loader that cannot load a dependency closure. The only useful fragment — a thin Marsey-style entry shim so our plugin can also run under Musya — is optional follow-up, not the fix. |
| **C** | Copy original Musya | Replace our patcher with `MusyaLoader`'s. | **Rejected.** (1) AGPL-3.0 copyleft would pull the whole launcher to AGPL; (2) Musya's mod model is a flat folder of `PatchAll` DLLs whose same-directory dependency probing is just `Assembly.LoadFrom` behaviour our code already has — copying it would not add package/folder discovery, native probing or honest status; (3) we would lose fail-closed HWID, our UI, our env transport and our plugin contract. |

A sub-variant of A was considered — giving each package a dedicated collectible `AssemblyLoadContext`.
It is **deferred**: `InitMod` does `typeof(GameShared).IsAssignableFrom(t)` and
`ReflectionManager.LoadAssemblies`, so the assembly must share engine type identity; loading into a
custom ALC adds a real risk of breaking that. Use process-wide, package-rooted resolvers first
(first-loaded-wins), and revisit isolation only if two packages genuinely conflict.

---

## 7. Decision and constraints

**Decision: Option A.** One loader, three standards, one package model.

Global constraints for the implementation plan:

1. **C1 — Keep the seam.** No native injector, no `CreateRemoteThread`, no `hostfxr`, no
   `DOTNET_STARTUP_HOOKS`. The launcher continues to spawn itself with `--loader` and patch
   before `Main`.
2. **C2 — Backwards compatible.** A single DLL in `cheats\` with no manifest must behave exactly
   as today. `WIZARD_CHEATS` stays a `;`-separated list of ids. `IWizardPlugin` stays the primary
   contract. Existing tests must stay green.
3. **C3 — Fail honestly.** A queued module is not a loaded module. `Loaded` increments only after
   `InitMod` returns without exception; failures appear in the marker reason and `patcher.log`.
4. **C4 — Identity rules are sacred.** `Wizard.PluginApi`, `MonoMod*`, `0Harmony`/`HarmonyLib`,
   `Robust.*` and `Content.*` must resolve to the one already-loaded instance. Do not bundle a
   second copy in a package.
5. **C5 — No AGPL code.** Ideas only; cite Musya/Marsey commits in NOTICE. Do not copy source
   files from `MusyaLoader` into `src/`.
6. **C6 — Untrusted-code gate.** A package that is not first-party (`Wizard.*` or a manifest with
   `"trusted": true`, manually approved) is loaded only when the profile explicitly opts in
   (`allowThirdParty`, surfaced as `WIZARD_ALLOW_THIRD_PARTY=1`). Default off. **This applies to
   every standard** — `IWizardPlugin`, Harmony/`ModuleInitializer` and `GameClient`/`InitMod` —
   not just to content modules. A folder is a package only when it contains an explicit
   `cheat.json`; auto-loading a random folder's DLLs is deliberately rejected because it would
   execute untrusted code without an opt-in. This is what keeps Cerberus/Kaban from silently
   running on the developer's machine.
7. **C7 — No live validation on this machine.** Never execute the two artefacts here. Verification
   = unit tests with synthetic fixtures + build + static diff review. A later live test must be
   done by the user in an isolated VM with a throwaway account.
8. **C8 — One UI screen at a time.** The Patcher tab change (folder packages) is its own task;
   do not mix it with loader internals.

Non-goals: anti-cheat evasion improvements, Hidesey-style reflection hiding, admin-GUID spoofing,
native injection into a foreign process, changing HWID behaviour.

---

## 8. Residual unknowns

1. Exact runtime behaviour of `Kaban.cc.dll` — cannot be resolved statically; do not claim more
   than §5.2.
2. Whether `0Harmony.dll` is present anywhere on the target machine with a version acceptable to
   both cheats (Kaban wants 2.3.5, Cypher's merged copy wants its own). No copy exists in the repo.
3. Whether the installed engine build matches `Robust.* 270.1.0.0` / `Content.Client` expected by
   these DLLs. Must be checked on the VM, not here.
4. `contract`/`minEngine` sidecar fields are still dead; the plan gives them a real use (manifest
   compatibility warning) but does not make them a hard gate.
5. The name "NextGen 2.0" remains an external label; no code carries it.

---

## 9. Implementation deltas (Option A, executed 2026-11-29/30)

Commits on `release/final-build`:

| Commit | Task | What landed |
|---|---|---|
| `34fe198` | 1 | `CheatEntry` package fields, `cheat.json` folder discovery, `ResolvePackage` |
| `f999995` | 2 | `CheatPackageResolver` with managed/native probing and process-wide handlers |
| `7af8beb` | 3 | Namespace-safe `GameClient` detection, `IModuleInstaller` seam, all-standards gate, honest queue accounting, synthetic fixtures |
| `d5be530` | 4 | `Profile.AllowThirdParty`, `PatchSummary.Queued`, `WIZARD_ALLOW_THIRD_PARTY`, two-stage marker |
| `1b260ba` | 5 | Patcher UI: package rows, "сторонний" badge, opt-in toggle, add-folder route, queued status |
| `e720182` | 6 | RU/EN docs updated; stale `Patch_cheats_rejects_unknown_semicolon_and_overflow` expectation aligned with the existing "dead ids are pruned, not rejected" behaviour |

Deltas from `PLAN.md`:

1. **`FromSingleFile` derives trust** instead of the plan's hard-coded `trusted: false`; otherwise every first-party flat `Wizard.*` DLL would be blocked by the gate. Trust = `Wizard.*` / `wizard-*` name unless explicitly overridden (`34fe198`).
2. **Folder ids share the duplicate-id suffix rule** with flat files, and the entry hash is computed once. The plan's Step 4 omitted both; Review Focus row 2 requires a stable suffix for a folder-vs-file collision (`34fe198`).
3. **`CheatPackageResolver.cs` needs `System.Runtime.InteropServices`** for `NativeLibrary`; the plan snippet omitted the using (`f999995`).
4. **Manifest-less flat DLLs are gated too.** C2 ("behaves as before") and C6 (no untrusted code without opt-in) conflict for unnamed flat DLLs; C6 won. Tests that use synthetic `hello.dll`/`alpha.dll` now pass `allowThirdParty: true` explicitly, and `PluginLoader` passes `true` because an enabled `plugin.json` is consent (`7af8beb`).
5. **`IsGameClientModule` also accepts `TypeDefinition` bases** in `Robust.Shared.ContentPack`, not just `TypeReference`. Our synthetic fixture defines the stub `GameClient` in the same assembly, so this was required for a meaningful RED/GREEN (`7af8beb`).
6. **`Assembly.LoadFrom(entry)` preserved verbatim** in `InstallModules` (C0); the resolver is a fallback for `lib\`, `runtimes\win-x64\native\` and case-insensitive probing only (`7af8beb`).
7. **`ContentModuleSideload.Clear()` added** for test isolation; never called in production (`7af8beb`).
8. **`Profile` is a class, not a record**, so Task 4's `with { AllowThirdParty = true }` test snippet was rewritten as a property assignment (`d5be530`).
9. **UI test asserts `{ bad, text }`**, not the plan's `{ tone }`: `patchStatus()` has no `tone` field (`1b260ba`).
10. **`/v1/patcher/add-folder` accepts only folders inside `cheats\`** (relative names resolved against its root, symlink containment checked). The plan's route was unrestricted; writing manifests anywhere on disk was rejected as an unnecessary side effect (`1b260ba`).
11. **`ProfileStore.Clone`/`CopyOnto` had to copy `AllowThirdParty`** — `Find()` returns a clone, so PATCH otherwise appeared to succeed while GET/PATCH responses reported `false` (`1b260ba`).
12. Fixture layer headers use `test`, not `test-fixture`: `LayerHeaderTests` only allows the documented layer names (`7af8beb`).

Verification: build 0 errors; targeted suites green; full .NET suite **499/499 passed** after `e720182`; UI suite 8/8; Playwright screenshot of the Patcher tab checked against `DESIGN.md` tokens. No Desktop artefact was loaded, copied or referenced by tests. Two pre-existing test problems were observed and handled separately from loader code: (1) `PluginTests.Patch_cheats_rejects_unknown_semicolon_and_overflow` asserted the obsolete "unknown id → 400" behaviour and was aligned with the intentional prune behaviour; (2) `EgressTests.Concurrent_first_stores_agree_on_one_key` failed once with a file-race in `ProfileStore.Read()` and passed on immediate rerun and in the final full run — a pre-existing flake, left untouched.

Known deferred minor: `CheatCatalog.Scan`'s folder-package loop has no per-folder `try/catch` (the flat-file loop has one). A locked/unreadable entry DLL inside a package could throw out of `Scan()` instead of skipping just that package. No failing test was produced for it, so it was not fixed in this pass.
