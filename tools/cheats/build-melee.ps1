# layer: tool | responsibility: build Wizard.Cheats.Melee and copy DLL+sidecar into the cheats folder
param(
    [string]$ClientBin = "C:\WizardLauncher-reference\Goob-Station\bin\Content.Client",
    [string]$Configuration = "Release",
    [string]$CheatsDir = "$env:LOCALAPPDATA\WizardLauncher\cheats"
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$proj = Join-Path $root "src\Wizard.Cheats.Melee\Wizard.Cheats.Melee.csproj"
$outDir = Join-Path $root "src\Wizard.Cheats.Melee\bin\$Configuration\net10.0"

Write-Host "Building Wizard.Cheats.Melee ($Configuration) against $ClientBin"
dotnet build $proj -c $Configuration -p:ClientBin=$ClientBin
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force -Path $CheatsDir | Out-Null
$dllSrc = Join-Path $outDir "Wizard.Cheats.Melee.dll"
$jsonSrc = Join-Path $root "src\Wizard.Cheats.Melee\Wizard.Cheats.Melee.dll.cheat.json"
$dllDst = Join-Path $CheatsDir "Wizard.Cheats.Melee.dll"
$jsonDst = Join-Path $CheatsDir "Wizard.Cheats.Melee.dll.cheat.json"

Copy-Item -Force $dllSrc $dllDst
Copy-Item -Force $jsonSrc $jsonDst

$hash = (Get-FileHash -Algorithm SHA256 $dllDst).Hash.ToLowerInvariant()
Write-Host "Copied:"
Write-Host "  $dllDst"
Write-Host "  $jsonDst"
Write-Host "SHA-256: $hash"
Write-Host "Re-pin in the Patcher tab."
