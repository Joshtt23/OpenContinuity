<#
.SYNOPSIS  Smoke test for the UI-automation layer and foldable postures (emulator).
  1. Opens Android Settings, finds 'Display' by text (scrolling), taps it, confirms a Display screen node.
  2. On the emulator, toggles fold/unfold via the emulator console and records 'wm size' per posture.
  Screenshots go to tests\results\screens\ (git-ignored).
#>
[CmdletBinding()]
param([string]$Serial)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $root 'scripts\lib\Galaxy.psm1') -Force
Import-Module (Join-Path $root 'scripts\lib\UiAutomation.psm1') -Force
$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
$shots = Join-Path $root 'tests\results\screens'; New-Item -ItemType Directory -Force $shots | Out-Null
$res = [ordered]@{ test = 'ui-automation-smoke'; class = $facts.Class; build = $facts.Build; at = (Get-Date -Format s); steps = @() }

Invoke-AdbShell $Serial 'input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard' | Out-Null
Invoke-AdbShell $Serial 'am force-stop com.android.settings; am start -W -a android.settings.SETTINGS' | Out-Null
Start-Sleep 2
$node = Invoke-UiScrollFind -Serial $Serial -TextLike 'Display*'
$res.steps += "found '$($node.Text)' at $($node.X),$($node.Y)"
Invoke-UiTap -Serial $Serial -Node $node
Start-Sleep 1
$tree = Get-UiTree -Serial $Serial
$dark = Find-UiNode -Tree $tree -TextLike '*ark theme*'
if (-not $dark) { $dark = Find-UiNode -Tree $tree -TextLike '*ark mode*' }
$res.steps += "display screen dark-theme node: $([bool]$dark)"
Save-Screenshot -Serial $Serial -Path (Join-Path $shots "settings-display-$($facts.Class).png") | Out-Null
Invoke-AdbShell $Serial 'input keyevent KEYCODE_HOME' | Out-Null

if ($facts.IsEmulator) {
  $adb = Get-AdbPath
  foreach ($posture in 'fold', 'unfold') {
    & $adb -s $Serial emu $posture | Out-Null
    Start-Sleep 3
    $size = Invoke-AdbShell $Serial 'wm size'
    $res.steps += "$posture -> $($size -replace "`n", '; ')"
    Save-Screenshot -Serial $Serial -Path (Join-Path $shots "home-$posture.png") | Out-Null
  }
}
$res.pass = [bool]$dark
$out = Join-Path $root "tests\results\ui-smoke-$($facts.Class)-$(Get-Date -Format yyyyMMdd-HHmmss).json"
$res | ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 $out
$res.steps | ForEach-Object { Write-Host "  $_" }
Write-Host "$(if ($res.pass) { 'PASS' } else { 'FAIL' }) ui-automation-smoke -> $out" -ForegroundColor $(if ($res.pass) { 'Green' } else { 'Red' })
if (-not $res.pass) { exit 1 }


