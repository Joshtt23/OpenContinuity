<#
.SYNOPSIS
  Install (or with -Uninstall, remove) the Virtual Display Driver (MttVDD) used to make the Fold a second display.
  Needs admin (run elevated). Nothing is added to Trusted Root / Trusted Publishers.

.DESCRIPTION
  Option 1 of research/continuity/inner-screen-second-display-2026-12-03.md (owner-approved 2026-12-03):
  * Driver: VirtualDrivers/Virtual-Display-Driver 26.12.3, "VirtualDisplayDriver-x64.Driver.Only.zip"
    (sha256 9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066), MttVDD.cat/.dll signed by
    SignPath Foundation via GlobalSign GCC R45 CodeSigning CA 2020, DigiCert-timestamped (signtool verify /pa: OK).
    It is a UMDF IddCx driver (user mode, WUDFHost), not a kernel driver.
  * Device node: nefconc.exe (Nefarius Software Solutions, DigiCert EV-signed), taken from the Apollo 0.4.6 package.
    Apollo's own SudoVDA driver and its install.bat (which adds a self-signed cert to Root) are NOT used.
  * Settings: C:\VirtualDisplayDriver\vdd_settings.xml (the driver's default settings path), with the Fold's
    inner screen 2256x2504 (and landscape 2504x2256) and cover screen 1080x2520/2520x1080 at 60/120 Hz, 1 monitor.
  Source files stay outside the repo (untrusted-code rule): -Source, default %USERPROFILE%\cg-untrusted\second-display.
  The driver package is copied to C:\Program Files\CustomGalaxy\VirtualDisplay (admin-only writable).
  Every change is appended to backups\bootstrap-changes.log. -Uninstall removes the device node and the driver package.
#>
param([switch]$Uninstall, [string]$Source = (Join-Path $env:USERPROFILE 'cg-untrusted\second-display'))
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:ProgramFiles 'CustomGalaxy\VirtualDisplay'
$nef = Join-Path $app 'nefconc.exe'
$hwid = 'Root\MttVDD'
$displayClass = '4D36E968-E325-11CE-BFC1-08002BE10318'
$settingsDir = 'C:\VirtualDisplayDriver'
$log = Join-Path $PSScriptRoot '..\..\backups\bootstrap-changes.log'
function Write-Log([string]$m) {
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0} second-display {1}" -f (Get-Date -Format s), $m)
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Run elevated (it installs a device driver).' }

function Get-OemInf {
    # the oemNN.inf that Windows assigned to MttVDD
    $cur = $null
    foreach ($l in (pnputil /enum-drivers) -split "`r?`n") {
        if ($l -match 'Published Name\s*:\s*(oem\d+\.inf)') { $cur = $Matches[1] }
        elseif ($l -match 'Original Name\s*:\s*mttvdd\.inf' -and $cur) { return $cur }
    }
}

if ($Uninstall) {
    if (Test-Path $nef) { & $nef --remove-device-node --hardware-id $hwid --class-guid $displayClass | Out-Host; Write-Log "removed device node $hwid" }
    $oem = Get-OemInf
    if ($oem) { pnputil /delete-driver $oem /uninstall /force | Out-Host; Write-Log "deleted driver package $oem" }
    if (Test-Path $app) { Remove-Item -LiteralPath $app -Recurse -Force; Write-Log "removed $app" }
    'Virtual Display Driver removed (settings in C:\VirtualDisplayDriver kept).'
    return
}

# verify the inputs again (they live in a user-writable folder)
$drv = Join-Path $Source 'vdd\ex'
foreach ($f in 'MttVDD.cat', 'MttVDD.dll') {
    $s = Get-AuthenticodeSignature (Join-Path $drv $f)
    if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'CN=SignPath Foundation') { throw "$f signature is not a valid SignPath Foundation signature ($($s.Status))" }
}
$nefSrc = Join-Path $Source 'apollo-extracted\drivers\sudovda\nefconc.exe'
$s = Get-AuthenticodeSignature $nefSrc
if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'CN=Nefarius Software Solutions') { throw "nefconc.exe signature check failed ($($s.Status))" }

New-Item -ItemType Directory -Force $app | Out-Null
Copy-Item -Force (Join-Path $drv 'MttVDD.inf'), (Join-Path $drv 'MttVDD.cat'), (Join-Path $drv 'MttVDD.dll'), $nefSrc $app
Write-Log "copied driver package + nefconc to $app"

# settings: the Fold's screens, one monitor
New-Item -ItemType Directory -Force $settingsDir | Out-Null
$xml = [xml](Get-Content -Raw (Join-Path $drv 'vdd_settings.xml'))
$res = $xml.vdd_settings.resolutions
$res.RemoveAll()
foreach ($r in @(@(2256, 2504), @(2504, 2256), @(1080, 2520), @(2520, 1080), @(1920, 1080))) {
    foreach ($hz in 60, 120) {
        $e = $xml.CreateElement('resolution')
        foreach ($kv in @(@('width', $r[0]), @('height', $r[1]), @('refresh_rate', $hz))) { $c = $xml.CreateElement($kv[0]); $c.InnerText = "$($kv[1])"; [void]$e.AppendChild($c) }
        [void]$res.AppendChild($e)
    }
}
$xml.vdd_settings.monitors.count = '1'
$xml.Save((Join-Path $settingsDir 'vdd_settings.xml'))
Write-Log "wrote $settingsDir\vdd_settings.xml (Fold inner/cover resolutions, 1 monitor)"

# device node + driver
& (Join-Path $app 'nefconc.exe') --remove-device-node --hardware-id $hwid --class-guid $displayClass 2>$null | Out-Null
& (Join-Path $app 'nefconc.exe') --create-device-node --class-name Display --class-guid $displayClass --hardware-id $hwid | Out-Host
if ($LASTEXITCODE) { throw "create-device-node failed ($LASTEXITCODE)" }
& (Join-Path $app 'nefconc.exe') --install-driver --inf-path (Join-Path $app 'MttVDD.inf') | Out-Host
if ($LASTEXITCODE) { throw "install-driver failed ($LASTEXITCODE)" }
Write-Log "installed MttVDD driver on device node $hwid ($(Get-OemInf))"
Start-Sleep 3
Get-PnpDevice -Class Display | Where-Object { $_.HardwareID -contains $hwid -or $_.FriendlyName -match 'Virtual Display' } | Format-Table Status, FriendlyName, InstanceId -AutoSize | Out-String
