<#
.SYNOPSIS  Apply an iOS-inspired look (your own logo wallpapers + Stripe MRR widget app) and print the manual steps.
.DESCRIPTION
  Steps, on a Samsung foldable or tablet:
    1. Push screen-sized wallpapers (make them with scripts/tools/make_logo_wallpaper.py --name <Prefix>), media-scan, set lock (sharp) and home (blurred) via Samsung Gallery
       (Set-SamsungWallpaper; the shell can't hand a URI to Samsung's wallpaper activity directly).
       Fold: run UNFOLDED to set the main-screen wallpaper. The cover screen has its own wallpaper target on
       Samsung foldables and the Gallery flow's cover option is unverified, so the cover set is a manual step
       (file already pushed to Pictures).
    2. Install apps/stripe-mrr-widget (build first if the APK is missing; JDK 17 from the user JAVA_HOME).
    3. Print the remaining manual steps (Good Lock / Theme Park / lock widgets / Stripe key).
  Idempotent: files are overwritten in place, install is -r, wallpaper set is a no-op visually if unchanged.
  Device must be unlocked (secure lock screen can't be bypassed).
.EXAMPLE  .\scripts\apply-look.ps1 -Prefix mylogo
.EXAMPLE  .\scripts\apply-look.ps1 -SkipWallpaper
#>
[CmdletBinding()]
param([string]$Serial, [switch]$SkipWallpaper, [switch]$SkipWidget,
      [string]$Prefix = 'wallpaper',   # file names: <Prefix>-fold-main-lock.png, <Prefix>-tablet-home-blur.png, ...
      [string]$WallpaperDir)           # default: personal\assets\wallpapers if present, else assets\wallpapers
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Galaxy.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'lib\UiAutomation.psm1') -Force
$root = Get-RepoRoot
if (-not $WallpaperDir) {
  $WallpaperDir = Join-Path $root 'personal\assets\wallpapers'
  if (-not (Test-Path $WallpaperDir)) { $WallpaperDir = Join-Path $root 'assets\wallpapers' }
}
$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
Write-Host "Applying look to $($facts.Model) ($($facts.Class))" -ForegroundColor Cyan

function Get-MediaId([string]$name) {
  $rows = (Invoke-AdbShell $Serial 'content query --uri content://media/external/images/media --projection _id:_display_name') -split "`n"
  $row = $rows | Where-Object { $_ -match "_display_name=$([regex]::Escape($name))(,|$)" } | Select-Object -Last 1
  if ($row -match '_id=(\d+)') { return $matches[1] }
  return $null
}

function Push-Wallpaper([string]$file) {
  $src = Join-Path $root "assets\wallpapers\$file"
  if (-not (Test-Path $src)) { throw "Missing $src (generate with scripts/tools/make_fit_wallpaper.py)" }
  Invoke-Adb -Serial $Serial push $src "/sdcard/Pictures/$file" | Out-Null
  Invoke-AdbShell $Serial "am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d file:///sdcard/Pictures/$file" | Out-Null
  for ($i = 0; $i -lt 10; $i++) { $id = Get-MediaId $file; if ($id) { return $id }; Start-Sleep -Milliseconds 800 }
  throw "MediaStore id not found for $file"
}

# ---- 1. wallpapers ----
if (-not $SkipWallpaper) {
  $set = switch ($facts.Class) {
    'fold'   { @{ lock = "$Prefix-fold-main-lock.png"; home = "$Prefix-fold-main-home-blur.png"; extra = @("$Prefix-fold-cover-lock.png", "$Prefix-fold-cover-home-blur.png") } }
    'tablet' { @{ lock = "$Prefix-tablet-lock.png"; home = "$Prefix-tablet-home-blur.png"; extra = @() } }
    default  { @{ lock = "$Prefix-fold-cover-lock.png"; home = "$Prefix-fold-cover-home-blur.png"; extra = @() } }
  }
  $locked = Invoke-AdbShell $Serial 'dumpsys window policy | grep -m1 -i "showing="'
  if ($locked -match 'showing=true') { Write-Warning 'Device is locked. Unlock it (and unfold the Fold), then re-run.'; return }
  $lockId = Push-Wallpaper $set.lock
  $homeId = Push-Wallpaper $set.home
  foreach ($x in $set.extra) { $null = Push-Wallpaper $x }
  Write-Host "  lock wallpaper: $($set.lock) -> " -NoNewline; Write-Host (Set-SamsungWallpaper -Serial $Serial -MediaId $lockId -Target 'Lock screen')
  Write-Host "  home wallpaper: $($set.home) -> " -NoNewline; Write-Host (Set-SamsungWallpaper -Serial $Serial -MediaId $homeId -Target 'Home screen')
  $null = Invoke-AdbShell $Serial 'input keyevent KEYCODE_HOME'
}

# ---- 2. Stripe MRR widget ----
if (-not $SkipWidget) {
  $proj = Join-Path $root 'apps\stripe-mrr-widget'
  $apk = Join-Path $proj 'app\build\outputs\apk\debug\app-debug.apk'
  if (-not (Test-Path $apk)) {
    Write-Host '  building stripe-mrr-widget...'
    $userJava = [Environment]::GetEnvironmentVariable('JAVA_HOME', 'User')
    if ($userJava) { $env:JAVA_HOME = $userJava }
    if (-not $env:ANDROID_HOME) { $env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk" }
    Push-Location $proj
    try { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; & .\gradlew.bat assembleDebug -q --console=plain 2>&1 | Out-Null; $ErrorActionPreference = $old } finally { Pop-Location }
  }
  if (Test-Path $apk) {
    $r = Invoke-Adb -Serial $Serial install -r $apk
    Write-Host "  stripe-mrr-widget install: $(($r | Select-Object -Last 1))"
  } else { Write-Warning 'stripe-mrr-widget APK missing and build failed; skipped' }
}

# ---- 3. manual steps ----
$flash = if ($facts.Class -eq 'tablet') { 'Do not disturb (tablet has no flash)' } else { 'Flashlight' }
$steps = @(
  'Good Lock (Galaxy Store) -> install Home Up, LockStar, QuickStar, Theme Park',
  'Home Up -> Gesture settings ON -> Home gesture animation tuning -> Dynamic',
  'Theme Park -> Icon -> Create new -> Shape: rounded square (4th) -> save "iOSicons" -> Apply',
  "Settings -> Lock screen -> Edit Lock screen -> widgets: Weather, Calendar 'upcoming events' list, Stripe MRR 2x2; remove others",
  "Lock screen shortcuts: left = $flash, right = Camera",
  'Open "Stripe MRR" app -> paste restricted key (rk_..., Subscriptions/Coupons/Prices read) -> Save key and refresh',
  'Turn Auto Blocker back on (Settings -> Security and privacy) when finished'
)
if ($facts.Class -eq 'fold') {
  $steps = @("FOLD the phone, then Gallery -> Pictures -> $Prefix-fold-cover-lock.png -> Set as wallpaper (cover lock); $Prefix-fold-cover-home-blur.png for cover home") + $steps
}
Write-Host "`nManual look steps:" -ForegroundColor Cyan
$n = 1; foreach ($st in $steps) { Write-Host ("{0,2}. {1}" -f $n++, $st) }
