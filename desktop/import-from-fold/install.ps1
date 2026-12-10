<#
.SYNOPSIS
  Install (or with -Uninstall, remove) "Import from Fold" for the current user. No admin needed.

.DESCRIPTION
  Publishes FoldImport (.NET 8) to %LOCALAPPDATA%\Programs\CustomGalaxy\FoldImport and adds one classic right-click
  entry, "Import from Fold...", on folder backgrounds, folders and the desktop. It runs FoldImport.exe directly (no
  PowerShell window). Classic verbs show in Explorer under "Show more options" and in WacOS Finder under
  "More actions" (WacOS drops cascade submenus, hence one flat entry plus FoldImport's own chooser).
  Everything lives under one key name (CustomGalaxy.ImportFromFold) and one folder, so -Uninstall removes exactly
  that. Changes are appended to backups\bootstrap-changes.log (git-ignored).
#>
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$verb = 'CustomGalaxy.ImportFromFold'
$app = Join-Path $env:LOCALAPPDATA 'Programs\CustomGalaxy\FoldImport'
$exe = Join-Path $app 'FoldImport.exe'
$proj = Join-Path $PSScriptRoot 'FoldImport\FoldImport.csproj'
$log = Join-Path $PSScriptRoot '..\..\backups\bootstrap-changes.log'
$task = 'CustomGalaxy Fold Photo Backup'   # every 15 min while logged on: new Fold photos/videos -> Pictures\Fold

# shell location -> the token Windows replaces with the folder path
$targets = [ordered]@{
    'Directory\Background\shell' = '%V'   # empty space inside a folder
    'Directory\shell'            = '%1'   # a folder icon
    'DesktopBackground\shell'    = '%V'   # empty space on the desktop
}

function Write-Log([string]$msg) {
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0} import-from-fold {1}" -f (Get-Date -Format s), $msg)
}

if ($Uninstall) {
    foreach ($loc in $targets.Keys) {
        $key = "HKCU:\Software\Classes\$loc\$verb"
        if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Recurse -Force; Write-Log "removed $key" }
    }
    if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName $task -Confirm:$false; Write-Log "removed task $task" }
    Get-Process FoldImport -ErrorAction SilentlyContinue | Stop-Process -Force
    if (Test-Path -LiteralPath $app) { Remove-Item -LiteralPath $app -Recurse -Force; Write-Log "removed $app" }
    'Import from Fold removed.'
    return
}

Get-Process FoldImport -ErrorAction SilentlyContinue | Stop-Process -Force
& dotnet publish $proj -c Release -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Write-Log "published $app"

foreach ($loc in $targets.Keys) {
    $key = "HKCU:\Software\Classes\$loc\$verb"
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Recurse -Force }   # replaces older versions
    New-Item -Path "$key\command" -Force | Out-Null
    Set-ItemProperty -LiteralPath $key -Name 'MUIVerb' -Value 'Import from Fold...'
    Set-ItemProperty -LiteralPath $key -Name 'Icon' -Value "$env:SystemRoot\System32\imageres.dll,-5356"
    # "%V\." keeps a drive root (C:\) from escaping the closing quote
    Set-ItemProperty -LiteralPath "$key\command" -Name '(default)' -Value ('"{0}" --mode menu --target "{1}\."' -f $exe, $targets[$loc])
    Write-Log "added $key"
}
# Photo backup: per-user task, no admin, only while logged on; copies new items only and never deletes
$action = New-ScheduledTaskAction -Execute $exe -Argument '--mode backup'
$triggers = @(
    (New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"),
    (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 15))
)
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 2)
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName $task -Action $action -Trigger $triggers -Settings $settings -Principal $principal -Force `
    -Description 'Copies new photos and videos from the paired Galaxy (Link to Windows) into Pictures\Fold. CustomGalaxy.' | Out-Null
Write-Log "registered task $task"
"Import from Fold installed: $exe"
"Fold photo backup: every 15 min -> $([Environment]::GetFolderPath('MyPictures'))\Fold (log: $env:LOCALAPPDATA\CustomGalaxy\fold-backup.log)"
