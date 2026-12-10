<#
.SYNOPSIS  Identify connected ADB device(s) and record an inventory snapshot.
.DESCRIPTION
  Writes device-inventory\<class>\<deviceId>-<date>.json (raw serial is never stored; a hash is).
  Classes: emulator | fold | tablet | samsung-other | other.
.EXAMPLE   .\scripts\detect-device.ps1
.EXAMPLE   .\scripts\detect-device.ps1 -Serial emulator-5554 -NoWrite
#>
[CmdletBinding()]
param([string]$Serial, [switch]$NoWrite, [switch]$All)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force

$devices = @(Get-AdbDevices)
if (-not $devices) { Write-Warning 'No ADB devices. Check USB debugging / Wireless debugging and run: adb devices'; return }
$devices | Format-Table Serial, State, Model, Product -AutoSize | Out-Host

$targets = if ($All) { $devices | Where-Object State -eq 'device' | ForEach-Object Serial } else { @(Resolve-Serial $Serial) }
foreach ($s in $targets) {
  $f = Get-DeviceFacts -Serial $s
  # useful capability probes (read-only)
  $pkgs = (Invoke-AdbShell $s 'pm list packages') -split "`n" | ForEach-Object { $_ -replace '^package:', '' }
  $probe = [ordered]@{
    goodLock        = $pkgs -contains 'com.samsung.android.goodlock'
    shizuku         = $pkgs -contains 'moe.shizuku.privileged.api'
    googleMessages  = $pkgs -contains 'com.google.android.apps.messaging'
    samsungMessages = $pkgs -contains 'com.samsung.android.messaging'
    samsungDialer   = $pkgs -contains 'com.samsung.android.dialer'
    linkToWindows   = $pkgs -contains 'com.microsoft.appmanager'
    chatgpt         = $pkgs -contains 'com.openai.chatgpt'
    claude          = $pkgs -contains 'com.anthropic.claude'
    playStore       = $pkgs -contains 'com.android.vending'
    packageCount    = $pkgs.Count
  }
  $f | Add-Member -NotePropertyName Capabilities -NotePropertyValue ([pscustomobject]$probe)
  $f | Add-Member -NotePropertyName RecordedAt -NotePropertyValue (Get-Date -Format s)
  $f | Format-List | Out-Host
  if ($f.Class -eq 'fold' -and $f.KnoxWarrantyBit -and $f.KnoxWarrantyBit -ne '0') { Write-Warning "Knox warranty bit is $($f.KnoxWarrantyBit) (expected 0)." }
  if (-not $NoWrite) {
    $dir = Join-Path (Get-RepoRoot) "device-inventory\$($f.Class)"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $out = Join-Path $dir ("{0}-{1}.json" -f $f.DeviceId, (Get-Date -Format 'yyyyMMdd'))
    $f | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $out
    Write-Host "Inventory written: $out" -ForegroundColor Green
  }
}
