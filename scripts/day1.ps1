<#
.SYNOPSIS  Day-one setup for the Fold: identify -> back up -> preview -> (approve) -> apply -> verify -> checklist.
.DESCRIPTION
  Run after Smart Switch and software updates, with USB or Wireless debugging on (Auto Blocker off).
  Nothing changes on the phone until you type YES at the preview. Undo everything with:
    .\scripts\rollback.ps1
  Profiles applied: android-base, ios-inspired, samsung-one-ui, foldable, privacy.
  (communication / ai-assistants / continuity / development are applied separately once their apps exist.)
.EXAMPLE  .\scripts\day1.ps1
.EXAMPLE  .\scripts\day1.ps1 -Profiles android-base,ios-inspired -Serial 192.168.1.80:41234
#>
[CmdletBinding()]
param(
  [string]$Serial,
  [string[]]$Profiles = @('android-base', 'ios-inspired', 'samsung-one-ui', 'foldable', 'privacy'),
  [switch]$IncludeUnverified
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force
function Section($t) { Write-Host "`n=== $t ===" -ForegroundColor Cyan }

Section '1/6 Find the phone'
if (-not $Serial -and -not @(Get-AdbDevices | Where-Object State -eq 'device')) { & (Join-Path $PSScriptRoot 'connect-wireless.ps1') | Out-Null }
$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
Write-Host ("{0} {1} | Android {2} | One UI {3} | build {4}" -f $facts.Manufacturer, $facts.Model, $facts.Android, $facts.OneUi, $facts.Build)
if ($facts.Class -ne 'fold') {
  Write-Warning "This is a '$($facts.Class)', not the Fold."
  if ((Read-Host 'Continue anyway? (yes/no)') -ne 'yes') { return }
}
if ($facts.KnoxWarrantyBit -and $facts.KnoxWarrantyBit -ne '0') { Write-Warning "Knox warranty bit = $($facts.KnoxWarrantyBit) (expected 0)" }

Section '2/6 Record device + back up current settings'
& (Join-Path $PSScriptRoot 'detect-device.ps1') -Serial $Serial | Out-Null
$snap = & (Join-Path $PSScriptRoot 'backup.ps1') -Serial $Serial -Label 'day1' | Select-Object -Last 1
Write-Host "Backup: $snap"

Section '3/6 Preview (nothing changes yet)'
$common = @{ Profile = $Profiles; Serial = $Serial; IncludeUnverified = $IncludeUnverified }
& (Join-Path $PSScriptRoot 'deploy.ps1') @common -WhatIf -SkipBackup

if ((Read-Host "`nApply these changes? Type YES to continue") -ne 'YES') { Write-Host 'Stopped. Nothing was changed.'; return }

Section '4/6 Apply'
& (Join-Path $PSScriptRoot 'deploy.ps1') @common -SkipBackup -Confirm:$false

Section '5/6 Verify'
$res = Join-Path (Get-RepoRoot) "tests\results\verify-day1-$($facts.Class)-$(Get-Date -Format yyyyMMdd-HHmmss).json"
& (Join-Path $PSScriptRoot 'verify.ps1') -Profile $Profiles -Serial $Serial -IncludeUnverified:$IncludeUnverified -ResultsFile $res

Section '6/6 Your hands-on checklist'
$n = 1
foreach ($p in $Profiles) {
  $prof = Get-GalaxyProfile $p
  if (-not $prof.PSObject.Properties['manual']) { continue }
  foreach ($m in @($prof.manual)) { if (Test-ItemApplies $m $facts) { Write-Host ("{0,2}. {1}" -f $n++, $m.instruction) } }
}
if ((Read-Host "`nApply the iOS-inspired look (scripts\apply-look.ps1) now? (yes/no)") -eq 'yes') {
  Section 'Optional: iOS-inspired look'
  & (Join-Path $PSScriptRoot 'apply-look.ps1') -Serial $Serial
}

Write-Host "`nUndo everything from today: .\scripts\rollback.ps1 -Serial $Serial" -ForegroundColor Green
Write-Host 'Then: turn Auto Blocker back on (Settings > Security and privacy).' -ForegroundColor Green
