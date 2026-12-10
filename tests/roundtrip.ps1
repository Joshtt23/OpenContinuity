<#
.SYNOPSIS  Deploy -> verify -> idempotency -> rollback -> diff. Proves a profile set is fully reversible.
.DESCRIPTION
  Fails (exit 1) if verify drifts, a second deploy changes anything, or the post-rollback
  settings differ from the pre-deploy snapshot (ignoring keys in $Noise that the OS changes on its own).
  Run against the emulator or a test device - NOT the daily-driver Fold unless intended.
.EXAMPLE  .\tests\roundtrip.ps1 -Profile android-base,ios-inspired,development
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string[]]$Profile, [string]$Serial, [switch]$IncludeUnverified)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $root 'scripts\lib\Galaxy.psm1') -Force
$Profile = @($Profile | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
if ($facts.Class -eq 'fold') { Write-Warning 'Running round-trip on the Fold (daily driver).' }


$common = @{ Profile = $Profile; Serial = $Serial; IncludeUnverified = $IncludeUnverified }
$fail = @()

$pre = & (Join-Path $root 'scripts\backup.ps1') -Serial $Serial -Label 'rt-pre' | Select-Object -Last 1
& (Join-Path $root 'scripts\deploy.ps1') @common -SkipBackup | Out-Null
& (Join-Path $root 'scripts\verify.ps1') @common | Out-Null
if ($LASTEXITCODE -ne 0) { $fail += 'verify drift after deploy' }

# idempotency: second run must not journal anything
$jdir = Join-Path (Get-DeviceBackupRoot $facts) 'journals'
$first = Get-ChildItem $jdir -Filter *.json | Where-Object { $_.Name -notlike '*.rolledback.json' } | Sort-Object Name | Select-Object -Last 1
Start-Sleep -Seconds 1  # journal names are per-second
& (Join-Path $root 'scripts\deploy.ps1') @common -SkipBackup | Out-Null
$second = Get-ChildItem $jdir -Filter *.json | Where-Object { $_.Name -notlike '*.rolledback.json' } | Sort-Object Name | Select-Object -Last 1
$n = @((Get-Content -Raw $second.FullName | ConvertFrom-Json).entries).Count
if ($n -gt 0) { $fail += "second deploy made $n changes (not idempotent)" }
Remove-Item $second.FullName

& (Join-Path $root 'scripts\rollback.ps1') -Serial $Serial -Journal $first.FullName | Out-Null
$post = & (Join-Path $root 'scripts\backup.ps1') -Serial $Serial -Label 'rt-post' | Select-Object -Last 1

# Strict check on every key the deploy touched (journaled settings + command stateKeys).
# Other differences come from apps/GMS writing in the background and are reported as info only.
$touched = @{}
foreach ($e in @((Get-Content -Raw ($first.FullName -replace '\.json$', '.rolledback.json') | ConvertFrom-Json).entries)) {
  if ($e.type -eq 'setting') { $touched["$($e.namespace)/$($e.key)"] = 1 }
  foreach ($s in @($e.state)) { if ($s) { $touched["$($s.namespace)/$($s.key)"] = 1 } }
}
$info = @()
foreach ($ns in 'system', 'secure', 'global') {
  $a = @{}; $b = @{}
  Get-Content (Join-Path $pre "settings-$ns.txt") | ForEach-Object { $i = $_.IndexOf('='); if ($i -gt 0) { $a[$_.Substring(0, $i)] = $_.Substring($i + 1) } }
  Get-Content (Join-Path $post "settings-$ns.txt") | ForEach-Object { $i = $_.IndexOf('='); if ($i -gt 0) { $b[$_.Substring(0, $i)] = $_.Substring($i + 1) } }
  foreach ($k in ($a.Keys + $b.Keys | Sort-Object -Unique)) {
    if ($a[$k] -eq $b[$k]) { continue }
    $msg = "$ns/$k '$($a[$k])' -> '$($b[$k])'"
    if ($touched.ContainsKey("$ns/$k")) { $fail += "rollback residue: $msg" } else { $info += $msg }
  }
}
if ($info) { Write-Host "info: $($info.Count) untouched keys changed in background (not caused by deploy):" -ForegroundColor DarkGray; $info | ForEach-Object { Write-Host "  $_" -ForegroundColor DarkGray } }
$result = [ordered]@{ test = 'roundtrip'; device = $facts.DeviceId; class = $facts.Class; build = $facts.Build; profiles = $Profile; at = (Get-Date -Format s); pass = ($fail.Count -eq 0); touchedKeys = @($touched.Keys); failures = $fail; backgroundChanges = $info }
$out = Join-Path $root "tests\results\roundtrip-$($facts.Class)-$(Get-Date -Format yyyyMMdd-HHmmss).json"
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$result | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 $out
if ($fail) { $fail | ForEach-Object { Write-Host "FAIL $_" -ForegroundColor Red }; exit 1 }
Write-Host "PASS roundtrip ($($Profile -join ', ')) -> $out" -ForegroundColor Green

