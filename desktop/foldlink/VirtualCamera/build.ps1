<#
.SYNOPSIS
  Build FoldLinkCamera.dll (the FoldLink virtual camera media source) and its headless self-test.

.DESCRIPTION
  Uses the MSBuild of the newest Visual Studio with the C++ workload (found with vswhere), x64, Windows SDK 10.0.26100.
  Output: bin\x64\<Configuration>\FoldLinkCamera.dll and FoldLinkCameraTest.exe (git-ignored).
  -Test runs the self-test afterwards (no registration, no virtual camera, a private test pipe name).
  Registering the DLL is install-virtual-camera.ps1's job (admin), never this script's.
#>
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$Test
)
$ErrorActionPreference = 'Stop'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw "vswhere not found: $vswhere (install Visual Studio 2022 with Desktop C++)" }
$msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild with the C++ x64 tools not found' }

foreach ($proj in @('FoldLinkCamera.vcxproj', 'test\FoldLinkCameraTest.vcxproj')) {
    & $msbuild (Join-Path $PSScriptRoot $proj) /nologo /v:minimal /m "/p:Configuration=$Configuration" /p:Platform=x64 | Out-Host
    if ($LASTEXITCODE) { throw "build failed: $proj" }
}
$out = Join-Path $PSScriptRoot "bin\x64\$Configuration"
"Built: $(Join-Path $out 'FoldLinkCamera.dll')"

if ($Test) {
    & (Join-Path $out 'FoldLinkCameraTest.exe') (Join-Path $out 'FoldLinkCamera.dll')
    if ($LASTEXITCODE) { throw "self-test failed ($LASTEXITCODE)" }
}
