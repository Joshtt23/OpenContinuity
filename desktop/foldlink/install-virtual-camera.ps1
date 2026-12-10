<#
.SYNOPSIS
  Install (or with -Uninstall, remove) the FoldLink virtual camera media source, FoldLinkCamera.dll. Needs admin.

.DESCRIPTION
  * Copies FoldLinkCamera.dll (built beforehand, not elevated, by VirtualCamera\build.ps1) to
    C:\Program Files\CustomGalaxy\FoldLinkCamera\ and unblocks it. Program Files matters: Frame Server loads the DLL as
    LocalService, which must be able to read it, and only admins can replace it.
  * Registers it with regsvr32: HKLM\SOFTWARE\Classes\CLSID\{50E90EC3-0E31-4D67-A26F-EACA7E70CE67}\InprocServer32
    (ThreadingModel Both), then checks the key.
  This only registers a COM class. It creates no camera: FoldLink does that per session (MFCreateVirtualCamera) while
  its tray option "Use Fold as Webcam" is on, so the camera exists only while FoldLink runs.
  Changes are appended to backups\bootstrap-changes.log (git-ignored).
  -Uninstall: regsvr32 /u, deletes the folder. Turn off "Use Fold as Webcam" (or quit FoldLink) first so no camera
  app or Frame Server still holds the DLL.
#>
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$clsid = '{50E90EC3-0E31-4D67-A26F-EACA7E70CE67}'
$app = Join-Path $env:ProgramFiles 'CustomGalaxy\FoldLinkCamera'
$dll = Join-Path $app 'FoldLinkCamera.dll'
$src = Join-Path $PSScriptRoot 'VirtualCamera\bin\x64\Release\FoldLinkCamera.dll'
$build = Join-Path $PSScriptRoot 'VirtualCamera\build.ps1'
$log = Join-Path $PSScriptRoot '..\..\backups\bootstrap-changes.log'
$regsvr32 = Join-Path $env:SystemRoot 'System32\regsvr32.exe'
$key = "HKLM:\SOFTWARE\Classes\CLSID\$clsid"

function Write-Log([string]$msg) {
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0} virtual-camera {1}" -f (Get-Date -Format s), $msg)
}

function Invoke-Regsvr32([string[]]$arguments) {
    $p = Start-Process -FilePath $regsvr32 -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    return $p.ExitCode
}

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an elevated PowerShell (Run as administrator): it writes HKLM and C:\Program Files.'
}

if ($Uninstall) {
    if (Test-Path -LiteralPath $dll) {
        $code = Invoke-Regsvr32 @('/u', '/s', "`"$dll`"")
        if ($code) { Write-Warning "regsvr32 /u returned $code" } else { Write-Log "unregistered $clsid ($dll)" }
    }
    if (Test-Path -LiteralPath $key) {
        # the DLL was missing or regsvr32 failed: remove exactly our CLSID key
        Remove-Item -LiteralPath $key -Recurse -Force
        Write-Log "removed $key"
    }
    if (Test-Path -LiteralPath $app) {
        try {
            Remove-Item -LiteralPath $app -Recurse -Force
            Write-Log "removed $app"
        } catch {
            Write-Warning "Could not delete $app (still loaded by a camera app or Frame Server?). Close camera apps and run -Uninstall again, or delete it after a restart."
            Write-Log "could not remove $app ($($_.Exception.Message))"
        }
    }
    $parent = Split-Path $app
    if ((Test-Path -LiteralPath $parent) -and -not (Get-ChildItem -LiteralPath $parent -Force)) { Remove-Item -LiteralPath $parent -Force }
    'FoldLink virtual camera media source removed.'
    return
}

if (-not (Test-Path -LiteralPath $src)) {
    # never build elevated
    throw "FoldLinkCamera.dll not found: run $build (not elevated) first, then run this script again as administrator."
}

New-Item -ItemType Directory -Force $app | Out-Null
if (Test-Path -LiteralPath $dll) {
    try {
        Remove-Item -LiteralPath $dll -Force
    } catch {
        # a loaded DLL cannot be deleted but can be renamed; the old copy goes on the next install/uninstall
        $old = "$dll.{0}.old" -f (Get-Date -Format 'yyyyMMddHHmmss')
        Move-Item -LiteralPath $dll -Destination $old -Force
        Write-Log "renamed in-use $dll -> $old"
    }
}
Get-ChildItem -LiteralPath $app -Filter '*.old' -ErrorAction SilentlyContinue | ForEach-Object {
    try { Remove-Item -LiteralPath $_.FullName -Force } catch { }
}
Copy-Item -LiteralPath $src -Destination $dll -Force
Unblock-File -LiteralPath $dll
Write-Log "copied $dll"

$code = Invoke-Regsvr32 @('/s', "`"$dll`"")
if ($code) { throw "regsvr32 failed ($code)" }
$inproc = Get-ItemProperty -LiteralPath "$key\InprocServer32" -ErrorAction SilentlyContinue
if (-not $inproc -or $inproc.'(default)' -ne $dll -or $inproc.ThreadingModel -ne 'Both') {
    throw "registration check failed: $key\InprocServer32 is not '$dll' (ThreadingModel Both)"
}
Write-Log "registered $clsid -> $dll"
"FoldLink virtual camera media source installed: $dll"
'Next: in FoldLink''s tray menu turn on "Use Fold as Webcam", then pick "Fold Camera (Windows Virtual Camera)" in the Camera app.'
