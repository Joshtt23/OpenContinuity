<#
.SYNOPSIS
  Create (idempotently) the foldable test AVD.
.DESCRIPTION
  Stock Android emulator cannot run One UI. This AVD approximates the Fold8 Ultra form factor
  (Android 17 / API 37, Google Play, two-posture foldable) for layout, app, automation and
  deploy/backup/rollback testing. It uses the built-in pixel_10_pro_fold hardware profile because
  the emulator's hinge/posture regions are tied to the device definition; Fold8 Ultra metrics
  (main 2504x2256, cover 2520x1080, ~420 dpi) are recorded in emulator\README.md for reference.
#>
[CmdletBinding()]
param(
  [string]$Name = 'galaxy-fold-api37',
  [string]$Device = 'pixel_10_pro_fold',
  [string]$Image = 'system-images;android-37.0;google_apis_playstore;x86_64',
  [int]$RamMb = 6144,
  [switch]$Recreate
)
$ErrorActionPreference = 'Continue'
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
$avdmanager = "$sdk\cmdline-tools\latest\bin\avdmanager.bat"
$avdDir = "$env:USERPROFILE\.android\avd\$Name.avd"

if ((Test-Path $avdDir) -and -not $Recreate) { Write-Host "AVD '$Name' exists (use -Recreate to rebuild)"; return }
if ($Recreate) { & $avdmanager delete avd -n $Name 2>$null | Out-Null }

'no' | & $avdmanager create avd -n $Name -k $Image -d $Device --force 2>&1 | Where-Object { $_ -notmatch '^\s*\[|deprecated|Android CLI|android sdk|d.android.com' }
if (-not (Test-Path "$avdDir\config.ini")) { throw "AVD creation failed" }

# Tune config.ini (only keys we own; everything else stays as the device profile set it)
$cfgPath = "$avdDir\config.ini"
$cfg = [ordered]@{}
Get-Content $cfgPath | ForEach-Object { if ($_ -match '^\s*([^=]+?)\s*=\s*(.*)$') { $cfg[$matches[1]] = $matches[2] } }
$overrides = [ordered]@{
  'hw.ramSize'          = "$RamMb"
  'hw.keyboard'         = 'yes'     # type from the PC keyboard
  'hw.gpu.enabled'      = 'yes'
  'hw.gpu.mode'         = 'host'    # host GPU (needs a recent NVIDIA/AMD driver)
  'disk.dataPartition.size' = '16G'
  'fastboot.forceColdBoot'  = 'no'  # allow quickboot snapshots
  'showDeviceFrame'     = 'yes'
}
foreach ($k in $overrides.Keys) { $cfg[$k] = $overrides[$k] }
($cfg.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) | Set-Content -Encoding ascii $cfgPath
Write-Host "Created AVD '$Name' ($Device, $Image)"
