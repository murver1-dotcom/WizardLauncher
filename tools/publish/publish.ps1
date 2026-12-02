# layer: tool | responsibility: portable Release publish > ready-to-run folder + zip for Wizard-Launcher
param(
    [string]$Configuration = "Release",
    [string]$Version = "1.2.0-beta",
    [string]$OutRoot = "",
    [switch]$SkipSecretsScan
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if (-not $OutRoot) {
    $OutRoot = Join-Path $repo "artifacts\WizardLauncher-$Version-win-x64"
}

$artifacts = Split-Path $OutRoot -Parent
$optionalCheats = Join-Path $artifacts ("_optional-cheats-" + $Version)

if (Test-Path $OutRoot) { Remove-Item -Recurse -Force $OutRoot }
New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null
if (Test-Path $optionalCheats) { Remove-Item -Recurse -Force $optionalCheats }
New-Item -ItemType Directory -Force -Path $optionalCheats | Out-Null

Write-Host "Publishing ready-to-run distributable > $OutRoot"
dotnet publish (Join-Path $repo "src\Wizard.Launcher.App\Wizard.Launcher.App.csproj") `
    -c $Configuration `
    -p:PublishProfile=Portable `
    -p:PublishDir="$OutRoot\" `
    -p:Version=$Version `
    -p:InformationalVersion=$Version

# Runtime DLLs stay next to the exe (.NET default probing). Do not nest under DLLs/.
$exe = Join-Path $OutRoot "WizardLauncher.exe"
if (-not (Test-Path $exe)) {
    $legacy = Join-Path $OutRoot "Wizard.Launcher.App.exe"
    if (Test-Path $legacy) {
        Rename-Item -LiteralPath $legacy -NewName "WizardLauncher.exe"
        $exe = Join-Path $OutRoot "WizardLauncher.exe"
    }
}
if (-not (Test-Path $exe)) {
    throw "Publish succeeded but WizardLauncher.exe is missing under $OutRoot"
}

# Extra payload: music + local-servers + docs (repo > public clone > oss staging)
$searchRoots = @(
    $repo,
    (Join-Path (Split-Path $repo -Parent) "WizardLauncher-public"),
    (Join-Path $repo "artifacts\oss-1.2-beta")
)

function Find-Extra([string]$name) {
    foreach ($root in $searchRoots) {
        $candidate = Join-Path $root $name
        if (Test-Path $candidate) { return $candidate }
    }
    return $null
}

foreach ($extra in @("music", "local-servers")) {
    $src = Find-Extra $extra
    $dest = Join-Path $OutRoot $extra
    if ($src) {
        if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
        Write-Host "Copy $extra < $src"
        Copy-Item -LiteralPath $src -Destination $dest -Recurse -Force
    } else {
        Write-Warning "Missing extra folder: $extra Ч creating empty stub"
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        if ($extra -eq "local-servers") {
            Set-Content -LiteralPath (Join-Path $dest "README.md") -Encoding UTF8 -Value "Drop a Content.Server portable build here."
        }
    }
}

# ќб€зательные локальные Content.Server в каждом релизе.
# –епозиторный local-servers/ часто только README Ч билды лежат в artifacts payload.
$localServersDest = Join-Path $OutRoot "local-servers"
New-Item -ItemType Directory -Force -Path $localServersDest | Out-Null

function Test-LocalServerBuild([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return $false }
    $candidates = @(
        (Join-Path $dir "Content.Server.exe"),
        (Join-Path $dir "Robust.Server.exe"),
        (Join-Path $dir "bin\Content.Server\Content.Server.exe"),
        (Join-Path $dir "bin\Content.Server\Robust.Server.exe")
    )
    foreach ($c in $candidates) { if (Test-Path -LiteralPath $c) { return $true } }
    if (Test-Path (Join-Path $dir "bin")) {
        $hit = Get-ChildItem (Join-Path $dir "bin") -Recurse -Filter "*Server.exe" -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notmatch "Client|Packaging" } |
            Select-Object -First 1
        if ($hit) { return $true }
    }
    return $false
}

function Find-LocalServerBuild([string]$id, [string[]]$aliases = @()) {
    if ($id -eq "gub-corvax-ru" -and $env:WIZARD_GUB_SERVER_DIR -and (Test-LocalServerBuild $env:WIZARD_GUB_SERVER_DIR)) {
        return $env:WIZARD_GUB_SERVER_DIR
    }
    if ($id -eq "wizards-vanilla" -and $env:WIZARD_VANILLA_SERVER_DIR -and (Test-LocalServerBuild $env:WIZARD_VANILLA_SERVER_DIR)) {
        return $env:WIZARD_VANILLA_SERVER_DIR
    }
    $names = @($id) + @($aliases)
    foreach ($name in $names) {
        $candidates = @(
            (Join-Path $repo "local-servers\$name"),
            (Join-Path $repo "artifacts\local-servers\$name"),
            (Join-Path $repo "artifacts\oss-1.2-beta\local-servers\$name"),
            (Join-Path (Split-Path $repo -Parent) "WizardLauncher-public\local-servers\$name")
        )
        foreach ($c in $candidates) {
            if (Test-LocalServerBuild $c) { return $c }
        }
    }
    return $null
}

function Ensure-RequiredLocalBuild([string]$id, [string[]]$aliases = @()) {
    $dest = Join-Path $localServersDest $id
    if (-not (Test-LocalServerBuild $dest)) {
        $src = Find-LocalServerBuild $id $aliases
        if (-not $src) {
            $aliasHint = if ($aliases.Count -gt 0) { " (or aliases: $($aliases -join ', '))" } else { "" }
            throw @"
Required local server build '$id' is missing$aliasHint.
Put Content.Server.exe under one of:
  local-servers\$id\
  artifacts\local-servers\$id\
  artifacts\oss-1.2-beta\local-servers\$id\
"@
        }
        if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
        Write-Host "Copy required local server $id < $src"
        Copy-Item -LiteralPath $src -Destination $dest -Recurse -Force
    }
    if (-not (Test-LocalServerBuild $dest)) {
        throw "local-servers\$id has no Content.Server.exe / Robust.Server.exe after copy."
    }
    Write-Host "Local server OK: $id"
    Normalize-DevLocalServerPack -PackDir $dest -Id $id
}

# Dev bin/Content.Server packs need mini-repo layout:
#   pack/bin/Content.Server/*  + pack/RobustToolbox/Resources + pack/Resources
#   + pack/bin/Content.Client  + optional pack/client.zip (SS14.Client.zip)
function Normalize-DevLocalServerPack([string]$PackDir, [string]$Id) {
    $flatExe = Join-Path $PackDir "Content.Server.exe"
    $nestedExe = Join-Path $PackDir "bin\Content.Server\Content.Server.exe"
    if ((Test-Path $flatExe) -and -not (Test-Path $nestedExe)) {
        Write-Host "Normalize $Id > bin/Content.Server (mini-repo)"
        $binServer = Join-Path $PackDir "bin\Content.Server"
        New-Item -ItemType Directory -Force -Path $binServer | Out-Null
        Get-ChildItem -LiteralPath $PackDir -Force | Where-Object {
            $_.Name -notin @("bin", "RobustToolbox", "Resources", "client.zip", "logs")
        } | ForEach-Object {
            Move-Item -LiteralPath $_.FullName -Destination (Join-Path $binServer $_.Name) -Force
        }
    }

    $refRoot = Split-Path $repo -Parent
    $goob = Join-Path $refRoot "WizardLauncher-reference\Goob-Station"
    $ss14 = Join-Path $refRoot "WizardLauncher-reference\space-station-14"
    if ($Id -eq "gub-corvax-ru") {
        $contentRoot = if ($env:WIZARD_GUB_CONTENT_ROOT) { $env:WIZARD_GUB_CONTENT_ROOT } else { $goob }
        $clientZipSrc = @(
            (Join-Path $contentRoot "release\SS14.Client.zip"),
            (Join-Path $contentRoot "release\client.zip")
        )
    } else {
        $contentRoot = if ($env:WIZARD_VANILLA_CONTENT_ROOT) { $env:WIZARD_VANILLA_CONTENT_ROOT } else { $ss14 }
        $clientZipSrc = @(
            (Join-Path $contentRoot "release\SS14.Client.zip"),
            (Join-Path $contentRoot "release\client.zip")
        )
    }

    $robustDest = Join-Path $PackDir "RobustToolbox\Resources"
    $resDest = Join-Path $PackDir "Resources"
    $robustSrc = Join-Path $contentRoot "RobustToolbox\Resources"
    $resSrc = Join-Path $contentRoot "Resources"
    if (-not (Test-Path $robustDest)) {
        if (-not (Test-Path $robustSrc)) { throw "Missing RobustToolbox Resources for $Id at $robustSrc" }
        Write-Host "Copy RobustToolbox/Resources for $Id < $robustSrc"
        New-Item -ItemType Directory -Force -Path (Split-Path $robustDest) | Out-Null
        Copy-Item -LiteralPath $robustSrc -Destination $robustDest -Recurse -Force
    }
    if (-not (Test-Path $resDest)) {
        if (-not (Test-Path $resSrc)) { throw "Missing content Resources for $Id at $resSrc" }
        $resMb = [math]::Round(((Get-ChildItem -LiteralPath $resSrc -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1MB, 1)
        # GitHub zip stays ~300MB: never ship content Resources unless WIZARD_INCLUDE_LARGE_RESOURCES=1.
        $includeLarge = $env:WIZARD_INCLUDE_LARGE_RESOURCES -eq "1"
        if (-not $includeLarge) {
            Write-Warning "Slim publish: skip content Resources for $Id ($resMb MB). Set WIZARD_INCLUDE_LARGE_RESOURCES=1 for a fat local pack."
            Write-SlimResourcesNote -PackDir $PackDir -Id $Id -ResMb $resMb
        } else {
            Write-Host "Copy Resources for $Id < $resSrc ($resMb MB)"
            Copy-Item -LiteralPath $resSrc -Destination $resDest -Recurse -Force
        }
    }

    $clientDest = Join-Path $PackDir "bin\Content.Client"
    $clientSrc = Join-Path $contentRoot "bin\Content.Client"
    if (-not (Test-Path (Join-Path $clientDest "Robust.Client.dll"))) {
        if (-not (Test-Path (Join-Path $clientSrc "Robust.Client.dll"))) {
            Write-Warning "No Content.Client for $Id at $clientSrc Ч local join needs WIZARD_ENGINE_DIR"
        } else {
            Write-Host "Copy Content.Client for $Id < $clientSrc"
            if (Test-Path $clientDest) { Remove-Item -Recurse -Force $clientDest }
            Copy-Item -LiteralPath $clientSrc -Destination $clientDest -Recurse -Force
        }
    }

    $zipDest = Join-Path $PackDir "client.zip"
    if (-not (Test-Path $zipDest)) {
        foreach ($z in $clientZipSrc) {
            if (-not (Test-Path $z)) { continue }
            $mb = [math]::Round((Get-Item -LiteralPath $z).Length / 1MB, 1)
            # Client packs are hundreds of MB Ч only ship when explicitly requested.
            if ($mb -gt 50 -and $env:WIZARD_INCLUDE_LARGE_CLIENT_ZIP -ne "1") {
                Write-Warning "Skip client.zip for $Id ($mb MB). Set WIZARD_INCLUDE_LARGE_CLIENT_ZIP=1 or copy to local-servers\$Id\client.zip"
                continue
            }
            Write-Host "Copy client.zip for $Id < $z ($mb MB)"
            Copy-Item -LiteralPath $z -Destination $zipDest -Force
            break
        }
    }

    # Slim GitHub default: strip fat Resources/client.zip that rode in from artifacts.
    Slim-LocalServerPack -PackDir $PackDir -Id $Id

    if (-not (Test-Path $robustDest) -or -not (Test-Path $nestedExe)) {
        if (-not (Test-Path $nestedExe) -and -not (Test-Path $flatExe)) {
            throw "Normalize failed for ${Id}: no Content.Server.exe under bin/Content.Server"
        }
    }
    Write-Host "Normalized local pack OK: $Id"
}

function Write-SlimResourcesNote([string]$PackDir, [string]$Id, [double]$ResMb) {
    $note = Join-Path $PackDir "Resources.MISSING.md"
    @"
# Resources not in this GitHub zip

``$Id`` content Resources (~$ResMb MB) were omitted so the portable download stays ~300 MB.

For a working local ``/info`` + playable server, copy ``Resources/`` from your fork build into:

``local-servers/$Id/Resources/``

Or rebuild with ``WIZARD_INCLUDE_LARGE_RESOURCES=1``.

RobustToolbox/Resources (engine) is still shipped when available.
"@ | Set-Content -LiteralPath $note -Encoding UTF8
}

function Write-JoinNeedsClientNote([string]$PackDir, [string]$Id) {
    $note = Join-Path $PackDir "JOIN-NEEDS-CLIENT.md"
    @"
# Join needs client.zip

``$Id`` has no ``client.zip`` in this slim release (Goob/vanilla client packs are often 400 MBЦ1 GB).

**What works:** server process can boot if ``Resources/`` + ``RobustToolbox/Resources/`` are present (fat local pack or you copied them).

**What fails:** joining from the launcher without a client payload Ч put ``SS14.Client.zip`` / ``client.zip`` here as ``client.zip``, or set ``WIZARD_INCLUDE_LARGE_CLIENT_ZIP=1`` when publishing, or point the client at a live ``:8000`` content host.

gub-corvax-ru: this marker is expected on GitHub Latest unless you ship a separate full local-servers asset.
"@ | Set-Content -LiteralPath $note -Encoding UTF8
}

# Drop multi-GB payload from the portable zip unless explicitly opted in.
function Slim-LocalServerPack([string]$PackDir, [string]$Id) {
    $resDest = Join-Path $PackDir "Resources"
    $includeLarge = $env:WIZARD_INCLUDE_LARGE_RESOURCES -eq "1"
    if ((Test-Path $resDest) -and -not $includeLarge) {
        $resMb = [math]::Round(((Get-ChildItem -LiteralPath $resDest -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1MB, 1)
        Write-Warning "Slim publish: remove content Resources for $Id ($resMb MB already in pack)"
        Remove-Item -LiteralPath $resDest -Recurse -Force
        Write-SlimResourcesNote -PackDir $PackDir -Id $Id -ResMb $resMb
    } elseif (-not (Test-Path $resDest)) {
        Write-SlimResourcesNote -PackDir $PackDir -Id $Id -ResMb 0
    }

    $zipDest = Join-Path $PackDir "client.zip"
    $includeClient = $env:WIZARD_INCLUDE_LARGE_CLIENT_ZIP -eq "1"
    if ((Test-Path $zipDest) -and -not $includeClient) {
        $mb = [math]::Round((Get-Item -LiteralPath $zipDest).Length / 1MB, 1)
        if ($mb -gt 50) {
            Write-Warning "Slim publish: remove client.zip for $Id ($mb MB)"
            Remove-Item -LiteralPath $zipDest -Force
        }
    }
    if (-not (Test-Path $zipDest)) {
        Write-Warning "No client.zip for $Id Ч writing JOIN-NEEDS-CLIENT.md (server may boot; join needs a client pack)."
        Write-JoinNeedsClientNote -PackDir $PackDir -Id $Id
    }
}

Ensure-RequiredLocalBuild "gub-corvax-ru"
Ensure-RequiredLocalBuild "wizards-vanilla" @("wizard-en")

# Assets: publish Content usually lands wizard.ico; ensure folder exists for layout check
$assetsDest = Join-Path $OutRoot "Assets"
if (-not (Test-Path $assetsDest)) {
    $assetsSrc = Join-Path $repo "src\Wizard.Launcher.App\Assets"
    if (Test-Path $assetsSrc) {
        Write-Host "Copy Assets < $assetsSrc"
        Copy-Item -LiteralPath $assetsSrc -Destination $assetsDest -Recurse -Force
    }
}

foreach ($doc in @("LICENSE", "README.md")) {
    $src = Find-Extra $doc
    if ($src -and (Test-Path $src -PathType Leaf)) {
        Copy-Item -LiteralPath $src -Destination (Join-Path $OutRoot $doc) -Force
    }
}
if (-not (Test-Path (Join-Path $OutRoot "LICENSE"))) {
    throw "LICENSE missing Ч place MIT LICENSE at repo root before publish."
}

# Prefer the human portable README when present
$portableReadme = Join-Path $repo "docs\README-portable.md"
if (Test-Path $portableReadme) {
    Copy-Item -LiteralPath $portableReadme -Destination (Join-Path $OutRoot "README.md") -Force
}

# Drop build noise
Get-ChildItem $OutRoot -Recurse -Include *.pdb, *.xml -File -ErrorAction SilentlyContinue |
    Remove-Item -Force -ErrorAction SilentlyContinue

# Quarantine launcher cheats only Ч not Goob game content like "cheatdeath".
function Test-BannedCheatPath([string]$path) {
    if ($path -like '*.cheat.json') { return $true }
    if ($path -match '(?i)Wizard\.Cheats|Melonity|CypherClient') { return $true }
    # Path segment cheat/cheats (folder or file), but not substrings like cheatdeath.
    return [bool]($path -match '(?i)(^|[/\\])cheats?([/\\.]|$)')
}

$cheatHits = Get-ChildItem $OutRoot -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { Test-BannedCheatPath $_.FullName }
foreach ($hit in $cheatHits) {
    $rel = $hit.FullName.Substring($OutRoot.Length).TrimStart('\', '/')
    $dest = Join-Path $optionalCheats $rel
    New-Item -ItemType Directory -Force -Path (Split-Path $dest -Parent) | Out-Null
    Write-Host "Quarantine cheat > $rel"
    Move-Item -LiteralPath $hit.FullName -Destination $dest -Force
}

# Required layout check before secrets scan / zip
$required = @(
    "WizardLauncher.exe",
    "wwwroot",
    "Assets",
    "music",
    "local-servers",
    "LICENSE",
    "README.md"
)
$missing = @()
foreach ($name in $required) {
    if (-not (Test-Path (Join-Path $OutRoot $name))) { $missing += $name }
}
if ($missing.Count -gt 0) {
    throw "Portable folder incomplete, missing: $($missing -join ', ')"
}

if (-not $SkipSecretsScan) {
    & (Join-Path $PSScriptRoot "secrets-scan.ps1") -Root $OutRoot
}

$zip = Join-Path $artifacts ("WizardLauncher-$Version-win-x64.zip")
if (Test-Path $zip) { Remove-Item $zip -Force }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $OutRoot,
    $zip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

# Verify zip contents before declaring success
Add-Type -AssemblyName System.IO.Compression
$zipCheck = [System.IO.Compression.ZipFile]::OpenRead($zip)
try {
    $names = $zipCheck.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }
    $need = @(
        "WizardLauncher.exe",
        "wwwroot/",
        "Assets/",
        "music/",
        "local-servers/",
        "local-servers/gub-corvax-ru/",
        "local-servers/wizards-vanilla/",
        "LICENSE",
        "README.md"
    )
    foreach ($pack in @("gub-corvax-ru", "wizards-vanilla")) {
        $exeOk = [bool]($names | Where-Object {
            $_ -eq "local-servers/$pack/Content.Server.exe" -or
            $_ -eq "local-servers/$pack/Robust.Server.exe" -or
            $_ -eq "local-servers/$pack/bin/Content.Server/Content.Server.exe" -or
            $_ -eq "local-servers/$pack/bin/Content.Server/Robust.Server.exe"
        })
        if (-not $exeOk) {
            throw "Zip verification failed: local-servers/$pack missing Content.Server.exe / Robust.Server.exe"
        }
        $robustOk = [bool]($names | Where-Object { $_ -like "local-servers/$pack/RobustToolbox/Resources/*" })
        if (-not $robustOk) {
            throw "Zip verification failed: local-servers/$pack missing RobustToolbox/Resources"
        }
    }
    $zipMissing = @()
    foreach ($n in $need) {
        $ok = $false
        if ($n.EndsWith("/")) {
            $ok = [bool]($names | Where-Object { $_ -like ($n + "*") -or $_ -eq $n.TrimEnd("/") })
        } else {
            $ok = $names -contains $n
        }
        if (-not $ok) { $zipMissing += $n }
    }
    if ($zipMissing.Count -gt 0) {
        throw "Zip verification failed, missing: $($zipMissing -join ', ')"
    }
    $banned = $names | Where-Object { Test-BannedCheatPath $_ }
    if ($banned) {
        throw "Zip verification failed: cheat payload leaked: $($banned -join ', ')"
    }
    $dllCount = ($names | Where-Object { $_ -like "*.dll" -and $_ -notlike "local-servers/*" -and $_ -notlike "*/" }).Count
    if ($dllCount -lt 50) {
        throw "Zip verification failed: expected runtime DLLs next to exe, found $dllCount"
    }
    Write-Host "ZIP OK: $($names.Count) entries, $dllCount runtime/root dlls, WizardLauncher.exe present"
} finally {
    $zipCheck.Dispose()
}

# Manifest for the public Wizard-Launcher release upload
$manifest = [ordered]@{
    productRepo = "WizardLauncher/WizardLauncheralpha-"
    version = $Version
    zip = $zip
    folder = $OutRoot
    optionalCheats = $optionalCheats
    builtAt = (Get-Date).ToUniversalTime().ToString("o")
}
$manifestPath = Join-Path $artifacts ("WizardLauncher-$Version-win-x64.manifest.json")
$manifest | ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding UTF8

Write-Host ""
Write-Host "READY: $exe"
Write-Host "ZIP:   $zip ($([math]::Round((Get-Item $zip).Length/1MB, 1)) MB)"
Write-Host "CHEATS (not in zip): $optionalCheats"
Write-Host "MANIFEST: $manifestPath"
Write-Host "Next: tools/publish/release-to-public.ps1 -Version $Version  (uploads to WizardLauncher/WizardLauncheralpha-)"
Write-Host "Layout:"
Get-ChildItem $OutRoot | Select-Object Name, @{N='Kind';E={ if ($_.PSIsContainer) {'dir'} else {'file'} }}, Length | Format-Table -AutoSize
