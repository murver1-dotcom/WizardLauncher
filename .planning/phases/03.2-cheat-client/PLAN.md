# 03.2 — Own cheat client: architecture

> Planning artifact. No code in this phase until approved.
> Evidence: `docs/vault/cypher-dll/static-analysis.md`, `docs/vault/cypher-dll/musya-patcher.md`.

**Goal:** our own client-side module set that attaches to a running SS14 client, draws an ESP outline and
auto-attacks a target the player picked with the middle mouse button, driven from a GUI that lives in the
launcher instead of inside the game.

**Architecture:** the loader process loads the engine and our modules in-process (shipping path); a
separate native injector attaches the same modules to a normally-launched client for local testing. The
modules are MonoMod detours + an ESP overlay; the menu is a launcher WebView2 panel speaking to the
module over a named pipe. In-game we only add what has to be in-world: outlines, hit markers, and two
right-click verbs.

**Stack:** .NET 10, `MonoMod.RuntimeDetour`, engine `Overlay` API, named pipes, our existing `LoaderHost`.

## Global constraints

1. No Cypher or Musya code is copied. ArabicaCliento (GPL-3.0) and RobustoClient (GPL-3.0) are read for
   mechanism only; if we copy anything verbatim, the whole client goes GPL.
2. `LoaderHost` stays the shipping seam; the injector is a development tool, never a runtime dependency.
3. Nothing is written into the game directory.
4. The game process must survive every stage: a missing seam disables a feature, it does not throw.
5. `DESIGN.md` governs the launcher panel.

## What the engine already gives us (facts)

- `Content.Client/Weapons/Melee/MeleeWeaponSystem.cs:207-222` — `ClientLightAttack` bails out when
  `(attackerPos - mousePos).Length() > meleeComponent.Range`, then resolves the target with
  `GameplayStateBase.GetClickedEntity(mousePos)` and raises `LightAttackEvent(target, weapon, coords)`.
  **The only client-side gate is the cursor being in range.**
- `Content.Shared/Weapons/Melee/SharedMeleeWeaponSystem.cs:389-400` — server and client share
  `AttemptAttack`: it rejects on `weapon.NextAttack > curTime`, then `Blocker.CanAttack`.
  `NextAttack` is advanced by `1 / GetAttackRate(...)` (`:436-449`), so firing when `NextAttack <= CurTime`
  is exactly the weapon's own cadence.
- `Content.Shared/Weapons/Melee/SharedMeleeWeaponSystem.cs:490-497` → `DoLightAttack` re-checks
  `InRange(user, target, component.Range)` → `Interaction.InRangeUnobstructed`. Range and line of sight
  are the real server constraints; the arc is not checked for light attacks
  (`Content.Server/Weapons/Melee/MeleeWeaponSystem.cs:50-54` — "TODO: Check arc").
- `MeleeWeaponComponent` fields that matter: `Range` (default 1.5), `AttackRate` (default 1), `NextAttack`,
  `Angle`, `Attacking`.
- `Content.Client/Verbs/VerbSystem.cs:176` `GetVerbs(...)`; a client system can add entries by
  `SubscribeLocalEvent<GetVerbsEvent<Verb>>` and pushing a `Verb { Text, Category, Act }`
  (pattern: `Content.Client/Sprite/ContentSpriteSystem.cs:39,112-125`).
- `Robust.Shared/Enums/OverlaySpaces.cs` — `WorldSpace` is drawn "above entities, lighting, and FOV",
  i.e. an ESP overlay there is not occluded by walls.
- `Robust.Client/Graphics/Clyde/Clyde.LightRendering.cs:276` `DrawOcclusionDepth` builds the light
  occlusion depth map; skipping it removes FOV shadowing (this is what Cypher and Arabica both do).

## Prior art and what each one proves

| Project | Attach | Menu | Melee aim | Verdict |
|---|---|---|---|---|
| CypherClient | content module (`GameClient`), Harmony | ImGui over `wglSwapBuffers` | `ClientLightAttack` prefix, substitutes `mousePos` | works, but ships 2 native DLLs and a temp-dir drop |
| Musya/Marsey | loader owns the process, `PatchAll` over a mods folder | engine XAML | — | cleanest attach, no injector at all |
| ArabicaCliento | MarseyLoader mod | XAML `CheatMenuWindow` | `ClientHeavyAttack` prefix, substitutes `coordinates` | open source, simplest aim, no ESP outline |
| RobustoClient | MarseyLoader mod | ClickGui | — | same shape as Arabica, more features |

Every public SS14 cheat is a loader mod. Nobody ships an injector. That is the strongest argument for
keeping `LoaderHost` as the shipping path and treating an injector as a test harness.

## Approaches

### Attach

- **A1. Loader-host in-process** (our existing `LoaderHost` + `PluginLoader`): zero injection surface, ships today.
- **A2. Native injector**: `CreateRemoteThread` + `LoadLibraryW` of a shim that calls
  `hostfxr_initialize_for_runtime_config` on the already-running runtime and `hdt_load_assembly`
  (Microsoft: an existing compatible runtime is reused). Realistic attach test, ~200 lines of C.
- **A3. `DOTNET_STARTUP_HOOKS`**: env var, `StartupHook.Initialize()` runs before `Main`. No injector, but
  the cheat starts before the engine exists, so it can only queue work.

**Decision: A1 is the product and gets the UI; A3 removes injector rebuilds from the daily loop; A2 covers
the case where the client was started by someone else.** The Patcher tab drives A1, because from the
launcher's point of view "inject" means "load this DLL into the process we just started, before `Main`".

### Menu

- **G1. ImGui in-game** — rich, but a foreign look and two unsigned natives in `%TEMP%`.
- **G2. Engine XAML window in-game** — looks native, still overlays the game.
- **G3. Launcher panel over a pipe** — nothing foreign is drawn in-game; full `DESIGN.md` control; cost is
  an alt-tab to change a setting.
- **G4. G3 + minimal in-game bits** — panel in the launcher, plus outlines and RMB verbs in the game.

**Decision: G4**, which is what was asked. Transport is a named pipe with a per-session name (Musya
precedent: `Marsey/IPC/Server.cs:15-22`), not the loopback HTTP port — a pipe needs no port and no CORS.

### Melee aim

- **M1. Patch `ClientLightAttack`, substitute `mousePos`** — Cypher's shape; the engine then resolves the
  target itself.
- **M2. Patch `ClientHeavyAttack`, substitute `coordinates`** — Arabica's shape; arc swing, slower.
- **M3. Own loop raising `LightAttackEvent` directly** — full control, but we re-implement the gates.

**Decision: M1 + own loop.** Patch only to lift the cursor-range gate, then drive the attack ourselves,
gated on `NextAttack`, `CombatMode`, distance and `InRangeUnobstructed`. M2 stays as a fallback for
weapons where the light path is blocked by `CombatModeCanHandInteract`.

## Behaviour contract (from the request)

1. MMB on a player selects him as target and he gets a coloured outline.
2. Our MMB handler runs **before** whatever the game has bound to that button, and the vanilla action still
   runs afterwards — the cheat takes priority, it does not swallow the input.
3. While a target is selected and the player is inside the current weapon's `Range`, LMB attacks fire
   automatically at the weapon's own rate.
4. Everything is read from the weapon actually in hand: `Range` and the cadence encoded in `NextAttack`
   come from that weapon and its attack-rate modifiers. No invented reach, no invented speed — legit.
5. Every attack lands: the target is re-resolved each swing and the swing is skipped when range or line of
   sight is lost, never fired blind.
6. MMB again on the same target clears it; a new MMB elsewhere replaces it.
7. RMB on a player offers `Захватить цель` and `Статистика` in the existing verb menu.

## Patcher tab (the injector surface)

Lives in the existing `Патчер` tab, in place of the current single "Скрытие патчей" row.

Row layout: a picker field with a dropdown arrow → `Открыть папку` → `Инжект` toggle.
Under it: file size, version, short SHA-256, an "unsigned" note, and a four-line explanation.

Rules:

- The picker lists every `.dll` in `%LOCALAPPDATA%\WizardLauncher\cheats`, by file name.
- The toggle enables the selected file; several files may be enabled at once and are injected in a stable
  order. Disabled files stay in the folder and stay listed.
- The folder is created on first open; the button reveals it in Explorer.
- Enabling while a session runs is honest: the tab says "применится при следующем запуске".
- A file that fails to load is logged by name and skipped; the game still starts.

The help block, verbatim, because the mechanism is not obvious:

```
1. Лаунчер запускает игру и загружает движок в свой процесс.
2. До Main каждый включённый DLL грузится в отдельный контекст.
3. DLL ставит свои хуки и возвращает управление — игра стартует как обычно.
4. DLL, который упал, пишется в лог и пропускается; игра всё равно запускается.
```

## Module map

| Project | Responsibility |
|---|---|
| `src/Wizard.Client.Contracts/` | seam ids, feature flags, pipe message types, log contract |
| `src/Wizard.Client.Hooks/` | MonoMod detours: light attack, occlusion, verbs |
| `src/Wizard.Client.World/` | target store, entity resolution, range/LOS checks |
| `src/Wizard.Client.Render/` | ESP overlay: outline, box, distance, hit marker |
| `src/Wizard.Client.Bridge/` | named-pipe server, settings apply/read-back |
| `src/Wizard.Client.Module/` | the cheat itself: `IWizardPlugin` implementation, ordered hook list |
| `src/Wizard.Launcher.Core/` | `CheatCatalog`, `CheatLoader`, `ClientBridge`, patcher endpoints |
| `src/Wizard.Injector/` | native shim + C# host that attaches by PID (dev tool) |
| `LoaderHost` (existing) | shipping attach, passes the session pipe name, owns teardown |

## Stages

| Stage | Plan file | Deliverable |
|---|---|---|
| 1 | `03.2-01-PLAN.md` | Patcher tab, cheat folder, catalogue, tolerant in-process loader |
| 2 | `03.2-02-PLAN.md` | external attach: `hostfxr` shim, PID injector, startup hook |
| 3 | `03.2-03-PLAN.md` | overlay host, pipe bridge, cheat section in the launcher |
| 4 | `03.2-04-PLAN.md` | ESP: entity query, box/name/distance, occlusion toggle |
| 5 | `03.2-05-PLAN.md` | MMB target pick + auto light attack at weapon rate |
| 6 | `03.2-06-PLAN.md` | RMB verbs: capture target, stats; hit marker |
| 7 | `03.2-07-PLAN.md` | stealth pass, screenshot suppression, loader-host teardown |

## Review focus

- Attack loop must not fire while the weapon is `Attacking` or on cooldown, or the server drops swings and
  the animation stutters.
- Range is re-checked every swing: a target that walked out of reach must not keep taking hits.
- `InRangeUnobstructed` is checked client-side before firing; a swing through a wall is the visible bug.
- MMB is also the default `UseSecondary`-adjacent input — selection must not eat normal middle-click use.
- ESP must survive a round restart (entities recycled), and must not hold stale `EntityUid`s.
- Pipe must reconnect after the launcher restarts; a dead pipe must not block the game thread.

## Unknowns

- Whether `ClientLightAttack` can be patched without breaking `CombatModeCanHandInteract` hand-interaction
  for doors/items — decided in Stage 4 by test, fallback M2.
- Whether MMB conflicts with the engine's own middle-click handling on the target server.
- Whether the server re-checks `Attacking` state (it does not appear to) — rate limit is the only throttle.
