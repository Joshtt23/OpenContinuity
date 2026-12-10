<#
.SYNOPSIS  Snapshot device configuration before any change (read-only on the device).
.DESCRIPTION
  Saves to backups\<class>-<deviceId>\snapshots\<timestamp>\ :
    settings-system.txt / settings-secure.txt / settings-global.txt
    packages.txt (user + system, with installer), disabled-packages.txt
    roles.txt (default SMS/dialer/assistant/home), display.txt, facts.json
  backups\ is git-ignored: settings dumps can contain device identifiers.
  Use scripts\diff-settings.ps1 to compare two snapshots (the 'diff method' for discovering
  which key a UI toggle writes).
#>
[CmdletBinding()]
param([string]$Serial, [string]$Label = '')
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force

$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if ($Label) { $stamp += '-' + ($Label -replace '[^A-Za-z0-9_-]', '_') }
$dir = Join-Path (Get-DeviceBackupRoot $facts) "snapshots\$stamp"
New-Item -ItemType Directory -Force $dir | Out-Null

foreach ($ns in 'system', 'secure', 'global') {
  (Invoke-AdbShell $Serial "settings list $ns") -split "`n" | Sort-Object | Set-Content -Encoding utf8 (Join-Path $dir "settings-$ns.txt")
}
Invoke-AdbShell $Serial 'pm list packages -i -U' | Set-Content -Encoding utf8 (Join-Path $dir 'packages.txt')
Invoke-AdbShell $Serial 'pm list packages -d' | Set-Content -Encoding utf8 (Join-Path $dir 'disabled-packages.txt')
$roles = foreach ($r in 'android.app.role.SMS', 'android.app.role.DIALER', 'android.app.role.ASSISTANT', 'android.app.role.HOME', 'android.app.role.BROWSER') {
  "$r = " + (Invoke-AdbShell $Serial "cmd role get-role-holders $r")
}
$roles | Set-Content -Encoding utf8 (Join-Path $dir 'roles.txt')
Invoke-AdbShell $Serial 'wm size; wm density; dumpsys display | grep -E "mBaseDisplayInfo|DisplayDeviceInfo" | head -n 8' | Set-Content -Encoding utf8 (Join-Path $dir 'display.txt')
$facts | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 (Join-Path $dir 'facts.json')

$counts = 'system', 'secure', 'global' | ForEach-Object { "$_=" + (Get-Content (Join-Path $dir "settings-$_.txt")).Count }
Write-Host "Snapshot: $dir ($($counts -join ', '))" -ForegroundColor Green
return $dir
