<#
.SYNOPSIS
  Install (or with -Uninstall, remove) FoldLink, the PC half of the Fold <-> PC link (ADR-0006).

.DESCRIPTION
  * Publishes FoldLink (.NET 8) to %LOCALAPPDATA%\Programs\CustomGalaxy\FoldLink.
  * Starts it at sign-in (HKCU Run value "CustomGalaxy FoldLink").
  * One inbound firewall rule, "CustomGalaxy FoldLink": TCP 47821 for that exe, local subnet only (the home network
    is classed Public here, so the rule covers every profile but never accepts from outside the subnet). This step
    needs one UAC prompt. It also removes the broad rules Windows' own "allow access" prompt creates for FoldLink.exe.
  Changes are appended to backups\bootstrap-changes.log (git-ignored).
  Pairing keys and the PC certificate live in %LOCALAPPDATA%\CustomGalaxy\FoldLink (-Uninstall keeps them; delete
  that folder to make every phone pair again).
#>
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:LOCALAPPDATA 'Programs\CustomGalaxy\FoldLink'
$exe = Join-Path $app 'FoldLink.exe'
$proj = Join-Path $PSScriptRoot 'FoldLink\FoldLink.csproj'
$log = Join-Path $PSScriptRoot '..\..\backups\bootstrap-changes.log'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'CustomGalaxy FoldLink'
$rule = 'CustomGalaxy FoldLink'

function Write-Log([string]$msg) {
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0} foldlink {1}" -f (Get-Date -Format s), $msg)
}

# firewall changes run elevated in a child PowerShell (one UAC prompt)
function Invoke-Elevated([string]$script) {
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
    $p = Start-Process powershell -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand', $enc
    if ($p.ExitCode) { throw "elevated step failed ($($p.ExitCode))" }
}

$removePromptRules = @'
Get-NetFirewallApplicationFilter | Where-Object { $_.Program -like '*\foldlink.exe' } | Get-NetFirewallRule |
    Where-Object { $_.DisplayName -ne 'CustomGalaxy FoldLink' } | Remove-NetFirewallRule
'@

Get-Process FoldLink -ErrorAction SilentlyContinue | Stop-Process -Force

if ($Uninstall) {
    if (Get-ItemProperty -Path $runKey -Name $runName -ErrorAction SilentlyContinue) { Remove-ItemProperty -Path $runKey -Name $runName; Write-Log "removed Run $runName" }
    Invoke-Elevated ("Get-NetFirewallRule -DisplayName '$rule' -ErrorAction SilentlyContinue | Remove-NetFirewallRule`n" + $removePromptRules)
    Write-Log "removed firewall rule $rule"
    if (Test-Path -LiteralPath $app) { Remove-Item -LiteralPath $app -Recurse -Force; Write-Log "removed $app" }
    'FoldLink removed (pairing data kept in %LOCALAPPDATA%\CustomGalaxy\FoldLink).'
    return
}

& dotnet publish $proj -c Release -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Write-Log "published $app"

Invoke-Elevated (@"
Get-NetFirewallRule -DisplayName '$rule' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName '$rule' -Description 'FoldLink: the paired Fold connects here (TLS, pinned certificate). CustomGalaxy desktop\foldlink.' ``
    -Direction Inbound -Action Allow -Protocol TCP -LocalPort 47821 -Program '$exe' -RemoteAddress LocalSubnet -Profile Any | Out-Null
"@ + "`n" + $removePromptRules)
Write-Log "firewall rule $rule (TCP 47821, LocalSubnet, $exe)"

Set-ItemProperty -Path $runKey -Name $runName -Value ('"{0}"' -f $exe)
Write-Log "Run $runName"
Start-Process $exe
"FoldLink installed and running: $exe (starts at sign-in)"
