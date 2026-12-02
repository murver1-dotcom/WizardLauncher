---
phase: P0-layer-header
fixed_at: 2026-11-08T02:40:00Z
review_path: .planning/phases/p0-layer-header/REVIEW.md
iteration: 1
findings_in_scope: 21
fixed: 21
skipped: 0
status: all_fixed
---

# Phase P0: Code Review Fix Report

**Fixed at:** 2026-11-08T02:40:00Z
**Source review:** `.planning/phases/p0-layer-header/REVIEW.md`
**Iteration:** 1

**Summary:**
- Findings in scope: 21
- Fixed: 21
- Skipped: 0

Every commit below was followed by `dotnet build Wizard.Launcher.slnx --no-incremental` (0 errors, 2 pre-existing nullable warnings, unchanged) and `dotnet test Wizard.Launcher.slnx` (all green, 254 → 255). `node docs/framer/check.mjs` is green.

## Fixed Issues

### CR-01: The Graphify index predates the whole phase

**Files modified:** `docs/vault/map.md`
**Commit:** `f85e5d2`
**Applied fix:** Pushed `plan/master-execution` to `origin` (new branch; PR #1 untouched, nothing merged). The push does not trigger a reindex — `commitSha` stayed `10e147b` and `buildId` unchanged — and the MCP server exposes no reindex tool. Re-ran `graphify_rank_files` for all seven layers plus the "loads cheats and plugins" probe: seeding is symbol-driven (`DirectoryBackend`, `CloneProxy`, …), so top hits carry the wrong layer or none, `.opencode` scripts dominate, and `CheatLoader.cs` does not rank first for its own probe. Recorded the measurement table, what the graph consumes (symbol labels, import/call edges, test links) and what it does not (line-1 comments, `_layer`, front matter), and the consequence: layer lookup is a `grep '^// layer: <layer>'`, ranking is a symbol probe, and the header gate — not the graph — keeps the convention honest.

### CR-02: `node --check` fails on 7 of 8 framer files

**Files modified:** `docs/framer/check.mjs`, `PLAN.md`
**Commit:** `e7dde0a`
**Applied fix:** Added the reviewer's `node:vm` checker (each file compiled as an async function body) and changed the 0.6 verify line to `node docs/framer/check.mjs`. Verified positive (exit 0 on the eight current files) and negative (exit 1 on a deliberate `const x = ;`).

### WR-01: `Sessions.cs` header omitted the egress policy

**Files modified:** `src/Wizard.Launcher.Core/Sessions.cs`
**Commit:** `dcab769`
**Applied fix:** Header now names the lifecycle and the egress policy (raise the exit, build the env, watch and tear down) plus `SessionManager` and its teardown helpers.

### WR-02: Dead-code marker on 1 of 5 doomed files

**Files modified:** `HwidSwap.cs`, `HwidRegistry.cs`, `WireguardTunnel.cs`, `WireguardConfig.cs`
**Commit:** `dca4b47`
**Applied fix:** Appended `(dead code until 9.2)` to all four, matching `TunnelRelay.cs`.

### WR-03: The Python shebang was inert

**Files modified:** `tools/poc/socks5-udp-test.py`, `docs/vault/map.md`
**Commit:** `acdd2d8`
**Applied fix:** `#!` back on line 1, header on line 2. Added a "Формат заголовка слоя" note recording both exceptions where the header cannot be line 1 (shebang scripts, `DESIGN.md` front matter). Verified `python tools/poc/socks5-udp-test.py --help` still works.

### WR-04: `DropWebView2Wpf` duplicated verbatim

**Files modified:** `Directory.Build.targets` (new), `tests/…/Wizard.Launcher.Tests.csproj`, `src/Wizard.Launcher.App/Wizard.Launcher.App.csproj`
**Commit:** `8f15ee6`
**Applied fix:** Target moved to the repo root, guarded by `'$(UseWindowsForms)' == 'true' and '$(UseWPF)' != 'true'`; both copies deleted. Verified with `-t:DropWebView2Wpf -v d`: the target runs for the test project and is skipped for Core. Warning count stayed at the 2 pre-existing nullable warnings (four `MSB3277` appear without it).

### WR-05: Nothing enforced the header format

**Files modified:** `tests/Wizard.Launcher.Tests/LayerHeaderTests.cs` (new)
**Commit:** `09f609c`
**Applied fix:** Added `Every_source_file_has_a_layer_header` with the review's regex, extension list, `.opencode`/`bin`/`obj` exclusions and 400-line window; repo root found by walking up to `Wizard.Launcher.slnx`. Verified falsifiable by stripping a header (test failed and named the file). Suite: 254 → 255.

### IN-01: `samples/HelloPlugin/Hello.cs` had no header

**Files modified:** `samples/HelloPlugin/Hello.cs`
**Commit:** `8e2be0e` (landed just before the gate, so the gate is green on arrival)
**Applied fix:** `// layer: game | responsibility: sample plugin that logs on load, used by the loader tests`.

### IN-03: `Hwid.cs` mis-described its contents

**Files modified:** `src/Wizard.Launcher.Core/Hwid.cs`
**Commit:** `7c5c5b2`
**Applied fix:** "generates a random 64-hex HWID, unique-retries and hex conversion".

### IN-09: `07-fixes.js` labelled an artboard it does not create

**Files modified:** `docs/framer/07-fixes.js`
**Commit:** `f8217b9`
**Applied fix:** "follow-up fixes to artboards 02, 04 and 06 (widths, sliders, plugins block, rules height)".

### IN-13: `Favorites.cs` restated its file name

**Files modified:** `src/Wizard.Launcher.Core/Favorites.cs`
**Commit:** `501831c`
**Applied fix:** Names the machine-wide scope outside profiles, the lock, the atomic tmp write and the corrupt-file fallback.

### IN-14: `Servers.cs` omitted the JSON readers

**Files modified:** `src/Wizard.Launcher.Core/Servers.cs`
**Commit:** `e3c8a35`
**Applied fix:** Header now names `ReadHub`/`ReadInfo`/`FindEngine`/`ReadTags` and the foreign-JSON trust boundary alongside `ServerListMerge` and `HubUrl`.

### IN-04: `HostTests` asserted something unfalsifiable

**Files modified:** `tests/Wizard.Launcher.Tests/HostTests.cs`
**Commit:** `b8e8d84`
**Applied fix:** Dropped `Assert.NotNull(typeof(Program))`; added `Assert.True(typeof(MainForm).IsSubclassOf(typeof(Form)))`; comment records that `Program.Main` must become `internal` for P5.

### IN-05: csproj comment overstated `InternalsVisibleTo`

**Files modified:** `tests/…/Wizard.Launcher.Tests.csproj`
**Commit:** `205659e`
**Applied fix:** Comment now says only `Program` and `MainForm` come from the grant and `LauncherOptions` is public.

### IN-06: The suite is now Windows-only

**Files modified:** `AGENTS.md`
**Commit:** `60223bc`
**Applied fix:** Stack section states the suite targets `net10.0-windows` and only builds and runs on Windows.

### IN-02, IN-07, IN-10, IN-11, IN-12: record-only

**Files modified:** `docs/vault/map.md`
**Commit:** `9047a23` (IN-12 landed earlier in `acdd2d8`)
**Applied fix:** Recorded as accepted: `AssemblyInfo.cs` stays `backend` as the least-wrong bucket; `networks.json`'s `_layer` ships to the browser and needs a parser special case; a comment before the doctype is quirks-safe but text before it would break the `height: 100%` shell; the App reference copies host artefacts into the test output, harmless because every test passes an explicit `DataDirectory`; `DESIGN.md` keeps front matter first.

### IN-08: em-dash churn in the framer prose

**Files modified:** `docs/framer/01-home.js` … `07-fixes.js`
**Commit:** `8188d4a`
**Applied fix:** Prose comments reverted to their original em dash; the headers keep the ASCII separator the gate regexes.

---

_Fixed: 2026-11-08T02:40:00Z_
_Fixer: the agent (gsd-code-fixer)_
_Iteration: 1_
