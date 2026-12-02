# layer: tool | responsibility: tag + GitHub Release on WizardLauncher/WizardLauncheralpha- from a published zip
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$ZipPath = "",
    [string]$Title = "",
    [string]$ProductRepo = "WizardLauncher/WizardLauncheralpha-",
    [switch]$Draft,
    [switch]$Prerelease
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$artifacts = Join-Path $repo "artifacts"
if (-not $ZipPath) {
    $ZipPath = Join-Path $artifacts ("WizardLauncher-$Version-win-x64.zip")
}
if (-not (Test-Path -LiteralPath $ZipPath)) {
    throw "Zip not found: $ZipPath — run publish.ps1 -Version $Version first."
}

$tag = if ($Version.StartsWith("v")) { $Version } else { "v$Version" }
if (-not $Title) { $Title = "Wizard Launcher $Version — portable win-x64" }

# Re-scan the unzipped folder if it still exists beside the zip
$folder = Join-Path $artifacts ("WizardLauncher-$Version-win-x64")
if (Test-Path $folder) {
    & (Join-Path $PSScriptRoot "secrets-scan.ps1") -Root $folder
}

$notes = @"
## Wizard Launcher $Version (portable win-x64)

Working portable build for the new GUI + local-server join.

### Fixes vs 1.3.2
- Local servers: hydrate slim packs from AppData/peers (Resources + client.zip) so join works with the new UI
- NAKI / Patcher / eyes+ and other launcher features from current tree
- Version probe points at ``WizardLauncher/WizardLauncheralpha-``

### Contents
- ``WizardLauncher.exe`` + self-contained .NET runtime
- ``wwwroot`` UI, ``music``, local-server packs
- Cheats are **not** bundled (Patcher + ``%LOCALAPPDATA%\WizardLauncher\cheats``)

### Run
1. Unpack the zip
2. Run ``WizardLauncher.exe``
3. Needs [WebView2 Evergreen](https://developer.microsoft.com/microsoft-edge/webview2/); optional ``sing-box.exe`` beside the exe for VPN

Source: ``$ProductRepo``
"@

$ghArgs = @(
    "release", "create", $tag,
    $ZipPath,
    "--repo", $ProductRepo,
    "--title", $Title,
    "--notes", $notes
)
if ($Draft) { $ghArgs += "--draft" }
if ($Prerelease) { $ghArgs += "--prerelease" }

Write-Host "gh $($ghArgs -join ' ')"
& gh @ghArgs
if ($LASTEXITCODE -ne 0) {
    throw "gh release create failed with exit $LASTEXITCODE"
}
Write-Host "Published $tag to $ProductRepo"
