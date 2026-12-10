<#
.SYNOPSIS
  Run our local WacOS build instead of the installed one, rebuilding and restarting the shell on every save.

.DESCRIPTION
  Start (default):
    1. Dev-builds the Rust workspace (edition "Unica", so it uses the same settings/identity as the install) into
       desktop\wacos\rust-teste\target-dev-unica\debug. Incremental rebuilds take seconds.
    2. Fills that folder with anything the dev build lacks from the installed bin (the C++ hook loader DLLs, the
       32-bit title-bar DLLs), never overwriting our own files.
    3. Retires the installed WacOS: disables its "WacOS" logon task and stops its processes. Its files stay: our
       build reads icons, sounds and cursors from %LOCALAPPDATA%\Programs\WacOS (comum::util::install_dir).
    4. Runs our build from target-dev-unica\run (cargo can't overwrite a running exe), registers the sign-in task
       "WacOS (CustomGalaxy build)", then watches rust-teste for *.rs / Cargo.toml changes: rebuild, and on success
       restart the shell plus any of our apps whose exe changed. A failed build keeps the running version.
  -Stop: stops our build, re-enables the "WacOS" task and starts the installed WacOS again.
  -NoWatch: build, switch and exit (no watch loop).

  Local-only modifications (ADR-0005): never push the desktop\wacos branch.
#>
param([switch]$Stop, [switch]$NoWatch)
$ErrorActionPreference = 'Stop'
$ws = Join-Path $PSScriptRoot '..\desktop\wacos\rust-teste' | Resolve-Path
$installed = Join-Path $env:LOCALAPPDATA 'Programs\WacOS'
$instBin = Join-Path $installed 'bin'
$tgt = Join-Path $ws 'target-dev-unica'
$out = Join-Path $tgt 'debug'    # cargo writes here (can't overwrite an exe that is running)
$run = Join-Path $tgt 'run'      # our WacOS runs from here; refreshed from $out after each good build
$taskName = 'WacOS'                          # the installed WacOS's logon task (disabled while ours runs)
$ourTask = 'WacOS (CustomGalaxy build)'      # ours: starts $run\WacOSShell.exe at sign-in

function Stop-WacOS([string]$dir, [string[]]$names = @()) {
    # the watchdog (--mesa-vigia) opens Explorer when the shell vanishes: stop it first
    $procs = Get-CimInstance Win32_Process -Filter "Name like 'WacOS%'" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($dir, 'OrdinalIgnoreCase') -and (-not $names -or $names -contains $_.Name) }
    $procs | Where-Object { $_.CommandLine -match '--mesa-vigia' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $procs | Where-Object { $_.CommandLine -notmatch '--mesa-vigia' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 500
}

function Set-OurTask {
    # same settings as the installed task, pointed at our build
    $xml = [xml](Export-ScheduledTask -TaskName $taskName)
    # XPath + InnerText (PS 5.1's XML adapter refuses some assignments: XmlNodeSetShouldBeAString)
    function Set-Node([string]$path, [string]$value) {
        $xp = ($path -split '/' | ForEach-Object { "*[local-name()='$_']" }) -join '/'
        $xml.DocumentElement.SelectSingleNode($xp).InnerText = $value
    }
    Set-Node 'Actions/Exec/Command' (Join-Path $run 'WacOSShell.exe')
    Set-Node 'Actions/Exec/WorkingDirectory' $run
    Set-Node 'RegistrationInfo/Description' 'Starts the CustomGalaxy local WacOS build at sign-in (scripts\wacos-dev.ps1; -Stop switches back).'
    Set-Node 'Settings/Enabled' 'true'
    $uri = $xml.DocumentElement.SelectSingleNode("*[local-name()='RegistrationInfo']/*[local-name()='URI']")
    if ($uri) { $uri.ParentNode.RemoveChild($uri) | Out-Null }
    Register-ScheduledTask -TaskName $ourTask -Xml $xml.OuterXml -Force | Out-Null
}

if ($Stop) {
    Stop-WacOS $tgt
    if (Get-ScheduledTask -TaskName $ourTask -ErrorAction SilentlyContinue) { Disable-ScheduledTask -TaskName $ourTask | Out-Null }
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) { Enable-ScheduledTask -TaskName $taskName | Out-Null }
    Start-Process (Join-Path $instBin 'WacOSShell.exe')
    'Installed WacOS is back (its sign-in task re-enabled, ours disabled).'
    return
}

$env:PATH = "$env:USERPROFILE\.cargo\bin;$env:PATH"
$env:WACOS_EDICAO_UNICA = '1'          # same identity as the install (settings, task names, install_dir fallback)
$env:CARGO_TARGET_DIR = $tgt
# Release semantics in the fast dev build: with debug assertions / overflow / UB checks on, a failed check aborts
# (0xc0000409), and the title-bar DLL (WacOSWindow) runs inside every app, so it took down Settings, Weather,
# Calendar and even unrelated apps (2026-12-03). The installed release build has these off.
$env:CARGO_PROFILE_DEV_DEBUG_ASSERTIONS = 'false'
$env:CARGO_PROFILE_DEV_OVERFLOW_CHECKS = 'false'
Remove-Item Env:WACOS_RES -ErrorAction SilentlyContinue

function Build {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Push-Location $ws
    # wacos-gancho-teste (no_std loader experiment) only links in release; title bars use the installed C++ loader
    # through cmd: cargo writes progress to stderr, which PS 5.1 turns into errors under $ErrorActionPreference=Stop
    try {
        $lines = & cmd /c "cargo build --workspace --exclude wacos-ferramentas --exclude wacos-gancho-teste 2>&1"
        $ok = $LASTEXITCODE -eq 0
        $lines | Where-Object { $_ -match '^error' -or ($_ -match '^\s+-->' -and -not $ok) } | Select-Object -First 40 | ForEach-Object { Write-Host $_ }
    }
    finally { Pop-Location }
    Write-Host ("[{0:HH:mm:ss}] build {1} in {2:N1}s" -f (Get-Date), $(if ($ok) { 'ok' } else { 'FAILED (still running the previous build)' }), $sw.Elapsed.TotalSeconds)
    $ok
}

# what in $out is newer than in $run (our exes and DLLs)
function Get-Pending {
    Get-ChildItem $out -File | Where-Object { $_.Extension -in '.exe', '.dll' } | Where-Object {
        $r = Join-Path $run $_.Name
        -not (Test-Path -LiteralPath $r) -or (Get-Item -LiteralPath $r).LastWriteTimeUtc -ne $_.LastWriteTimeUtc
    }
}

# stop what changed, copy it into $run, restart the shell if needed
function Publish-Run {
    $pending = @(Get-Pending)
    if (-not $pending) { Write-Host 'nothing changed'; return }
    $names = $pending.Name
    Stop-WacOS $run $names
    foreach ($f in $pending) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $run $f.Name) -Force }
    if (-not (Get-Process WacOSShell -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($run, 'OrdinalIgnoreCase') })) {
        Start-Process (Join-Path $run 'WacOSShell.exe') -WorkingDirectory $run
    }
    Write-Host "updated: $($names -join ', ')"
}

# older runs started our shell straight from $out, which locks it for cargo: move those to $run first
if (Get-CimInstance Win32_Process -Filter "Name like 'WacOS%'" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($out, 'OrdinalIgnoreCase') }) {
    Stop-WacOS $out
    Start-Process (Join-Path $instBin 'WacOSShell.exe')   # stand-in while the first build runs
}
if (-not (Build)) { throw 'First build failed; nothing was switched.' }
New-Item -ItemType Directory -Force $run | Out-Null
# what our build lacks (the C++ hook loader DLLs, 32-bit title-bar DLLs, version label) comes from the install
foreach ($f in Get-ChildItem $instBin -File) {
    $dst = Join-Path $run $f.Name
    if (-not (Test-Path -LiteralPath $dst) -and -not (Test-Path -LiteralPath (Join-Path $out $f.Name))) { Copy-Item -LiteralPath $f.FullName -Destination $dst }
}

# retire the installed WacOS (files kept) and anything still running from the old debug location; start ours
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) { Disable-ScheduledTask -TaskName $taskName | Out-Null }
Set-OurTask
Stop-WacOS $installed
Stop-WacOS $out
Publish-Run
if (-not (Get-Process WacOSShell -ErrorAction SilentlyContinue)) { Start-Process (Join-Path $run 'WacOSShell.exe') -WorkingDirectory $run }
Write-Host "Running our WacOS from $run (starts at sign-in: task '$ourTask'; scripts\wacos-dev.ps1 -Stop brings the installed one back)"
if ($NoWatch) { return }

# watch -> rebuild -> swap in what changed
$fsw = New-Object IO.FileSystemWatcher $ws.Path -Property @{ IncludeSubdirectories = $true; NotifyFilter = 'LastWrite, FileName' }
Write-Host 'Watching for changes (Ctrl+C to stop watching; our WacOS keeps running)...'
while ($true) {
    $r = $fsw.WaitForChanged([IO.WatcherChangeTypes]::All, 1000)
    if ($r.TimedOut) { continue }
    if ($r.Name -match '^target' -or $r.Name -notmatch '\.(rs|toml)$') { continue }
    Start-Sleep -Milliseconds 600   # let editors finish writing (and coalesce multi-file saves)
    Write-Host "[$((Get-Date).ToString('HH:mm:ss'))] changed: $($r.Name)"
    if (Build) { Publish-Run }
}
