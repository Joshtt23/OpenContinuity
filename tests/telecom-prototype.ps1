<#
.SYNOPSIS  Drive apps/telecom-prototype on a device and record how the system dialer presents a managed
           third-party calling account. Evidence -> tests\results\telecom-<class>-<ts>.json + screenshots.
.DESCRIPTION
  Steps: install (-g grants CALL_PHONE) -> register account -> enable it (shell 'telecom' command; on a
  Samsung daily driver prefer enabling by hand in Calling accounts) -> incoming audio (answer, end) ->
  outgoing audio (auto-answers after 2 s, end) -> incoming video (answer, observe VideoProvider binding)
  -> call-log query -> optional -Cleanup (unregister + uninstall).
#>
[CmdletBinding()]
param([string]$Serial, [switch]$Cleanup, [switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $root 'scripts\lib\Galaxy.psm1') -Force
Import-Module (Join-Path $root 'scripts\lib\UiAutomation.psm1') -Force
$Serial = Resolve-Serial $Serial
$facts = Get-DeviceFacts -Serial $Serial
$proj = Join-Path $root 'apps\telecom-prototype'
$apk = Join-Path $proj 'app\build\outputs\apk\debug\app-debug.apk'
$pkg = 'dev.galaxypersonal.telecom'
$comp = "$pkg/.ProtoConnectionService"
$shots = Join-Path $root 'tests\results\screens'; New-Item -ItemType Directory -Force $shots | Out-Null
$res = [ordered]@{ test = 'telecom-prototype'; class = $facts.Class; model = $facts.Model; build = $facts.Build; at = (Get-Date -Format s); observations = [ordered]@{} }

function Send-Cmd($cmd) { Invoke-AdbShell $Serial "am start -n $pkg/.MainActivity --es cmd $cmd" | Out-Null; Start-Sleep -Seconds 2 }
function Get-Log { (Invoke-Adb -Serial $Serial logcat -d -s TelecomProto:V) -join "`n" }
function Get-CallState { $d = Invoke-AdbShell $Serial 'dumpsys telecom'; if ($d -match '(?m)^\s*Call TC@\S+.*?state[:=]\s*(\w+)') { $matches[1] } else { ($d -split "`n" | Select-String -Pattern 'mCallState|state=\w+' | Select-Object -First 3) -join ' | ' } }
function Wait-Log($pattern, [int]$sec = 20) { $end = (Get-Date).AddSeconds($sec); do { if ((Get-Log) -match $pattern) { return $true }; Start-Sleep -Milliseconds 700 } while ((Get-Date) -lt $end); $false }
function Snap($name) { Save-Screenshot -Serial $Serial -Path (Join-Path $shots "telecom-$name-$($facts.Class).png") | Out-Null }

if (-not $SkipBuild) {
  $env:ANDROID_HOME = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
  Push-Location $proj; try { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; & .\gradlew.bat assembleDebug -q --console=plain 2>&1 | Out-Null; $ErrorActionPreference = $old } finally { Pop-Location }
}
$inst = Invoke-Adb -Serial $Serial install -r -g $apk
$res.observations.install = ($inst -join ' ')
Invoke-AdbShell $Serial 'input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard' | Out-Null
# end any leftover calls from earlier runs so Telecom state is clean
Invoke-AdbShell $Serial 'input keyevent KEYCODE_ENDCALL; input keyevent KEYCODE_ENDCALL' | Out-Null; Start-Sleep 2
Invoke-Adb -Serial $Serial logcat -c | Out-Null

# 1. register + enable
Send-Cmd register
$userSn = '0'
$en = Invoke-AdbShell $Serial "telecom set-phone-account-enabled $comp ft-prototype $userSn"
$res.observations.enable = if ($en) { $en } else { 'ok (no output)' }
$acct = (Invoke-AdbShell $Serial 'dumpsys telecom') -split "`n" | Select-String 'ft-prototype' | Select-Object -First 2
$res.observations.accountInDumpsys = ($acct | ForEach-Object { $_.Line.Trim() }) -join ' | '
Send-Cmd noop  # refresh status line in the app
$res.observations.appStatus = ((Get-Log) -split "`n" | Select-String 'status:' | Select-Object -Last 1).Line

# 2. incoming audio
Send-Cmd incoming; $null = Wait-Log 'state -> RINGING'
$res.observations.incomingState = Get-CallState
Snap 'incoming-audio'
Invoke-AdbShell $Serial 'input keyevent KEYCODE_CALL' | Out-Null; Start-Sleep 2   # answer
$res.observations.afterAnswerKey = Get-CallState
Snap 'incoming-audio-answered'
Invoke-AdbShell $Serial 'input keyevent KEYCODE_ENDCALL' | Out-Null; Start-Sleep 2

# 3. outgoing audio
Send-Cmd outgoing
# Telecom binds the ConnectionService lazily; ~5 s was observed on the emulator
$res.observations.outgoingSecondsToActive = [math]::Round((Measure-Command { $null = Wait-Log 'outgoing -> ACTIVE' 30 }).TotalSeconds, 1)
$res.observations.outgoingState = Get-CallState
Snap 'outgoing-audio-active'
Invoke-AdbShell $Serial 'input keyevent KEYCODE_ENDCALL' | Out-Null; Start-Sleep 2

# 4. incoming video
Send-Cmd incoming-video; $null = Wait-Log 'video=true\s*$|onCreateIncomingConnection.*video=true'; Start-Sleep 2
Snap 'incoming-video'
Invoke-AdbShell $Serial 'input keyevent KEYCODE_CALL' | Out-Null; Start-Sleep 3
Snap 'incoming-video-answered'
Invoke-AdbShell $Serial 'input keyevent KEYCODE_ENDCALL' | Out-Null; Start-Sleep 2

$log = Get-Log
$res.observations.logTransitions = @($log -split "`n" | Where-Object { $_ -match 'TelecomProto' } | ForEach-Object { ($_ -replace '^.*TelecomProto\s*:\s*', '').Trim() } | Where-Object { $_ -notmatch '^status:' })
$res.observations.videoProviderUsed = [bool]($log -match 'video: (preview|display) surface true|video: onSetCamera')
$res.observations.callLog = ((Invoke-AdbShell $Serial "content query --uri content://call_log/calls --projection number:type:subscription_component_name:features --sort 'date DESC'") -split "`n" | Select-Object -First 4) -join ' | '

$checks = [ordered]@{
  incomingCreated = $log -match 'onCreateIncomingConnection'
  answered        = $log -match 'onAnswer'
  outgoingCreated = $log -match 'onCreateOutgoingConnection'
  outgoingActive  = $log -match 'outgoing -> ACTIVE'
  disconnected    = $log -match 'onDisconnect'
  inCallLog       = $res.observations.callLog -match [regex]::Escape($pkg)
}
$res.checks = $checks
$res.pass = -not ($checks.Values -contains $false)

if ($Cleanup) { Send-Cmd unregister; Invoke-Adb -Serial $Serial uninstall $pkg | Out-Null; $res.observations.cleanup = 'unregistered + uninstalled' }
$out = Join-Path $root "tests\results\telecom-$($facts.Class)-$(Get-Date -Format yyyyMMdd-HHmmss).json"
$res | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $out
$checks.GetEnumerator() | ForEach-Object { Write-Host ("  {0,-16} {1}" -f $_.Key, $_.Value) }
Write-Host "$(if ($res.pass) { 'PASS' } else { 'PARTIAL' }) telecom-prototype -> $out" -ForegroundColor $(if ($res.pass) { 'Green' } else { 'Yellow' })

