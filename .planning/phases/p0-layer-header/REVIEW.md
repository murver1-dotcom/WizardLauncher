---
phase: P0-layer-header
reviewed: 2026-11-08T01:50:28Z
depth: deep
files_reviewed: 73
files_reviewed_list:
  - DESIGN.md
  - docs/design.md
  - docs/framer/01-home.js
  - docs/framer/02-servers.js
  - docs/framer/03-accounts.js
  - docs/framer/04-screens.js
  - docs/framer/05-overlays.js
  - docs/framer/06-rules.js
  - docs/framer/07-fixes.js
  - docs/framer/helpers.js
  - docs/vault/shots/0.4-layers-home.png
  - src/Wizard.Launcher.App/MainForm.cs
  - src/Wizard.Launcher.App/Program.cs
  - src/Wizard.Launcher.App/Wizard.Launcher.App.csproj
  - src/Wizard.Launcher.App/wwwroot/app.css
  - src/Wizard.Launcher.App/wwwroot/app.js
  - src/Wizard.Launcher.App/wwwroot/chrome.css
  - src/Wizard.Launcher.App/wwwroot/field.js
  - src/Wizard.Launcher.App/wwwroot/index.html
  - src/Wizard.Launcher.App/wwwroot/networks.json
  - src/Wizard.Launcher.Core/ApiAuth.cs
  - src/Wizard.Launcher.Core/ApiError.cs
  - src/Wizard.Launcher.Core/AssemblyInfo.cs
  - src/Wizard.Launcher.Core/AuthClient.cs
  - src/Wizard.Launcher.Core/CheatCatalog.cs
  - src/Wizard.Launcher.Core/CheatLoader.cs
  - src/Wizard.Launcher.Core/Compatibility.cs
  - src/Wizard.Launcher.Core/ContentCache.cs
  - src/Wizard.Launcher.Core/EgressAddress.cs
  - src/Wizard.Launcher.Core/EgressPreflight.cs
  - src/Wizard.Launcher.Core/EgressProbe.cs
  - src/Wizard.Launcher.Core/EgressSignature.cs
  - src/Wizard.Launcher.Core/Favorites.cs
  - src/Wizard.Launcher.Core/GeoIp.cs
  - src/Wizard.Launcher.Core/Hwid.cs
  - src/Wizard.Launcher.Core/HwidPatch.cs
  - src/Wizard.Launcher.Core/HwidRegistry.cs
  - src/Wizard.Launcher.Core/HwidSwap.cs
  - src/Wizard.Launcher.Core/JsonOpts.cs
  - src/Wizard.Launcher.Core/KnownUrls.cs
  - src/Wizard.Launcher.Core/LaunchPlan.cs
  - src/Wizard.Launcher.Core/LauncherHost.cs
  - src/Wizard.Launcher.Core/LauncherServer.cs
  - src/Wizard.Launcher.Core/LoaderHost.cs
  - src/Wizard.Launcher.Core/Models.cs
  - src/Wizard.Launcher.Core/MvKeys.cs
  - src/Wizard.Launcher.Core/PluginLoader.cs
  - src/Wizard.Launcher.Core/ProfileStore.cs
  - src/Wizard.Launcher.Core/ProxyTester.cs
  - src/Wizard.Launcher.Core/SecretMask.cs
  - src/Wizard.Launcher.Core/Servers.cs
  - src/Wizard.Launcher.Core/Sessions.cs
  - src/Wizard.Launcher.Core/SingBoxRunner.cs
  - src/Wizard.Launcher.Core/Socks5Probe.cs
  - src/Wizard.Launcher.Core/TunnelRelay.cs
  - src/Wizard.Launcher.Core/UdpRelay.cs
  - src/Wizard.Launcher.Core/VpnLink.cs
  - src/Wizard.Launcher.Core/Windows.cs
  - src/Wizard.Launcher.Core/WireguardConfig.cs
  - src/Wizard.Launcher.Core/WireguardTunnel.cs
  - src/Wizard.PluginApi/IWizardPlugin.cs
  - tests/Wizard.Launcher.Tests/CheatCatalogTests.cs
  - tests/Wizard.Launcher.Tests/CheatLoaderTests.cs
  - tests/Wizard.Launcher.Tests/EgressTests.cs
  - tests/Wizard.Launcher.Tests/FavoritesTests.cs
  - tests/Wizard.Launcher.Tests/HostTests.cs
  - tests/Wizard.Launcher.Tests/LauncherTests.cs
  - tests/Wizard.Launcher.Tests/PluginTests.cs
  - tests/Wizard.Launcher.Tests/SingBoxExecutableCollection.cs
  - tests/Wizard.Launcher.Tests/TempStoreDump.cs
  - tests/Wizard.Launcher.Tests/Wizard.Launcher.Tests.csproj
  - tools/poc/hwid-probe.ps1
  - tools/poc/socks5-udp-test.py
findings:
  critical: 2
  warning: 5
  info: 14
  total: 21
status: issues_found
---

# Phase P0: Code Review Report

**Reviewed:** 2026-11-08T01:50:28Z
**Depth:** deep
**Files Reviewed:** 73
**Status:** issues_found

## Summary

The mechanical part of P0 is clean and complete: **every one of the 70 labellable files the plan enumerates in 0.1–0.6 carries a header** (the 71st, `cosmos.mp4`, is binary), the layer assignments are almost all correct, and the 0.0 project change is load-bearing rather than cosmetic — removing `DropWebView2Wpf` from the test project reproduces the MSB3277 `WindowsBase` 4.0-vs-5.0 conflict and breaks the plan's two-warning budget, so the workaround is necessary, not cargo-culted. Build is unchanged at 0 errors and the same two pre-existing nullable warnings; `dotnet test` is unaffected by the reference.

The two things the green build hides are the ones that matter:

1. **The graph was never rebuilt.** The Graphify index the phase exists to feed is at commit `10e147b`, 57 commits behind `HEAD`, older than the first header commit. A live `graphify_rank_files` for "backend" answers with `LoaderHost.cs` (a `game` file) plus a `.opencode` Python script, and `query_graph` for the proxy layer answers from symbol bodies with no layer data at all. None of 0.1–0.5's stated verify steps ("reindex, then layer query — files are found by their header and none is lost") has been performed, and the result is checkable.
2. **0.6's stated verify does not pass.** `node --check docs/framer/*.js` fails on 7 of 8 files. The files are correct — they are async exec bodies, so they are neither CJS (`await`/top-level `return` illegal) nor ESM (`return` illegal) — but the gate the plan wrote cannot pass as written, and that was not recorded.

Header quality is good on the whole: the responsibilities describe mechanisms, not file names (`Compatibility.cs` → `Ss14Uris`, `CheatLoader.cs` → "cheats and plugins … also holds CheatPaths", `Windows.cs` → "tiling plus P/Invoke"). `Sessions.cs` is the one that misses the file's real subject. The rest is polish: dead-code annotation applied to 1 of 5 doomed files, an inert shebang, a duplicated MSBuild target, and a couple of mislabelled/incomplete headers.

## Critical Issues

### CR-01: The Graphify index predates the whole phase — the deliverable does not exist

**File:** `src/Wizard.Launcher.Core/*.cs`, `src/Wizard.Launcher.App/wwwroot/*`, `tests/**`, `docs/framer/*` (all 70 header files); plan reference `PLAN.md:93,101,109,117,125,133`
**Issue:** Every 0.1–0.5 iteration names the same verification: *"reindex Graphify, then `graphify_rank_files` for 'backend' — files are found by their header and none is lost."* That verification was not run, and there is no artefact that the reindex happened. Evidence from the live graph:

- index `commitSha` is `10e147b` ("chore: checkpoint before deep debug pass"), `indexed_at 2026-11-08T00:41Z` — `git log 10e147b..HEAD` is **57 commits**, and `10e147b` is an ancestor of the diff base `42c9651`, so not one header is in the index.
- `graphify_rank_files(question: "backend layer files")` returns 4 files: `src/Wizard.Launcher.Core/LoaderHost.cs` (score 2.91, layer `game`), `.opencode/skills/ui-ux-pro-max/scripts/validate_data.py`, a `ui-styling` test, and `CheatLoader.cs` (0.28). The seeds are `DirectoryBackend`, `ZipBackend`, `IFileBackend` — i.e. it matched the substring "Backend" in *symbol names*, not the layer headers.
- `query_graph(question: "Which files belong to the proxy layer and what does each do?")` answers from test bodies and `ProfileStore.CloneProxy`; no file's layer is mentioned.

So the phase goal ("Graphify builds a graph by layer instead of a flat cloud") is currently unachieved, and there is no way for a later phase to tell a good header from a wrong one because nothing has ever read them.
**Fix:** Reindex at `HEAD`, then re-run and paste into the commit message (or `docs/vault/map.md`):

```bash
# for each of: backend proxy game frontend test design
# graphify_rank_files(question: "<layer> layer files") → every hit must carry that layer
# and: graphify_rank_files(question: "loads cheats and plugins") → CheatLoader.cs first
```

If the ranking turns out to be symbol-driven even after a reindex (likely — headers are comments, and `rank_files` seeds on symbols), say so explicitly and record that the graph does not consume line-1 comments; otherwise P0 buys a convention nothing reads.

### CR-02: `node --check docs/framer/*.js` — the only verify for 0.6 — fails on 7 of 8 files

**File:** `docs/framer/01-home.js:1`, `02-servers.js:1`, `03-accounts.js:1`, `04-screens.js:1`, `05-overlays.js:1`, `06-rules.js:1`, `07-fixes.js:1`
**Issue:** `PLAN.md:133` makes `node --check` over `docs/framer/*.js` the verification for 0.6. It fails, and the failure was neither fixed nor recorded. Observed:

```
01-home.js:149  SyntaxError: await is only valid in async functions and the top level bodies of modules
05-overlays.js:302  SyntaxError: missing ) after argument list
…
```

Only `helpers.js` passes. The cause is that these files are **Framer `exec` bodies** — wrapped in an async function before they run — so they end with a top-level `return { … }` and contain top-level `await`. Adding `docs/framer/package.json` with `{"type":"module"}` fixes the `await` errors and then immediately fails with `SyntaxError: Illegal return statement` (verified). Adding `<!-- -->` instead of `//` also fails there: `SyntaxError: HTML comments are not allowed in modules` (verified) — so deviation 4's *outcome* is right and the `//` form must be kept. Its stated *reason* is imprecise, though: the body is evaluated as a script, not a module, and HTML comments are legal in scripts — inside the wrapper below an `<!-- -->` header also parses (verified). `//` is still the correct choice for consistency with every other header in the repo and because it survives if these files are ever turned into modules.
**Fix:** Check them as async function bodies with a tiny wrapper script, e.g. `docs/framer/check.mjs` (tested: passes the current eight files, fails on a deliberate `const x = ;`):

```js
import { readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import vm from "node:vm";
let bad = 0;
for (const f of readdirSync("docs/framer").filter(n => n.endsWith(".js"))) {
  try { new vm.Script(`(async () => {\n${readFileSync(join("docs/framer", f), "utf8")}\n})()`); }
  catch (e) { bad++; console.error(`${f}: ${e.message}`); }
}
process.exit(bad ? 1 : 0);
```

and change `PLAN.md:133` to `node docs/framer/check.mjs`. Keep the `// layer:` form.

## Warnings

### WR-01: `Sessions.cs` header omits the file's largest subject — the egress policy

**File:** `src/Wizard.Launcher.Core/Sessions.cs:1`
**Issue:** The header is `session entities — LaunchProgress, ISessionRunner/RealSessionRunner, SessionTeardown, SessionManager`. `docs/vault/map.md:144` — which `PLAN.md:91` names as the reference for "the header must name the real thing" — lists this file as *"DTO прогресса, `ISessionRunner`, `RealSessionRunner`, `SessionTeardown`, `SessionManager` **и политика Egress**"*. The egress policy is the majority of the file and its most graph-worthy content: `IEgressTeardownProvider` (`:26`, undocumented), `TryStartEgressAsync`/`StartEgressCoreAsync` (`:224-311`), `EgressScope` (private, `:313`), `WatchTunnel`/`WatchRelay`/`AnnounceNoEgress` (`:424-498`). Enumerating four type names and dropping the one cross-cutting concern means a query like "where is the exit raised" will not find this file from its header.
**Fix:**
```csharp
// layer: backend | responsibility: session lifecycle and the egress policy — raise the exit, build the env, watch and tear down; plus SessionManager and its teardown helpers
```

### WR-02: Dead-code marker applied to 1 of the 5 files 9.2 deletes

**File:** `src/Wizard.Launcher.Core/HwidSwap.cs:1`, `HwidRegistry.cs:1`, `WireguardTunnel.cs:1`, `WireguardConfig.cs:1`
**Issue:** `TunnelRelay.cs:1` reads "… (dead code until 9.2)" — good, that is exactly what a graph should surface. The four other files `PLAN.md:488` deletes in the same iteration read as live code. Verified by grep across `src/` and `tests/`: `HwidSwap` and `HwidRegistry` have **zero** references outside their own file; `WireguardTunnel` likewise; `WireguardConfig` is referenced only by `LauncherTests.cs:1562-1571`. So the annotation is applied to the one file with a caller and withheld from the four without.
**Fix:** append ` (dead code until 9.2)` to those four headers, or drop the annotation everywhere and let 9.2 do it. Either way, be consistent.

### WR-03: The Python shebang is now inert

**File:** `tools/poc/socks5-udp-test.py:1-2`
**Issue:** Line 1 became the layer comment, pushing `#!/usr/bin/env python3` to line 2. A shebang is only honoured as the first two bytes of the file, so `./tools/poc/socks5-udp-test.py` now fails from Git Bash/WSL (`bash: … cannot execute: required file not found` or a shell syntax error) while `python tools/poc/socks5-udp-test.py` — the form `PLAN.md:53` uses — still works. The file advertises an interpreter it no longer gets.
**Fix:** put the header on line 2 and keep the shebang first, or add `# layer: …` after the shebang and note in the format doc that scripts with a shebang start at line 2 (same special case as `DESIGN.md`).

### WR-04: `DropWebView2Wpf` is duplicated verbatim between two project files

**File:** `tests/Wizard.Launcher.Tests/Wizard.Launcher.Tests.csproj:22-27`, `src/Wizard.Launcher.App/Wizard.Launcher.App.csproj:24-28`
**Issue:** The target is byte-identical in both files. It is load-bearing — with it removed the test project emits four `MSB3277` warnings (`WindowsBase, Version=4.0.0.0` vs `5.0.0.0`, sourced from `microsoft.web.webview2/1.0.4314.35/…/Microsoft.Web.WebView2.Wpf.dll`) and blows the "no more than two warnings" budget (`PLAN.md:51`). But it is coupled to a package version and to the WebView2 `lib_manual` layout: a WebView2 bump that renames the reference, or a future test that legitimately needs a WPF WebView2 type, must be found and changed in two places, and the copy in the test project has no note saying it mirrors the App.
**Fix:** move the target to a `Directory.Build.targets` at the repo root (P9.5 creates that file anyway) guarded by `Condition="'$(UseWindowsForms)' == 'true' and '$(UseWPF)' != 'true'"`, and delete both copies. If it stays duplicated, at minimum comment the test copy with "mirrors Wizard.Launcher.App.csproj — see WR".

### WR-05: Nothing enforces the header format

**File:** `tests/Wizard.Launcher.Tests/` (no new test), `PLAN.md:92,100,108,116,124,132`
**Issue:** Every 0.1–0.6 iteration says "Tests: none", and CR-01 shows the artefact check was not run either. The result is that nothing in the repo currently fails when a file is added without a header, loses one, or gets a wrong layer. P1–P10 touch roughly 25 files and add several more, so the convention starts decaying on the next commit. The phase's own goal ("every file names its responsibility") is unfalsifiable as it stands.
**Fix:** one cheap test, which also survives the plan's no-test rule as a *gate* rather than a unit test:

```csharp
static readonly Regex Header = new(
    @"layer\W{0,4}\s*(frontend|backend|proxy|design|game|test|tool|doc)\s*\|\s*responsibility:\s*\S");

[Fact]
public void Every_source_file_has_a_layer_header()
{
    var root = FindRepoRoot();
    var exts = new[] { ".cs", ".js", ".css", ".html", ".py", ".ps1" };
    var extra = new[] { "DESIGN.md", Path.Combine("docs", "design.md") }; // front matter keeps line 1
    var bad = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(p => exts.Contains(Path.GetExtension(p)) || extra.Any(e => p.EndsWith(e)))
        .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}.opencode")
                 && !p.Contains($"{Path.DirectorySeparatorChar}bin")
                 && !p.Contains($"{Path.DirectorySeparatorChar}obj"))
        .Where(p => !Header.IsMatch(string.Join("\n", File.ReadLines(p).Take(400))))
        .Select(p => Path.GetRelativePath(root, p));
    Assert.Empty(bad);
}
```

The 400-line window covers `DESIGN.md`'s front matter and `networks.json`'s `_layer` key (both deliberate deviations); `docs/vault/` prose stays out of scope on purpose.

## Info

### IN-01: `samples/HelloPlugin/Hello.cs` has no header

**File:** `samples/HelloPlugin/Hello.cs:1`
**Issue:** Real C# source (`public class Hello : IWizardPlugin`), loaded by `CheatCatalogTests`/`CheatLoaderTests` as `HelloPlugin.dll`, and the only project source file left unlabelled. It is outside the 0.3 file list, so this is a plan gap rather than a task miss — but the phase goal says *every* file and Graphify will index it as an unlabelled node.
**Fix:** `// layer: game | responsibility: sample plugin that logs on load, used by the loader tests`.

### IN-02: `AssemblyInfo.cs` is labelled `backend`

**File:** `src/Wizard.Launcher.Core/AssemblyInfo.cs:1`
**Issue:** The file holds `[assembly: SupportedOSPlatform("windows")]` and two `InternalsVisibleTo` grants — assembly metadata, not backend behaviour. `backend` is the least-wrong bucket but it puts the Core assembly's platform contract in the API layer.

### IN-03: `Hwid.cs` header mis-describes its own contents

**File:** `src/Wizard.Launcher.Core/Hwid.cs:1`
**Issue:** "derives the profile HWID as 32 random bytes in 64 hex" — the bytes are random, not derived, and the header omits `GenerateUnique`, `ToHex`, `ToBytes`, `Validate`.
**Fix:** `generates a random 64-hex HWID, unique-retries and hex conversion`.

### IN-04: `HostTests` proves referenceability only, and asserts something that cannot fail

**File:** `tests/Wizard.Launcher.Tests/HostTests.cs:9-12`
**Issue:** The test's real value is compile-time (it fails to build if `InternalsVisibleTo` breaks), but at runtime `Assert.NotNull(typeof(Program))` can never be false — `typeof` does not return null. It also never exercises `MainForm` or `LauncherOptions`, so "tests can touch `Program` and `MainForm`" (`PLAN.md:81`) is demonstrated only for `typeof`. `Program.Main` is `private`, so P5's `Second_instance_exits_with_code` still has no callable seam.
**Fix:** assert something falsifiable and cheap — e.g. `Assert.True(typeof(MainForm).IsSubclassOf(typeof(Form)))` — and note that `Main` needs to become `internal` for P5.

### IN-05: csproj comment overstates what `InternalsVisibleTo` is needed for

**File:** `tests/Wizard.Launcher.Tests/Wizard.Launcher.Tests.csproj:31`
**Issue:** "Program, MainForm и LauncherOptions видны через InternalsVisibleTo" — `LauncherOptions` is `public` (`src/Wizard.Launcher.Core/LauncherHost.cs:7`) and needs no grant. Only `Program` and `MainForm` are `internal`.

### IN-06: the test suite is now Windows-only

**File:** `tests/Wizard.Launcher.Tests/Wizard.Launcher.Tests.csproj:4-5`
**Issue:** `net10.0` → `net10.0-windows` plus `UseWindowsForms`. `Wizard.Launcher.Core` is still plain `net10.0`, so before this change the suite could build and run off-Windows; now `dotnet build` on Linux/WSL needs `EnableWindowsTargeting` and the suite cannot run at all. Only `HostTests` actually needs Windows. There is no CI, so nothing breaks today.
**Fix:** accept it and state the Windows requirement next to the test command in `README.md`/`AGENTS.md`, or multi-target the test project so the WinForms-free tests keep running anywhere. Keeping the reference behind a bare `Condition` is not enough — a `net10.0` project cannot reference a `net10.0-windows` one (NU1201) — it needs a second TFM.

### IN-07: the App reference drags host artefacts into the test output

**File:** `tests/Wizard.Launcher.Tests/Wizard.Launcher.Tests.csproj:32`
**Issue:** Verified in `bin/Debug/net10.0-windows`: `wwwroot/` (via the App's transitive `Content`), `Wizard.Launcher.App.exe`, `Wizard.Launcher.App.deps.json` and a second `Wizard.Launcher.App.runtimeconfig.json` now sit next to the test assembly. Harmless — `LauncherTests`/`PluginTests` pass an explicit `DataDirectory` and no test reads `AppContext.BaseDirectory/wwwroot` — but it is a second runtimeconfig in one folder and `PreserveNewest` never removes stale copies.

### IN-08: unrelated em-dash → hyphen churn in the framer files

**File:** `docs/framer/01-home.js:2`, `02-servers.js:2`, `03-accounts.js:2`, `04-screens.js:2`, `05-overlays.js:2`, `06-rules.js:2`, `07-fixes.js:2`
**Issue:** Each existing `// 0N — …` comment was rewritten to `// 0N - …` alongside the added header, turning a one-line insert into a two-line change in seven files. It is also inconsistent: the C# headers use `—`, the framer and `networks.json` headers use `-` or nothing.
**Fix:** pick one separator for headers (ASCII `-` is the safer default for a line that will be regexed) and leave pre-existing prose comments alone.

### IN-09: `07-fixes.js` is labelled an artboard it does not create

**File:** `docs/framer/07-fixes.js:1`
**Issue:** 01–06 each create an artboard; 07 is pure `tree.patch(...)` follow-ups against existing ones. "artboard 07" invites a wrong expectation.
**Fix:** `follow-up fixes to artboards 02, 04 and 06 (widths, sliders, plugins block, rules height)`.

### IN-10: `networks.json`'s `_layer` key is invisible to line-1 tooling and to strict schemas

**File:** `src/Wizard.Launcher.App/wwwroot/networks.json:2`
**Issue:** `app.js` reads only `data.networks` (`app.js:297`) and nothing writes the file back, so the key is safe today. But it is data, not a comment: it ships to the browser and any future consumer using `JsonSerializerOptions` with `UnmappedMemberHandling.Disallow` or a JSON-schema check will reject it. The `_layer` key also has no `layer:` prefix (the value is `frontend | responsibility: …`), so a parser keyed on `layer:` will not see it.
**Fix:** keep it, and write the convention once into `docs/vault/map.md` (comment-less formats carry `_layer`; line-1 parsers must special-case `DESIGN.md` and `networks.json`).

### IN-11: `index.html` now has a comment before `<!DOCTYPE html>`

**File:** `src/Wizard.Launcher.App/wwwroot/index.html:1`
**Issue:** Safe under Chromium — per the HTML parsing spec a comment token in the "initial" insertion mode is inserted without switching to quirks mode; only character data before the doctype would. Worth recording because quirks mode would silently break the `height: 100%` shell in `chrome.css`. No action needed beyond that note.

### IN-12: `DESIGN.md`'s header sits on line 146, not line 1

**File:** `DESIGN.md:146`
**Issue:** Front matter must stay first (correct call, and the front matter is intact — the comment is after the closing `---`). Consequence: any tool that reads "line 1" sees `---`. Same special case as IN-10 in the format doc.

### IN-13: `Favorites.cs` responsibility mostly restates the file name

**File:** `src/Wizard.Launcher.Core/Favorites.cs:1`
**Issue:** "favorites list persisted as favorites.json" adds only the file name of the store. Nothing wrong, just the weakest header in the set.

### IN-14: `Servers.cs` header omits the JSON readers that dominate the file

**File:** `src/Wizard.Launcher.Core/Servers.cs:1`
**Issue:** The header names the two HTTP sources, `ServerListMerge` and `HubUrl`, but not `ReadHub`, `ReadInfo`, `FindEngine`, `ReadTags`, `Key` — lines 107-353 of 354, and the part that carries the trust boundary (foreign JSON into typed models).

---

_Reviewed: 2026-11-08T01:50:28Z_
_Reviewer: the agent (gsd-code-reviewer)_
_Depth: deep_
