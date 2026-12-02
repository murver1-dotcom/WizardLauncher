<!-- layer: doc | responsibility: repeatable portable release for WizardLauncher/WizardLauncheralpha- -->
# Release machine (H3)

Product repo for tags/assets: **`WizardLauncher/WizardLauncheralpha-`** (not the private/dev WizardLauncher clone).

## Layout of the zip

```
WizardLauncher.exe
*.dll / runtime files          # next to exe (.NET probing)
wwwroot/
Assets/
music/
local-servers/
  gub-corvax-ru/               # required: Corvax Gub (RU) local test server
  wizards-vanilla/             # required: upstream Wizards (from wizard-en payload)
LICENSE
README.md                      # docs/README-portable.md
```

`publish.ps1` fails closed if either required pack (with `Content.Server.exe` / `Robust.Server.exe`) is missing — see `local-servers/README.md` for search paths.

Cheats never go in the public zip. Publish moves them to `artifacts/_optional-cheats-<version>/`.

## One-shot publish

```powershell
# From repo root (dev WizardLauncher tree is fine — it builds the artifact)
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/publish.ps1 -Version 1.0.0
```

That script:

1. `dotnet publish` Portable profile → `artifacts/WizardLauncher-<ver>-win-x64/`
2. Copies `music/`, `local-servers/`, `LICENSE`, portable README
3. Quarantines cheat-named files into `_optional-cheats-*`
4. Runs `tools/publish/secrets-scan.ps1` (fails closed on private keys / tokens)
5. Zips + verifies layout + no cheat leak
6. Writes `*.manifest.json`

## Tag + GitHub Release

Requires `gh` auth against the product repo.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/release-to-public.ps1 -Version 1.0.0
# optional: -Draft -Prerelease
```

Creates tag `v1.0.0` on **WizardLauncher/WizardLauncheralpha-** and uploads the zip.

Do **not** force-push tags. Do not publish until the portable folder was scanned and the zip verified.

## Version banner (P10.2)

- UI: `GET /v1/version/check` only (no `api.github.com` from `wwwroot`)
- Host: `AppVersion` probes `WizardLauncher/WizardLauncheralpha-` releases and caches ~15 min
- Apply: `POST /v1/version/update` downloads the release zip and self-replaces
- **Product repo** may be private; clients need `WIZARD_GITHUB_TOKEN` / `GITHUB_TOKEN` or a public mirror for anonymous `/releases/latest`.


## Landing

`site/index.html` — one page (logo / features / download / FAQ / Discord). Deploy as GitHub Pages or Netlify from the product repo’s `site/` (or mirror this file).

## 1.0 gate (with H1/H2)

- H1 CLOSED, H2 must-have screens shippable
- Leak-check / secrets-scan green on the artifact
- Playwright on key tabs (home, servers, accounts, settings)
- Human README inside the zip (`docs/README-portable.md`)
- P0 layer headers + P10 `app.js` split — preferred before 1.0, OK right after tag if UI already shippable
