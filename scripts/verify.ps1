<#
.SYNOPSIS  Compare a device against profiles without changing anything. Exit code 1 on drift.
.EXAMPLE   .\scripts\verify.ps1 -Profile android-base,ios-inspired
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string[]]$Profile, [string]$Serial, [switch]$IncludeUnverified, [string]$ResultsFile)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force
$Profile = @($Profile | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
$rows = foreach ($name in $Profile) {
  $prof = Get-GalaxyProfile $name
  foreach ($s in @($prof.settings)) {
    if (-not $s -or -not (Test-ItemApplies $s $facts)) { continue }
    if ($s.confidence -eq 'blocked' -or ($s.confidence -eq 'unverified' -and -not $IncludeUnverified)) { continue }
    $cur = Get-AndroidSetting $Serial $s.namespace $s.key
    [pscustomobject]@{ Profile = $name; Item = "$($s.namespace)/$($s.key)"; Expected = [string]$s.value; Actual = $cur; Pass = ($cur -eq [string]$s.value) }
  }
  foreach ($c in @($prof.commands)) {
    if (-not $c -or -not $c.check -or -not (Test-ItemApplies $c $facts)) { continue }
    if ($c.confidence -eq 'blocked' -or ($c.confidence -eq 'unverified' -and -not $IncludeUnverified)) { continue }
    $out = Invoke-AdbShell $Serial $c.check
    [pscustomobject]@{ Profile = $name; Item = $c.id; Expected = $c.expect; Actual = ($out -split "`n")[0]; Pass = ($out -match $c.expect) }
  }
}
$rows | Format-Table -AutoSize | Out-Host
$fail = @($rows | Where-Object { -not $_.Pass })
if ($ResultsFile) {
  [ordered]@{ device = $facts.DeviceId; class = $facts.Class; model = $facts.Model; build = $facts.Build; oneUi = $facts.OneUi; at = (Get-Date -Format s); profiles = $Profile; passed = @($rows).Count - $fail.Count; failed = $fail.Count; rows = $rows } |
    ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $ResultsFile
}
Write-Host ("{0} checks, {1} drifted" -f @($rows).Count, $fail.Count) -ForegroundColor $(if ($fail) { 'Yellow' } else { 'Green' })
if ($fail) { exit 1 }
