# State

- Position: 03.2 in progress — 01 (patcher tab + cheat loader) done; next is 02 (external attach)
- Branch: `cursor/account-cards-038c` (pushed)
- Last verified: build 0 errors, tests 99/99, live two-window ban passed (`docs/vault/egress.md`)
- Plan: `.planning/phases/03.2-cheat-client/` (PLAN.md + 6 plans); research in `docs/vault/cypher-dll/`
- After 03.2: phase 04 patcher backend

## 03.2 decisions taken

- Patcher tab is the injector surface: picker with arrow, `Открыть папку`, `Инжект` toggle; folder `%LOCALAPPDATA%\WizardLauncher\cheats`
- Injection is in-process through the existing `PluginLoader` path, before `Main`; the PID injector is a dev tool only
- Menu: launcher section over a named pipe; in-game only outlines, hit marker and two RMB verbs
- MMB: our binding first (`Priority = 1000`), vanilla action still runs afterwards
- Melee: detour on `ClientLightAttack` substituting the cursor, own loop gated on `NextAttack`/range/LOS, all values from the held weapon
- No native binaries shipped: ESP is an engine `Overlay`, so there is no `%TEMP%` extraction footprint
