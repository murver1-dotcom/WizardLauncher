# WizardLauncher

Custom Haskell-free C#/WinForms + WebView2 launcher for Space Station 14. Core value: several game windows on one PC, each with its own account, HWID and egress IP; a ban of one window must not touch the others.

## Stack

- .NET 10, WinForms host (`Wizard.Launcher.App`), `Wizard.Launcher.Core`, `Wizard.PluginApi`
- Tests: xUnit in `tests/Wizard.Launcher.Tests`
- UI: `wwwroot` (design already transferred, backend wiring is the current work)

## Laws

- `AGENTS.md` — project rules (reference-first, one screen per request, commit per working step)
- `PLAN.md` — master plan, 140 answered questions; do not re-plan it
- `docs/roadmap.md` — stage list M1..M6
- `DESIGN.md` — styling source of truth

## Current milestone

M1 / M1a: identity isolation. HWID is spoofed on every launch, unique per profile, and the real HWID can never reach a server. IP isolation follows in a separate phase.
