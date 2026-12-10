<#
.SYNOPSIS
  Add (or with -Uninstall, remove) the "Send to Fold" right-click entry on files for the current user. No admin needed.

.DESCRIPTION
  One classic verb under HKCU\Software\Classes\*\shell\CustomGalaxy.SendToFold:
    MUIVerb "Send to Fold", MultiSelectModel=Player (shown for any number of selected files),
    command "<FoldLink.exe>" --send "%1"
  Explorer runs that command once per selected file; each extra FoldLink process hands its path to the running
  FoldLink over the named pipe CustomGalaxy.FoldLink.Send (current user only), which batches them into one transfer.
  Limit of MultiSelectModel=Player: one short-lived FoldLink process starts per selected file, so selecting hundreds
  of files is slow; use "Send Files to Fold..." in FoldLink's menu for large selections. Folders are skipped.
  In Windows 11 Explorer the entry is under "Show more options"; WacOS Finder lists it under "More actions".
  Needs FoldLink installed with this feature (run desktop\foldlink\install.ps1 first: it publishes and restarts it).
  Changes are appended to backups\bootstrap-changes.log (git-ignored). -Uninstall removes exactly that key.
#>
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$sub = 'Software\Classes\*\shell\CustomGalaxy.SendToFold'   # literal "*": use the .NET registry API, not wildcard-aware cmdlets
$exe = Join-Path $env:LOCALAPPDATA 'Programs\CustomGalaxy\FoldLink\FoldLink.exe'
$log = Join-Path $PSScriptRoot '..\..\backups\bootstrap-changes.log'

function Write-Log([string]$msg) {
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0} send-to-fold {1}" -f (Get-Date -Format s), $msg)
}

$hkcu = [Microsoft.Win32.Registry]::CurrentUser

if ($Uninstall) {
    if ($hkcu.OpenSubKey($sub)) {
        $hkcu.DeleteSubKeyTree($sub)
        Write-Log "removed HKCU\$sub"
        'Send to Fold removed.'
    } else { 'Send to Fold was not installed.' }
    return
}

if (-not (Test-Path -LiteralPath $exe)) { throw "FoldLink is not installed at $exe. Run desktop\foldlink\install.ps1 first." }

if ($hkcu.OpenSubKey($sub)) { $hkcu.DeleteSubKeyTree($sub) }   # replaces older versions
$key = $hkcu.CreateSubKey($sub)
$key.SetValue('MUIVerb', 'Send to Fold')
$key.SetValue('Icon', "$exe,0")
$key.SetValue('MultiSelectModel', 'Player')
$cmd = $key.CreateSubKey('command')
$cmd.SetValue('', ('"{0}" --send "%1"' -f $exe))
$cmd.Close(); $key.Close()
Write-Log "added HKCU\$sub -> $exe --send"
"Send to Fold installed: right-click files -> Show more options -> Send to Fold."
