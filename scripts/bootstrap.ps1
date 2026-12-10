<#
.SYNOPSIS
  Idempotent, user-scope Android toolchain bootstrap for CustomOperator.

.DESCRIPTION
  Installs (only if missing):
    - Android SDK command-line tools (checksum-verified against Google's repository XML)
    - platform-tools (adb), emulator, platform + build-tools, Google Play system image
    - scrcpy and JADX via winget (user scope)
    - Optional: Android Studio (-IncludeAndroidStudio, may need UAC), Appium (-IncludeAppium)
  Sets user-level ANDROID_HOME / ANDROID_SDK_ROOT and appends SDK dirs to the *user* PATH.
  Every change is appended to backups\bootstrap-changes.log so it can be undone
  (see scripts\rollback.ps1 -Bootstrap).

  No admin rights required for the default path. Nothing is removed.
#>
[CmdletBinding()]
param(
  [string]$SdkRoot = "$env:LOCALAPPDATA\Android\Sdk",
  # Galaxy Z Fold8 Ultra launched on Android 17 / One UI 9 -> API 37.0
  [string]$ApiLevel = 'android-37.0',
  [string]$BuildTools = '37.0.0',
  [string]$ImageTag = 'google_apis_playstore',
  [switch]$IncludeAndroidStudio,
  [switch]$IncludeAppium,
  [switch]$SkipWinget,
  [switch]$AcceptSdkLicenses
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$log = Join-Path $repo 'backups\bootstrap-changes.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
function Write-Change($msg) { "$(Get-Date -Format s)`t$msg" | Add-Content -Encoding utf8 $log; Write-Host "  [change] $msg" -ForegroundColor Yellow }
function Write-Step($msg) { Write-Host "==> $msg" -ForegroundColor Cyan }
# PS 5.1 turns native stderr into terminating errors under 'Stop'; run native tools with Continue.
function Invoke-Native { param([scriptblock]$Block) $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { & $Block 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old } }

# ---------- 1. command-line tools ----------
$cmdlineBin = Join-Path $SdkRoot 'cmdline-tools\latest\bin'
$sdkmanager = Join-Path $cmdlineBin 'sdkmanager.bat'
if (-not (Test-Path $sdkmanager)) {
  Write-Step 'Installing Android SDK command-line tools'
  $xml = (Invoke-WebRequest -UseBasicParsing 'https://dl.google.com/android/repository/repository2-3.xml').Content
  $archives = [regex]::Matches($xml, '<archive>\s*<complete>\s*<size>(\d+)</size>\s*<checksum type="sha1">([0-9a-f]+)</checksum>\s*<url>(commandlinetools-win-(\d+)_latest\.zip)</url>')
  if ($archives.Count -eq 0) { throw 'Could not locate command-line tools in repository XML' }
  $best = $archives | Sort-Object { [int]$_.Groups[4].Value } | Select-Object -Last 1
  $url = "https://dl.google.com/android/repository/$($best.Groups[3].Value)"
  $sha1 = $best.Groups[2].Value
  $tmp = Join-Path $env:TEMP $best.Groups[3].Value
  Invoke-WebRequest -UseBasicParsing $url -OutFile $tmp
  $actual = (Get-FileHash -Algorithm SHA1 $tmp).Hash.ToLower()
  if ($actual -ne $sha1) { Remove-Item $tmp; throw "SHA1 mismatch for $url (expected $sha1, got $actual)" }
  $stage = Join-Path $env:TEMP "cmdline-stage-$PID"
  Expand-Archive $tmp $stage -Force
  New-Item -ItemType Directory -Force (Join-Path $SdkRoot 'cmdline-tools') | Out-Null
  Move-Item (Join-Path $stage 'cmdline-tools') (Join-Path $SdkRoot 'cmdline-tools\latest')
  Remove-Item $tmp, $stage -Recurse -Force
  Write-Change "Installed cmdline-tools build $($best.Groups[4].Value) to $SdkRoot"
} else { Write-Step 'cmdline-tools already present' }

# ---------- 2. environment (user scope) ----------
foreach ($name in 'ANDROID_HOME', 'ANDROID_SDK_ROOT') {
  $cur = [Environment]::GetEnvironmentVariable($name, 'User')
  if ($cur -ne $SdkRoot) {
    Write-Change "User env $name : '$cur' -> '$SdkRoot'"
    [Environment]::SetEnvironmentVariable($name, $SdkRoot, 'User')
  }
  Set-Item "env:$name" $SdkRoot
}
$want = @("$SdkRoot\platform-tools", "$SdkRoot\emulator", $cmdlineBin, "$SdkRoot\build-tools\$BuildTools")
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = @($userPath -split ';' | Where-Object { $_ })
$missing = $want | Where-Object { $parts -notcontains $_ }
if ($missing) {
  Write-Change "User PATH append: $($missing -join ';')"
  [Environment]::SetEnvironmentVariable('Path', (($parts + $missing) -join ';'), 'User')
}
$env:Path = ($want -join ';') + ';' + $env:Path

# ---------- 3. SDK packages ----------
# cmdline-tools >= 23 deprecates sdkmanager in favour of the 'android' CLI, which takes
# slash-separated package paths. The installed check is the directory on disk - the old
# sdkmanager shim was observed exiting 0 while silently skipping semicolon-style packages.
$packages = @('platform-tools', 'emulator', "platforms/$ApiLevel", "build-tools/$BuildTools", "system-images/$ApiLevel/$ImageTag/x86_64")
$androidCli = Join-Path $cmdlineBin 'android.exe'
$todo = $packages | Where-Object { -not (Test-Path (Join-Path $SdkRoot ($_ -replace '/', '\'))) }
if ($todo) {
  if (-not $AcceptSdkLicenses) {
    Write-Warning "SDK packages need license acceptance. Re-run with -AcceptSdkLicenses after reviewing the Android SDK license."
  } else {
    Write-Step "Installing SDK packages: $($todo -join ', ')"
    if (Test-Path $androidCli) {
      Invoke-Native { & $androidCli "--sdk=$SdkRoot" sdk install @todo } | Where-Object { $_ -match '\S' -and $_ -notmatch '^\s*\[|%' }
    } else {
      $yes = ('y' + [Environment]::NewLine) * 30
      Invoke-Native { $yes | & $sdkmanager --licenses } | Out-Null
      Invoke-Native { & $sdkmanager --install @($todo | ForEach-Object { $_ -replace '/', ';' }) } | Out-Null
    }
    $still = $todo | Where-Object { -not (Test-Path (Join-Path $SdkRoot ($_ -replace '/', '\'))) }
    if ($still) { throw "SDK packages not installed: $($still -join ', ')" }
    Write-Change "Installed SDK packages: $($todo -join ', ')"
  }
} else { Write-Step 'SDK packages already installed' }

# ---------- 4. winget tools ----------
if (-not $SkipWinget) {
  $wingetPkgs = @('Genymobile.scrcpy', 'Skylot.jadx')
  if ($IncludeAndroidStudio) { $wingetPkgs += 'Google.AndroidStudio' }
  foreach ($id in $wingetPkgs) {
    $list = winget list --id $id --exact --accept-source-agreements 2>$null | Out-String
    if ($list -match [regex]::Escape($id)) { Write-Step "$id already installed"; continue }
    Write-Step "winget install $id"
    winget install --id $id --exact --silent --accept-package-agreements --accept-source-agreements --scope user
    if ($LASTEXITCODE -ne 0) {
      # some packages (Android Studio) only ship machine-scope installers
      winget install --id $id --exact --silent --accept-package-agreements --accept-source-agreements
    }
    if ($LASTEXITCODE -eq 0) { Write-Change "winget installed $id" } else { Write-Warning "winget install $id failed ($LASTEXITCODE)" }
  }
}

# ---------- 5. optional Appium ----------
if ($IncludeAppium) {
  if (-not (Get-Command appium -ErrorAction SilentlyContinue)) {
    npm install -g appium; Write-Change 'npm -g installed appium'
  }
  appium driver list --installed 2>&1 | Select-String uiautomator2 | Out-Null
  if (-not $?) { appium driver install uiautomator2; Write-Change 'appium driver uiautomator2 installed' }
}

Write-Step 'Verification'
& "$SdkRoot\platform-tools\adb.exe" version | Select-Object -First 1
& "$SdkRoot\emulator\emulator.exe" -version | Select-Object -First 1
& "$SdkRoot\emulator\emulator.exe" -accel-check | Select-Object -Last 2
Write-Host "Done. Open a new terminal to pick up PATH changes." -ForegroundColor Green

