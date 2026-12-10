# Shared helpers for OpenContinuity scripts. Windows PowerShell 5.1 compatible.
Set-StrictMode -Version 2

$script:RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

function Get-RepoRoot { $script:RepoRoot }

function Get-AdbPath {
  $c = Get-Command adb -ErrorAction SilentlyContinue
  if ($c) { return $c.Source }
  $sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
  $p = Join-Path $sdk 'platform-tools\adb.exe'
  if (Test-Path $p) { return $p }
  throw 'adb not found. Run scripts\bootstrap.ps1 first.'
}

function Invoke-Adb {
  # Deliberately a simple (non-advanced) function with no declared params: adb flags such as -r, -g, -d, -s
  # must pass through verbatim instead of being parsed as PowerShell parameters. Usage:
  #   Invoke-Adb devices -l          Invoke-Adb -Serial emulator-5554 install -r -g app.apk
  $Rest = @($args)
  $Serial = $null
  if ($Rest.Count -ge 2 -and $Rest[0] -eq '-Serial') { $Serial = $Rest[1]; $Rest = @($Rest | Select-Object -Skip 2) }
  $adb = Get-AdbPath
  $pre = @(); if ($Serial) { $pre = @('-s', $Serial) }
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  try { $out = & $adb @pre @Rest 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old }
  return $out
}

function Invoke-AdbShell {
  param([Parameter(Mandatory)][string]$Serial, [Parameter(Mandatory)][string]$Command)
  $r = Invoke-Adb -Serial $Serial shell $Command
  if ($null -eq $r) { return '' }
  return (($r -join "`n").TrimEnd())
}

function Get-AdbDevices {
  $lines = Invoke-Adb devices -l | Select-Object -Skip 1 | Where-Object { $_ -match '\S' }
  foreach ($l in $lines) {
    $parts = $l -split '\s+'
    $props = @{}
    foreach ($kv in $parts[2..($parts.Count - 1)]) { if ($kv -match '^(\w+):(.*)$') { $props[$matches[1]] = $matches[2] } }
    [pscustomobject]@{ Serial = $parts[0]; State = $parts[1]; Model = $props['model']; Product = $props['product']; Transport = $props['transport_id'] }
  }
}

function Resolve-Serial {
  param([string]$Serial)
  if ($Serial) { return $Serial }
  $ready = @(Get-AdbDevices | Where-Object State -eq 'device')
  # Wireless debugging can list one device twice (ip:port and its mDNS name); keep the ip:port entry
  if ($ready.Count -gt 1) {
    $plain = @($ready | Where-Object { $_.Serial -notmatch '\._adb-tls-connect\._tcp$' })
    if ($plain.Count -ge 1) { $ready = $plain }
  }
  if ($ready.Count -eq 1) { return $ready[0].Serial }
  if ($ready.Count -eq 0) {
    $unauth = @(Get-AdbDevices | Where-Object State -eq 'unauthorized')
    if ($unauth) { throw "Device $($unauth[0].Serial) is unauthorized: accept the RSA prompt on the device." }
    throw 'No ADB device connected.'
  }
  throw "Multiple devices connected ($($ready.Serial -join ', ')). Pass -Serial."
}

function Get-DeviceFacts {
  param([Parameter(Mandatory)][string]$Serial)
  $keys = 'ro.product.manufacturer', 'ro.product.model', 'ro.product.device', 'ro.product.name',
          'ro.build.version.release', 'ro.build.version.sdk', 'ro.build.display.id', 'ro.build.fingerprint',
          'ro.build.version.oneui', 'ro.build.version.sem', 'ro.build.version.security_patch',
          'ro.kernel.qemu', 'ro.boot.qemu', 'ro.build.characteristics', 'ro.csc.sales_code', 'ro.boot.warranty_bit'
  $props = @{}
  foreach ($line in (Invoke-AdbShell $Serial 'getprop') -split "`n") {
    if ($line -match '^\[([^\]]+)\]: \[(.*)\]$' -and $keys -contains $matches[1]) { $props[$matches[1]] = $matches[2] }
  }
  $isEmu = ($props['ro.kernel.qemu'] -eq '1') -or ($props['ro.boot.qemu'] -eq '1') -or ($Serial -like 'emulator-*')
  $isSamsung = ($props['ro.product.manufacturer'] -match 'samsung')
  $oneUi = $null
  if ($props['ro.build.version.oneui']) {
    # e.g. 90000 -> 9.0 ; 80500 -> 8.5
    $n = [int]$props['ro.build.version.oneui']; $oneUi = '{0}.{1}' -f [math]::Floor($n / 10000), [math]::Floor(($n % 10000) / 100)
  }
  $model = $props['ro.product.model']
  $class = if ($isEmu) { 'emulator' } elseif ($model -match '^SM-F9') { 'fold' } elseif ($model -match '^SM-[TX]') { 'tablet' } elseif ($isSamsung) { 'samsung-other' } else { 'other' }
  $wm = Invoke-AdbShell $Serial 'wm size; wm density'
  $hwSerial = (Invoke-AdbShell $Serial 'getprop ro.serialno').Trim()
  if ($isEmu) { $hwSerial = $Serial }  # emulators share a generic ro.serialno
  [pscustomobject]@{
    Class          = $class
    Manufacturer   = $props['ro.product.manufacturer']
    Model          = $model
    Device         = $props['ro.product.device']
    Android        = $props['ro.build.version.release']
    Sdk            = [int]$props['ro.build.version.sdk']
    OneUi          = $oneUi
    Build          = $props['ro.build.display.id']
    Fingerprint    = $props['ro.build.fingerprint']
    SecurityPatch  = $props['ro.build.version.security_patch']
    Csc            = $props['ro.csc.sales_code']
    KnoxWarrantyBit = $props['ro.boot.warranty_bit']   # '0' = Knox intact; we never change this
    IsEmulator     = $isEmu
    IsSamsung      = $isSamsung
    Display        = ($wm -split "`n") -join '; '
    # never store the raw serial in git - a short hash identifies the device across runs.
    # Hash the hardware serial (not the adb transport name) so USB and Wi-Fi connections map to the same device.
    DeviceId       = (Get-StringHash $(if ($hwSerial) { $hwSerial } else { $Serial })).Substring(0, 12)
  }
}

function Get-StringHash([string]$s) {
  $sha = [System.Security.Cryptography.SHA256]::Create()
  ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($s)) | ForEach-Object { $_.ToString('x2') }) -join ''
}

# ---- settings ----
$script:ValidNs = 'system', 'secure', 'global'

function Get-AndroidSetting {
  param([string]$Serial, [string]$Namespace, [string]$Key)
  if ($script:ValidNs -notcontains $Namespace) { throw "bad namespace $Namespace" }
  if ($Key -notmatch '^[A-Za-z0-9_.\-]+$') { throw "bad key $Key" }
  $v = Invoke-AdbShell $Serial "settings get $Namespace $Key"
  if ($v -eq 'null') { return $null }
  return $v
}

function Set-AndroidSetting {
  # $Value is deliberately untyped: a [string] parameter coerces $null to '' and the delete branch never runs.
  param([string]$Serial, [string]$Namespace, [string]$Key, [AllowNull()]$Value)
  if ($script:ValidNs -notcontains $Namespace) { throw "bad namespace $Namespace" }
  if ($Key -notmatch '^[A-Za-z0-9_.\-]+$') { throw "bad key $Key" }
  if ($null -eq $Value) { $out = Invoke-AdbShell $Serial "settings delete $Namespace $Key" }
  elseif ("$Value" -eq '') { throw "refusing to write empty value to $Namespace/$Key (use `$null to delete)" }
  else {
    if ($Value -notmatch '^[A-Za-z0-9_.:/,\-]*$') { throw "refusing unusual value for $Key : '$Value'" }
    $out = Invoke-AdbShell $Serial "settings put $Namespace $Key $Value"
  }
  if ($out -match 'Exception|Error|denied') { throw "settings write failed for $Namespace/$Key : $out" }
}

# ---- profiles ----
function Get-GalaxyProfile {
  param([Parameter(Mandatory)][string]$Name)
  $path = Join-Path $script:RepoRoot "profiles\$Name.json"
  if (-not (Test-Path $path)) { throw "Profile not found: $path" }
  $p = Get-Content -Raw $path | ConvertFrom-Json
  $p | Add-Member -NotePropertyName _path -NotePropertyValue $path -Force
  return $p
}

function Test-ItemApplies {
  # item.appliesTo: any | samsung | emulator | fold | tablet ; item.minSdk optional
  param($Item, $Facts)
  $targets = @('any'); if ($Item.PSObject.Properties['appliesTo']) { $targets = @($Item.appliesTo) }
  if ($Item.PSObject.Properties['minSdk'] -and $Facts.Sdk -lt [int]$Item.minSdk) { return $false }
  foreach ($t in $targets) {
    switch ($t) {
      'any'      { return $true }
      'samsung'  { if ($Facts.IsSamsung) { return $true } }
      'emulator' { if ($Facts.IsEmulator) { return $true } }
      default    { if ($Facts.Class -eq $t) { return $true } }
    }
  }
  return $false
}

function Get-DeviceBackupRoot {
  param($Facts)
  $root = Join-Path $script:RepoRoot "backups\$($Facts.Class)-$($Facts.DeviceId)"
  New-Item -ItemType Directory -Force $root | Out-Null
  return $root
}

Export-ModuleMember -Function *
