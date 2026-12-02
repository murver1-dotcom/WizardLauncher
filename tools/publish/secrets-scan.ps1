# layer: tool | responsibility: fail publish if obvious secrets appear in the portable tree
param(
    [Parameter(Mandatory = $true)]
    [string]$Root
)

$ErrorActionPreference = "Stop"
$rootPath = (Resolve-Path -LiteralPath $Root).Path
if (-not (Test-Path -LiteralPath $rootPath)) {
    throw "Secrets scan root missing: $Root"
}

$patterns = @(
    'BEGIN (RSA |OPENSSH |EC )?PRIVATE KEY',
    '-----BEGIN PGP PRIVATE KEY BLOCK-----',
    'AKIA[0-9A-Z]{16}',
    'ghp_[A-Za-z0-9]{20,}',
    'github_pat_[A-Za-z0-9_]{20,}',
    'xox[baprs]-[A-Za-z0-9-]{10,}',
    '(?i)(api[_-]?key|secret|password|token|private[_-]?key)\s*[:=]\s*[''"][^''"\s]{12,}',
    '(?i)mvPrivateKey\s*[:=]',
    '(?i)WIZARD_API_TOKEN\s*=\s*\S{8,}'
)

$extOk = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('.json', '.js', '.css', '.html', '.htm', '.md', '.txt', '.toml', '.yml', '.yaml', '.config', '.xml', '.env', '.ps1', '.cmd', '.bat', '.cs', '.csproj', '.props', '.targets'),
    [StringComparer]::OrdinalIgnoreCase)

$excludeDirs = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('local-servers', 'music', '_optional-cheats'),
    [StringComparer]::OrdinalIgnoreCase)

# Files whose matches are placeholders / field names, not secrets: docs examples,
# source files that copy a token field, and this scanner itself (it holds the regex list).
$allowFiles = [System.Collections.Generic.HashSet[string]]::new(
    [string[]]@('opencode-mcp.md', 'LauncherTests.cs', 'LauncherServer.cs', 'ProfileStore.cs', 'secrets-scan.ps1'),
    [StringComparer]::OrdinalIgnoreCase)

$hits = [System.Collections.Generic.List[object]]::new()
Get-ChildItem -LiteralPath $rootPath -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
    if (-not $extOk.Contains($_.Extension)) { return }
    if ($_.Length -gt 2MB) { return }
    if ($allowFiles.Contains($_.Name)) { return }

    $rel = $_.FullName.Substring($rootPath.Length).TrimStart('\', '/')
    $top = ($rel -split '[\\/]', 2)[0]
    if ($excludeDirs.Contains($top)) { return }

    $text = $null
    try { $text = Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8 -ErrorAction Stop }
    catch { return }
    if ([string]::IsNullOrEmpty($text)) { return }

    foreach ($pat in $patterns) {
        if ([regex]::IsMatch($text, $pat)) {
            $hits.Add([pscustomobject]@{ File = $_.FullName; Pattern = $pat })
            break
        }
    }
}

if ($hits.Count -gt 0) {
    Write-Host "SECRETS SCAN FAILED ($($hits.Count) hits):"
    $hits | ForEach-Object { Write-Host ("  {0}" -f $_.File) }
    throw "Secrets scan failed — refuse to ship this tree."
}

Write-Host "Secrets scan OK under $Root"
