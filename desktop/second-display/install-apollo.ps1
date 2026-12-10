<#
.SYNOPSIS
  Install (or with -Uninstall, remove) Apollo 0.4.6 manually, WITHOUT its SudoVDA driver/certificate and gamepad
  driver. Needs admin. The Fold's display comes from the Virtual Display Driver (install-vdd.ps1).

.DESCRIPTION
  Apollo-0.4.6.exe (sha256 42b2aefaacb3474511517a56b96ee9f0517f30ac38b5dd2fda9fd5b478f5021a, unsigned NSIS) is
  unpacked with 7-Zip into C:\Program Files\Apollo. Skipped on purpose: drivers\sudovda\install.bat (adds a self-signed
  code-signing cert to Root + TrustedPublisher), scripts\install-gamepad.ps1 / vigembus_installer.exe.
  Done: Apollo's own scripts\install-service.bat (service "ApolloService" -> tools\sunshinesvc.exe), set to start
  automatically; firewall: inbound allow for sunshine.exe, TCP+UDP, remote LocalSubnet only, Private+Domain profiles
  plus Public (this PC's Ethernet is classed Public) but still LocalSubnet-only.
  Changes are appended to backups\bootstrap-changes.log.
#>
param([switch]$Uninstall, [string]$Installer = (Join-Path $env:USERPROFILE 'cg-untrusted\second-display\Apollo-0.4.6.exe'))
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:ProgramFiles 'Apollo'
$rule = 'CustomGalaxy Apollo'
$log = Join-Path $PSScriptRoot '..\..\backups\bootstrap-changes.log'
function Write-Log([string]$m) {
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0} apollo {1}" -f (Get-Date -Format s), $m)
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Run elevated.' }

if ($Uninstall) {
    if (Get-Service ApolloService -ErrorAction SilentlyContinue) { Stop-Service ApolloService -Force -ErrorAction SilentlyContinue; sc.exe delete ApolloService | Out-Null; Write-Log 'removed service ApolloService' }
    Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    Write-Log "removed firewall rule $rule"
    if (Test-Path $app) { Remove-Item -LiteralPath $app -Recurse -Force; Write-Log "removed $app" }
    'Apollo removed (its settings in %LOCALAPPDATA%\SudoMaker\Apollo are kept).'
    return
}

$hash = (Get-FileHash $Installer -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne '42b2aefaacb3474511517a56b96ee9f0517f30ac38b5dd2fda9fd5b478f5021a') { throw "unexpected installer hash $hash" }
$sevenZip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
if (-not (Test-Path (Join-Path $app 'sunshine.exe'))) {
& $sevenZip x -y "-o$app" $Installer '-x!$PLUGINSDIR' '-x!Uninstall.exe' '-xr!sudovda' '-x!scripts\vigembus_installer.exe' '-x!scripts\install-gamepad.ps1' | Out-Null
if ($LASTEXITCODE) { throw "7-Zip failed ($LASTEXITCODE)" }
Write-Log "unpacked Apollo 0.4.6 to $app (without SudoVDA, gamepad driver)"
}

# the .bat stops/deletes a legacy service first; those "not found" errors are expected
$ErrorActionPreference = 'Continue'
& cmd /c "`"$app\scripts\install-service.bat`" 2>&1" | Out-Host
$ErrorActionPreference = 'Stop'
if (-not (Get-Service ApolloService -ErrorAction SilentlyContinue)) { throw 'ApolloService was not created' }
sc.exe config ApolloService start= auto | Out-Null
Write-Log 'service ApolloService installed (auto start)'

$exe = Join-Path $app 'sunshine.exe'
Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
foreach ($proto in 'TCP', 'UDP') {
    New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol $proto -Program $exe -RemoteAddress LocalSubnet -Profile Any `
        -Description 'Apollo game/desktop stream to the Fold (Artemis). LAN only. CustomGalaxy desktop\second-display.' | Out-Null
}
Write-Log "firewall rule $rule (TCP+UDP, $exe, LocalSubnet)"
Start-Sleep 4
Get-Service ApolloService | Format-Table Status, StartType, DisplayName -AutoSize | Out-String
