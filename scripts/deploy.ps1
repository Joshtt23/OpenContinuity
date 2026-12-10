<#
.SYNOPSIS  Apply one or more configuration profiles to a device, journaling every change.
.DESCRIPTION
  For each applicable item in each profile:
    settings : read current -> skip if already equal -> journal original -> write -> read back.
    commands : run 'check' first (skip if 'expect' already matches) -> journal 'revert' -> run 'apply'.
    packages : report missing; with -OpenStore, open the Play/Galaxy Store page for the user to tap Install.
    manual   : printed as a checklist (things with no safe programmatic path).
  Items are filtered by appliesTo (any|samsung|emulator|fold|tablet), minSdk, and by confidence:
  'unverified' items are skipped unless -IncludeUnverified.
  A snapshot (backup.ps1) is always taken first. The journal is written after every change, so
  rollback.ps1 works even if a run is interrupted.
.EXAMPLE  .\scripts\deploy.ps1 -Profile android-base,ios-inspired -WhatIf
.EXAMPLE  .\scripts\deploy.ps1 -Profile ios-inspired -Serial emulator-5554
#>
[CmdletBinding(SupportsShouldProcess)]
param(
  [Parameter(Mandatory)][string[]]$Profile,
  [string]$Serial,
  [switch]$IncludeUnverified,
  [switch]$OpenStore,
  [switch]$SkipBackup
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force
$Profile = @($Profile | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
Write-Host ("Device: {0} {1} | Android {2} (SDK {3}) | One UI {4} | class={5}" -f $facts.Manufacturer, $facts.Model, $facts.Android, $facts.Sdk, $(if ($facts.OneUi) { $facts.OneUi } else { 'n/a' }), $facts.Class) -ForegroundColor Cyan

$dry = -not $PSCmdlet.ShouldProcess($facts.Model, 'apply profiles')
if (-not $dry -and -not $SkipBackup) { $snap = & (Join-Path $PSScriptRoot 'backup.ps1') -Serial $Serial -Label 'pre-deploy' | Select-Object -Last 1 }

$journalDir = Join-Path (Get-DeviceBackupRoot $facts) 'journals'
New-Item -ItemType Directory -Force $journalDir | Out-Null
$journalPath = Join-Path $journalDir ((Get-Date -Format 'yyyyMMdd-HHmmss') + '.json')
$journal = [ordered]@{ device = $facts.DeviceId; model = $facts.Model; build = $facts.Build; profiles = $Profile; startedAt = (Get-Date -Format s); snapshot = $snap; entries = @() }
function Save-Journal { if (-not $dry) { $journal | ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8 $journalPath } }

$report = New-Object System.Collections.Generic.List[object]
function Add-Row($p, $id, $status, $detail) { $report.Add([pscustomobject]@{ Profile = $p; Item = $id; Status = $status; Detail = $detail }) }

foreach ($name in $Profile) {
  $prof = Get-GalaxyProfile $name
  # ---- settings ----
  foreach ($s in @($prof.settings)) {
    if (-not $s) { continue }
    $id = "$($s.namespace)/$($s.key)"
    if (-not (Test-ItemApplies $s $facts)) { Add-Row $name $id 'n/a' "appliesTo=$($s.appliesTo -join ',')"; continue }
    if ($s.confidence -eq 'blocked') { Add-Row $name $id 'skipped' 'blocked (see source)'; continue }
    if ($s.confidence -eq 'unverified' -and -not $IncludeUnverified) { Add-Row $name $id 'skipped' 'unverified (use -IncludeUnverified on a test device)'; continue }
    $cur = Get-AndroidSetting $Serial $s.namespace $s.key
    $want = [string]$s.value
    if ($cur -eq $want) { Add-Row $name $id 'ok' "already $want"; continue }
    if ($dry) { Add-Row $name $id 'would-set' "'$cur' -> '$want'"; continue }
    $entry = [ordered]@{ type = 'setting'; profile = $name; namespace = $s.namespace; key = $s.key; original = $cur; value = $want; at = (Get-Date -Format s) }
    $journal.entries += $entry; Save-Journal
    try {
      Set-AndroidSetting $Serial $s.namespace $s.key $want
      $after = Get-AndroidSetting $Serial $s.namespace $s.key
      $entry.verified = ($after -eq $want)
      Add-Row $name $id $(if ($entry.verified) { 'set' } else { 'NOT-STICKY' }) "'$cur' -> '$after'"
    } catch { $entry.error = "$_"; Add-Row $name $id 'FAILED' "$_" }
    Save-Journal
  }
  # ---- commands ----
  foreach ($c in @($prof.commands)) {
    if (-not $c) { continue }
    if (-not (Test-ItemApplies $c $facts)) { Add-Row $name $c.id 'n/a' ''; continue }
    if ($c.confidence -eq 'blocked') { Add-Row $name $c.id 'skipped' 'blocked (see source)'; continue }
    if ($c.confidence -eq 'unverified' -and -not $IncludeUnverified) { Add-Row $name $c.id 'skipped' 'unverified'; continue }
    $before = if ($c.check) { Invoke-AdbShell $Serial $c.check } else { '' }
    if ($c.expect -and $before -match $c.expect) { Add-Row $name $c.id 'ok' 'already in desired state'; continue }
    if ($dry) { Add-Row $name $c.id 'would-run' $c.apply; continue }
    # stateKeys: raw settings the command mutates, captured so rollback restores the exact prior state
    $state = @()
    if ($c.PSObject.Properties['stateKeys']) {
      foreach ($k in @($c.stateKeys)) { $state += [ordered]@{ namespace = $k.namespace; key = $k.key; original = (Get-AndroidSetting $Serial $k.namespace $k.key) } }
    }
    $entry = [ordered]@{ type = 'command'; profile = $name; id = $c.id; apply = $c.apply; revert = $c.revert; before = $before; state = $state; at = (Get-Date -Format s) }
    $journal.entries += $entry; Save-Journal
    $out = Invoke-AdbShell $Serial $c.apply
    $after = if ($c.check) { Invoke-AdbShell $Serial $c.check } else { $out }
    # some system changes settle asynchronously (e.g. navbar overlay -> navigation_mode); poll up to ~6 s
    for ($i = 0; $c.check -and $c.expect -and $after -notmatch $c.expect -and $i -lt 12; $i++) {
      Start-Sleep -Milliseconds 500; $after = Invoke-AdbShell $Serial $c.check
    }
    $entry.verified = (-not $c.expect) -or ($after -match $c.expect)
    Add-Row $name $c.id $(if ($entry.verified) { 'ran' } else { 'NOT-VERIFIED' }) $after
    Save-Journal
  }
  # ---- packages ----
  if ($prof.PSObject.Properties['packages']) {
    $installed = (Invoke-AdbShell $Serial 'pm list packages') -split "`n" | ForEach-Object { $_ -replace '^package:', '' }
    foreach ($p in @($prof.packages)) {
      if (-not (Test-ItemApplies $p $facts)) { continue }
      if ($installed -contains $p.package) { Add-Row $name $p.package 'installed' $p.purpose; continue }
      Add-Row $name $p.package 'missing' "$($p.store): $($p.purpose)"
      if ($OpenStore -and -not $dry) {
        $uri = if ($p.store -eq 'galaxy') { "samsungapps://ProductDetail/$($p.package)" } else { "market://details?id=$($p.package)" }
        Invoke-AdbShell $Serial "am start -a android.intent.action.VIEW -d '$uri'" | Out-Null
        Read-Host "Install $($p.package) on the device, then press Enter"
      }
    }
  }
  # ---- manual ----
  if ($prof.PSObject.Properties['manual']) { foreach ($m in @($prof.manual)) { if (Test-ItemApplies $m $facts) { Add-Row $name $m.id 'MANUAL' $m.instruction } } }
}

$journal.finishedAt = (Get-Date -Format s); Save-Journal
$report | Format-Table -AutoSize -Wrap | Out-Host
if ($dry) { Write-Host 'Dry run (-WhatIf): nothing changed.' -ForegroundColor Yellow }
else { Write-Host "Journal: $journalPath`nRollback: .\scripts\rollback.ps1 -Journal `"$journalPath`"" -ForegroundColor Green }
