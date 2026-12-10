<#
.SYNOPSIS  Find paired devices advertising Wireless debugging (mDNS) and connect to them.
.DESCRIPTION
  The wireless-debugging port changes every time it is toggled, so look it up instead of hard-coding it.
  First-time pairing: Developer options > Wireless debugging > Pair device with pairing code, then run
  with -PairCode <6 digits> while that dialog is open.
  Note (Tab S9 FE, One UI 8.5): turning Auto Blocker on switches Wireless debugging off.
.EXAMPLE  .\scripts\connect-wireless.ps1
.EXAMPLE  .\scripts\connect-wireless.ps1 -PairCode 123456
#>
[CmdletBinding()]
param([string]$PairCode)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force
$svc = Invoke-Adb mdns services
if ($PairCode) {
  $pair = $svc | Select-String '_adb-tls-pairing\._tcp\s+(\S+)' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Select-Object -First 1
  if (-not $pair) { throw 'No pairing dialog found. Open "Pair device with pairing code" on the device first.' }
  Invoke-Adb pair $pair $PairCode
  Start-Sleep -Seconds 2; $svc = Invoke-Adb mdns services
}
$eps = @($svc | Select-String '_adb-tls-connect\._tcp\s+(\S+)' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Select-Object -Unique)
if (-not $eps) { Write-Warning 'No device advertising Wireless debugging. Is it on (and Auto Blocker off)? Same Wi-Fi?'; return }
foreach ($ep in $eps) { Invoke-Adb connect $ep }
Start-Sleep -Seconds 1
Get-AdbDevices | Format-Table Serial, State, Model -AutoSize
