# UI Automator helpers for settings that have no settings-provider key (Good Lock, Samsung app prefs).
# Pattern: Open-Screen -> Get-UiTree -> Find-UiNode (by text / resource-id / content-desc) -> Invoke-UiTap.
# Prefer resource-id or text matching; coordinates are only a last resort (they differ cover vs main screen).
Set-StrictMode -Version 2
Import-Module (Join-Path $PSScriptRoot 'Galaxy.psm1')

function Get-UiTree {
  param([Parameter(Mandatory)][string]$Serial)
  # uiautomator refuses to dump while the screen is animating ("could not get idle state"); retry.
  $remote = '/sdcard/window_dump.xml'
  for ($try = 1; $try -le 5; $try++) {
    $null = Invoke-AdbShell $Serial "rm -f $remote; uiautomator dump --compressed $remote"
    $xml = Invoke-AdbShell $Serial "cat $remote 2>/dev/null; rm -f $remote"
    $start = $xml.IndexOf('<?xml')
    if ($start -ge 0) { return [xml]$xml.Substring($start) }
    Start-Sleep -Milliseconds (400 * $try)
  }
  throw "uiautomator dump failed after retries"
}

function Find-UiNode {
  param(
    [Parameter(Mandatory)][xml]$Tree,
    [string]$Text, [string]$TextLike, [string]$ResourceId, [string]$Desc, [string]$Class,
    [switch]$All
  )
  $nodes = $Tree.SelectNodes('//node')
  $hits = foreach ($n in $nodes) {
    if ($Text -and $n.text -ne $Text) { continue }
    if ($TextLike -and $n.text -notlike $TextLike) { continue }
    if ($ResourceId -and $n.'resource-id' -ne $ResourceId) { continue }
    if ($Desc -and $n.'content-desc' -ne $Desc) { continue }
    if ($Class -and $n.class -ne $Class) { continue }
    if ($n.bounds -match '\[(\d+),(\d+)\]\[(\d+),(\d+)\]') {
      [pscustomobject]@{
        Text = $n.text; ResourceId = $n.'resource-id'; Desc = $n.'content-desc'; Class = $n.class
        Checked = $n.checked; Enabled = $n.enabled; Clickable = $n.clickable
        X = [int](([int]$matches[1] + [int]$matches[3]) / 2); Y = [int](([int]$matches[2] + [int]$matches[4]) / 2)
        Bounds = $n.bounds
      }
    }
  }
  if ($All) { return $hits } else { return $hits | Select-Object -First 1 }
}

function Invoke-UiTap {
  param([Parameter(Mandatory)][string]$Serial, [Parameter(Mandatory)]$Node)
  $null = Invoke-AdbShell $Serial "input tap $($Node.X) $($Node.Y)"
  Start-Sleep -Milliseconds 600
}

function Wait-UiNode {
  # Polls the UI tree until a node matching -Text/-ResourceId appears (or timeout).
  param([Parameter(Mandatory)][string]$Serial, [string]$Text, [string]$ResourceId, [int]$TimeoutSec = 10)
  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  do {
    $t = Get-UiTree -Serial $Serial
    $n = Find-UiNode -Tree $t -Text $Text -ResourceId $ResourceId
    if ($n) { return $n }
    Start-Sleep -Milliseconds 700
  } while ((Get-Date) -lt $deadline)
  throw "UI node not found: text='$Text' id='$ResourceId'"
}

function Invoke-UiScrollFind {
  # Scroll down until the text appears (settings lists are long).
  param([Parameter(Mandatory)][string]$Serial, [string]$Text, [string]$TextLike, [int]$MaxSwipes = 8)
  $size = Invoke-AdbShell $Serial 'wm size'
  if ($size -match '(\d+)x(\d+)\s*$') { $w = [int]$matches[1]; $h = [int]$matches[2] } else { $w = 1080; $h = 2000 }
  for ($i = 0; $i -le $MaxSwipes; $i++) {
    $n = Find-UiNode -Tree (Get-UiTree -Serial $Serial) -Text $Text -TextLike $TextLike
    if ($n) { return $n }
    $null = Invoke-AdbShell $Serial ("input swipe {0} {1} {0} {2} 300" -f [int]($w / 2), [int]($h * 0.75), [int]($h * 0.3))
    Start-Sleep -Milliseconds 500
  }
  throw "Not found after scrolling: $Text$TextLike"
}

function Save-Screenshot {
  param([Parameter(Mandatory)][string]$Serial, [Parameter(Mandatory)][string]$Path)
  # Foldables have two physical displays; capture the one in the active viewport (cover when folded,
  # main when unfolded). screencap without -d prints a warning to stdout ahead of the PNG.
  $adb = Get-AdbPath
  $argv = @('-s', $Serial, 'exec-out', 'screencap', '-p')
  $disp = Invoke-AdbShell $Serial 'dumpsys display | grep -m1 "isActive=true"'
  if ($disp -match "uniqueId='local:(\d+)'") { $argv += @('-d', $matches[1]) }
  $p = Start-Process -FilePath $adb -ArgumentList $argv -RedirectStandardOutput $Path -NoNewWindow -Wait -PassThru
  if ($p.ExitCode -ne 0) { throw 'screencap failed' }
  # strip anything before the PNG signature (89 50 4E 47)
  $bytes = [IO.File]::ReadAllBytes($Path)
  for ($i = 0; $i -lt [math]::Min($bytes.Length - 4, 4096); $i++) {
    if ($bytes[$i] -eq 0x89 -and $bytes[$i + 1] -eq 0x50 -and $bytes[$i + 2] -eq 0x4E -and $bytes[$i + 3] -eq 0x47) {
      if ($i -gt 0) { [IO.File]::WriteAllBytes($Path, $bytes[$i..($bytes.Length - 1)]) }
      return Get-Item $Path
    }
  }
  throw "screencap output is not a PNG: $Path"
}

function Set-SamsungWallpaper {
  <#
    Sets an image already in MediaStore as wallpaper via Samsung Gallery (the shell cannot hand a URI to
    Samsung's SetAsWallPaperActivity directly). Target: 'Lock screen' | 'Home screen' | 'Lock and Home screens'.
    Verified on Tab S9 FE One UI 8.5.
  #>
  param([Parameter(Mandatory)][string]$Serial, [Parameter(Mandatory)][string]$MediaId,
        [ValidateSet('Lock screen', 'Home screen', 'Lock and Home screens')][string]$Target = 'Lock and Home screens')
  $null = Invoke-AdbShell $Serial "input keyevent KEYCODE_WAKEUP; am start -W -a android.intent.action.VIEW -t image/png -d content://media/external/images/media/$MediaId -p com.sec.android.gallery3d"
  Start-Sleep -Seconds 3
  $more = Find-UiNode -Tree (Get-UiTree -Serial $Serial) -Desc 'More options'
  if (-not $more) {  # controls hidden: tap the photo once
    $size = Invoke-AdbShell $Serial 'wm size'
    if ($size -match '(\d+)x(\d+)\s*$') { $null = Invoke-AdbShell $Serial ("input tap {0} {1}" -f [int]($matches[2] / 2), [int]($matches[1] / 2)) }
    Start-Sleep -Milliseconds 1200
    $more = Find-UiNode -Tree (Get-UiTree -Serial $Serial) -Desc 'More options'
  }
  if (-not $more) { throw 'Gallery controls not found' }
  Invoke-UiTap -Serial $Serial -Node $more
  Invoke-UiTap -Serial $Serial -Node (Wait-UiNode -Serial $Serial -Text 'Set as wallpaper' -TimeoutSec 6)
  Start-Sleep -Seconds 1
  Invoke-UiTap -Serial $Serial -Node (Wait-UiNode -Serial $Serial -Text $Target -TimeoutSec 6)
  Start-Sleep -Seconds 3
  foreach ($i in 1..4) {
    $t = Get-UiTree -Serial $Serial
    $prompt = Find-UiNode -Tree $t -Text 'Turn off'      # LockStar battery-optimisation prompt
    if ($prompt) { Invoke-UiTap -Serial $Serial -Node $prompt; Start-Sleep 2; continue }
    $done = Find-UiNode -Tree $t -Text 'Done'
    if (-not $done) { $done = Find-UiNode -Tree $t -TextLike 'Set on*' }
    if (-not $done) { $done = Find-UiNode -Tree $t -Text 'Set as wallpaper' }
    if ($done) { Invoke-UiTap -Serial $Serial -Node $done; Start-Sleep 3; return $true }
    Start-Sleep 1
  }
  throw "Could not confirm wallpaper for $Target"
}

Export-ModuleMember -Function *

