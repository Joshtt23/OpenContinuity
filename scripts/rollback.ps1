<#
.SYNOPSIS  Undo a deploy journal (device) or the bootstrap environment changes (PC).
.DESCRIPTION
  -Journal <path> : restore every journaled setting to its original value in reverse order
                    (original = null -> 'settings delete'), and run each command's 'revert'.
                    Defaults to the newest journal for the connected device.
  -Bootstrap      : remove the user-scope ANDROID_HOME/ANDROID_SDK_ROOT variables and the SDK
                    PATH entries that bootstrap.ps1 added. Installed files are left in place
                    (delete %LOCALAPPDATA%\Android\Sdk manually if wanted; winget uninstall for tools).
.EXAMPLE  .\scripts\rollback.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param([string]$Journal, [string]$Serial, [switch]$Bootstrap)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force

if ($Bootstrap) {
  $sdk = [Environment]::GetEnvironmentVariable('ANDROID_HOME', 'User')
  foreach ($n in 'ANDROID_HOME', 'ANDROID_SDK_ROOT') {
    if ([Environment]::GetEnvironmentVariable($n, 'User') -and $PSCmdlet.ShouldProcess($n, 'remove user env var')) { [Environment]::SetEnvironmentVariable($n, $null, 'User') }
  }
  if ($sdk) {
    $p = [Environment]::GetEnvironmentVariable('Path', 'User')
    $keep = $p -split ';' | Where-Object { $_ -and -not $_.StartsWith($sdk, 'OrdinalIgnoreCase') }
    if (($keep -join ';') -ne $p -and $PSCmdlet.ShouldProcess('User PATH', 'remove SDK entries')) { [Environment]::SetEnvironmentVariable('Path', ($keep -join ';'), 'User') }
  }
  return
}

$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
if (-not $Journal) {
  $Journal = Get-ChildItem (Join-Path (Get-DeviceBackupRoot $facts) 'journals') -Filter *.json -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*.rolledback.json' } | Sort-Object Name | Select-Object -Last 1 -ExpandProperty FullName
  if (-not $Journal) { throw 'No journal found for this device.' }
}
$j = Get-Content -Raw $Journal | ConvertFrom-Json
if ($j.device -ne $facts.DeviceId) { throw "Journal belongs to device $($j.device), connected device is $($facts.DeviceId)." }
Write-Host "Rolling back $Journal ($(@($j.entries).Count) entries)" -ForegroundColor Cyan

$entries = @($j.entries); [array]::Reverse($entries)
foreach ($e in $entries) {
  if ($e.type -eq 'setting') {
    $desc = "$($e.namespace)/$($e.key) -> $(if ($null -eq $e.original) { '<delete>' } else { $e.original })"
    if ($PSCmdlet.ShouldProcess($desc, 'restore')) {
      Set-AndroidSetting $Serial $e.namespace $e.key $e.original
      $now = Get-AndroidSetting $Serial $e.namespace $e.key
      Write-Host ("  {0,-8} {1}" -f $(if ($now -eq $e.original) { 'restored' } else { 'MISMATCH' }), $desc)
    }
  } elseif ($e.type -eq 'command') {
    if (-not $e.revert) { Write-Warning "  command '$($e.id)' has no revert; manual check needed"; continue }
    if ($PSCmdlet.ShouldProcess($e.revert, "revert $($e.id)")) {
      Invoke-AdbShell $Serial $e.revert | Out-Null
      # then restore the exact raw state captured before apply (the revert command is only an approximation)
      foreach ($s in @($e.state)) {
        if (-not $s) { continue }
        Set-AndroidSetting $Serial $s.namespace $s.key $s.original
      }
      Write-Host "  reverted  $($e.id)$(if (@($e.state).Count) { " (+$(@($e.state).Count) state keys restored)" })"
    }
  }
}
if (-not $WhatIfPreference) { Move-Item $Journal ($Journal -replace '\.json$', '.rolledback.json') }
