# layer: tool | responsibility: reads and restores the HWID sources the patch hooks use
#Requires -Version 5.1

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('backup', 'set', 'restore', 'show', 'watch')]
    [string]$Action,

    [Parameter(Mandatory = $false)]
    [string]$Value,

    [Parameter(Mandatory = $false)]
    [int]$Seconds = 60
)

$RegPath = "HKCU:\SOFTWARE\Space Wizards\Robust"
$BackupDir = Join-Path $env:LOCALAPPDATA "WizardLauncher\poc"
$BackupFile = Join-Path $BackupDir "hwid-backup.json"

function Ensure-BackupDir {
    if (-not (Test-Path -Path $BackupDir)) {
        New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
    }
}

function Read-HwidValues {
    $hwid = $null
    $hwid2 = $null
    $hwidType = $null
    $hwid2Type = $null

    if (Test-Path -Path $RegPath) {
        $props = Get-ItemProperty -Path $RegPath -ErrorAction SilentlyContinue
        if ($props -ne $null) {
            if ($props.PSObject.Properties.Name -contains 'Hwid') {
                $hwid = $props.Hwid
                $hwidType = $props.PSObject.Properties['Hwid'].TypeNameOfValue
            }
            if ($props.PSObject.Properties.Name -contains 'Hwid2') {
                $hwid2 = $props.Hwid2
                $hwid2Type = $props.PSObject.Properties['Hwid2'].TypeNameOfValue
            }
        }
    }

    return [PSCustomObject]@{
        Path      = $RegPath
        Hwid      = $hwid
        Hwid2     = $hwid2
        HwidType  = $hwidType
        Hwid2Type = $hwid2Type
    }
}

function Convert-ValueToHexString {
    param([object]$Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [byte[]]) {
        $s = ''
        foreach ($b in $Value) { $s += $b.ToString('X2') }
        return $s
    }
    if ($Value -is [string]) {
        $bytes = [System.Text.Encoding]::Default.GetBytes($Value)
        $s = ''
        foreach ($b in $bytes) { $s += $b.ToString('X2') }
        return $s
    }
    try {
        $bytes = [byte[]]$Value
        $s = ''
        foreach ($b in $bytes) { $s += $b.ToString('X2') }
        return $s
    } catch {
        return $Value.ToString()
    }
}

function Convert-ValueToBase64 {
    param([object]$Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [byte[]]) {
        return [Convert]::ToBase64String($Value)
    }
    if ($Value -is [string]) {
        $bytes = [System.Text.Encoding]::Default.GetBytes($Value)
        return [Convert]::ToBase64String($bytes)
    }
    try {
        $bytes = [byte[]]$Value
        return [Convert]::ToBase64String($bytes)
    } catch {
        return $null
    }
}

switch ($Action) {
    'backup' {
        Ensure-BackupDir
        $cur = Read-HwidValues
        $out = [PSCustomObject]@{
            Timestamp = (Get-Date).ToString('o')
            RegPath   = $cur.Path
            Hwid      = $cur.Hwid
            Hwid2     = $cur.Hwid2
        }
        $json = $out | ConvertTo-Json -Depth 3
        $json | Out-File -FilePath $BackupFile -Encoding UTF8
        Write-Host "BACKUP_SAVED:$BackupFile"
        if ($null -eq $cur.Hwid) { Write-Host "HWID:MISSING" } else { Write-Host "HWID:PRESENT" }
        if ($null -eq $cur.Hwid2) { Write-Host "HWID2:MISSING" } else { Write-Host "HWID2:PRESENT" }
        break
    }

    'set' {
        if ([string]::IsNullOrWhiteSpace($Value)) {
            Write-Error "set requires -Value <string>"
            exit 1
        }
        Ensure-BackupDir
        $cur = Read-HwidValues
        $bak = [PSCustomObject]@{
            Timestamp = (Get-Date).ToString('o')
            RegPath   = $cur.Path
            Hwid      = $cur.Hwid
            Hwid2     = $cur.Hwid2
            Note      = 'auto-backup-before-set'
        }
        ($bak | ConvertTo-Json -Depth 3) | Out-File -FilePath $BackupFile -Encoding UTF8
        Write-Host "AUTO_BACKUP_SAVED"

        $bytes = $null
        $valTrim = $Value.Trim()
        if ($valTrim -match '^[0-9A-Fa-f]+$' -and ($valTrim.Length % 2 -eq 0)) {
            try {
                $bytes = New-Object byte[] ($valTrim.Length / 2)
                for ($i = 0; $i -lt $valTrim.Length; $i += 2) {
                    $bytes[$i/2] = [Convert]::ToByte($valTrim.Substring($i, 2), 16)
                }
                Write-Host "FORMAT:HEX"
            } catch { $bytes = $null }
        }
        if ($null -eq $bytes) {
            try {
                $bytes = [Convert]::FromBase64String($valTrim)
                Write-Host "FORMAT:BASE64"
            } catch { $bytes = $null }
        }
        if ($null -eq $bytes) {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($valTrim)
            Write-Host "FORMAT:UTF8"
        }

        if (-not (Test-Path -Path $RegPath)) {
            New-Item -Path $RegPath -Force | Out-Null
        }
        New-ItemProperty -Path $RegPath -Name 'Hwid2' -Value $bytes -PropertyType Binary -Force | Out-Null
        Write-Host "HWID2_SET_LEN:$($bytes.Length)"
        break
    }

    'restore' {
        if (-not (Test-Path -Path $BackupFile)) {
            Write-Error "BACKUP_NOT_FOUND:$BackupFile"
            exit 1
        }
        $bak = Get-Content -Path $BackupFile -Raw | ConvertFrom-Json
        if (-not (Test-Path -Path $RegPath)) {
            New-Item -Path $RegPath -Force | Out-Null
        }
        if ($null -ne $bak.Hwid) {
            $val = $bak.Hwid
            if ($val -is [System.Collections.IEnumerable] -and -not ($val -is [string])) {
                $arr = @($val)
                $bytes = New-Object byte[] $arr.Count
                for ($i=0; $i -lt $arr.Count; $i++) { $bytes[$i] = [byte]$arr[$i] }
                New-ItemProperty -Path $RegPath -Name 'Hwid' -Value $bytes -PropertyType Binary -Force | Out-Null
                Write-Host "HWID_RESTORED"
            } elseif ($val -is [string]) {
                $bytes = [System.Text.Encoding]::UTF8.GetBytes($val)
                New-ItemProperty -Path $RegPath -Name 'Hwid' -Value $bytes -PropertyType Binary -Force | Out-Null
                Write-Host "HWID_RESTORED"
            } else {
                New-ItemProperty -Path $RegPath -Name 'Hwid' -Value $val -PropertyType Binary -Force | Out-Null
                Write-Host "HWID_RESTORED"
            }
        } else {
            Write-Host "HWID_SKIP"
        }
        if ($null -ne $bak.Hwid2) {
            $val = $bak.Hwid2
            if ($val -is [System.Collections.IEnumerable] -and -not ($val -is [string])) {
                $arr = @($val)
                $bytes = New-Object byte[] $arr.Count
                for ($i=0; $i -lt $arr.Count; $i++) { $bytes[$i] = [byte]$arr[$i] }
                New-ItemProperty -Path $RegPath -Name 'Hwid2' -Value $bytes -PropertyType Binary -Force | Out-Null
                Write-Host "HWID2_RESTORED"
            } elseif ($val -is [string]) {
                $bytes = [System.Text.Encoding]::UTF8.GetBytes($val)
                New-ItemProperty -Path $RegPath -Name 'Hwid2' -Value $bytes -PropertyType Binary -Force | Out-Null
                Write-Host "HWID2_RESTORED"
            } else {
                New-ItemProperty -Path $RegPath -Name 'Hwid2' -Value $val -PropertyType Binary -Force | Out-Null
                Write-Host "HWID2_RESTORED"
            }
        } else {
            Write-Host "HWID2_SKIP"
        }
        break
    }

    'show' {
        $cur = Read-HwidValues
        Write-Host "PATH:$($cur.Path)"
        if ($null -eq $cur.Hwid) {
            Write-Host "HWID:MISSING"
        } else {
            Write-Host "HWID_HEX:$(Convert-ValueToHexString $cur.Hwid)"
            Write-Host "HWID_B64:$(Convert-ValueToBase64 $cur.Hwid)"
        }
        if ($null -eq $cur.Hwid2) {
            Write-Host "HWID2:MISSING"
        } else {
            Write-Host "HWID2_HEX:$(Convert-ValueToHexString $cur.Hwid2)"
            Write-Host "HWID2_B64:$(Convert-ValueToBase64 $cur.Hwid2)"
        }
        break
    }

    'watch' {
        Write-Host "WATCH_START:$Seconds"
        $cur = Read-HwidValues
        $lastHex = if ($null -eq $cur.Hwid2) { $null } else { Convert-ValueToHexString $cur.Hwid2 }
        $start = Get-Date
        $count = 0
        while ((New-TimeSpan -Start $start -End (Get-Date)).TotalSeconds -lt $Seconds) {
            Start-Sleep -Seconds 2
            $count++
            $c2 = Read-HwidValues
            $h2 = if ($null -eq $c2.Hwid2) { $null } else { Convert-ValueToHexString $c2.Hwid2 }
            if ($h2 -ne $lastHex) {
                Write-Host "CHANGED:$count"
                $lastHex = $h2
            } else {
                Write-Host "NOCHANGE:$count"
            }
        }
        Write-Host "WATCH_END"
        break
    }
}
