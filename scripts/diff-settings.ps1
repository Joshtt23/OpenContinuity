<#
.SYNOPSIS  The "diff method": find which settings keys a UI toggle changes.
.DESCRIPTION
  1. Run with -Before: takes a snapshot.
  2. Flip ONE toggle on the device (e.g. Navigation bar -> Swipe gestures).
  3. Run with -After: takes a second snapshot and prints added/removed/changed keys.
  Or pass two snapshot directories with -A / -B.
  Findings go in research\samsung-one-ui\discovered-keys.md and then into a profile.
.EXAMPLE  .\scripts\diff-settings.ps1 -Before ; <flip toggle> ; .\scripts\diff-settings.ps1 -After
#>
[CmdletBinding(DefaultParameterSetName = 'live')]
param(
  [Parameter(ParameterSetName = 'live')][switch]$Before,
  [Parameter(ParameterSetName = 'live')][switch]$After,
  [Parameter(ParameterSetName = 'dirs')][string]$A,
  [Parameter(ParameterSetName = 'dirs')][string]$B,
  [string]$Serial
)
$ErrorActionPreference = 'Stop'
$state = Join-Path $env:TEMP 'galaxy-diff-before.txt'
if ($Before) { $d = & (Join-Path $PSScriptRoot 'backup.ps1') -Serial $Serial -Label 'diff-before' | Select-Object -Last 1; Set-Content $state $d; Write-Host 'Now flip ONE setting on the device, then run with -After.'; return }
if ($After) { $A = Get-Content $state; $B = & (Join-Path $PSScriptRoot 'backup.ps1') -Serial $Serial -Label 'diff-after' | Select-Object -Last 1 }

function Read-Settings($dir, $ns) {
  $h = @{}
  foreach ($l in Get-Content (Join-Path $dir "settings-$ns.txt")) { $i = $l.IndexOf('='); if ($i -gt 0) { $h[$l.Substring(0, $i)] = $l.Substring($i + 1) } }
  $h
}
$rows = foreach ($ns in 'system', 'secure', 'global') {
  $x = Read-Settings $A $ns; $y = Read-Settings $B $ns
  foreach ($k in ($x.Keys + $y.Keys | Sort-Object -Unique)) {
    if ($x[$k] -ne $y[$k]) { [pscustomobject]@{ Namespace = $ns; Key = $k; Before = $x[$k]; After = $y[$k] } }
  }
}
if ($rows) { $rows | Format-Table -AutoSize -Wrap } else { Write-Host 'No settings-provider changes (the toggle may live in app-private storage).' -ForegroundColor Yellow }
