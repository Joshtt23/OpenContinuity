<#
.SYNOPSIS
  Build the WacOS submodule (desktop/wacos, Rust edition) for local study. Installs nothing.

.DESCRIPTION
  Mirrors the cargo steps of upstream rust-teste\build-rust.ps1 -Unica (the edition that ships as build-N),
  but excludes the wacos-ferramentas crate: upstream's .gitignore rule `bin/` also ignores
  rust-teste/ferramentas/src/bin, so those test-tool sources are missing from every clone and
  `cargo build --workspace` fails (seen 2026-12-02 at 622cbba).

  Output: desktop\wacos\rust-teste\dist\WacOS-Local\bin (git-ignored upstream via dist/).
  WacOS is source-available (personal, non-commercial). Do not copy its code into CustomGalaxy.

.PARAMETER Debug
  Debug profile instead of release (faster compile, no LTO).
#>
param([switch]$Debug)
$ErrorActionPreference = 'Stop'
$repo = Join-Path $PSScriptRoot '..\desktop\wacos' | Resolve-Path
$ws   = Join-Path $repo 'rust-teste'
if (-not (Test-Path (Join-Path $ws 'Cargo.toml'))) { throw "WacOS submodule missing: git submodule update --init desktop/wacos" }

$env:PATH = "$env:USERPROFILE\.cargo\bin;$env:PATH"
$env:RUSTFLAGS = "--remap-path-prefix=$($env:USERPROFILE)=C:\Users\user"
$env:WACOS_EDICAO_UNICA = '1'
$tgt = Join-Path $ws 'target-unica'
$env:CARGO_TARGET_DIR = $tgt

# icons + VERSIONINFO, compiled with the newest Windows SDK rc.exe (same as upstream)
$res = Join-Path $ws 'target\res'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'tools\recursos.ps1') -Out $res | Out-Null
$rc = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\rc.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version]($_.Directory.Parent.Name) } | Select-Object -Last 1
if (-not $rc) { throw 'rc.exe not found (install the Windows 10/11 SDK)' }
$inc = Join-Path (Split-Path (Split-Path (Split-Path $rc.FullName))) '..\Include'
$ver = $rc.Directory.Parent.Name
$incs = @("$inc\$ver\um", "$inc\$ver\shared") | Where-Object { Test-Path $_ }
Push-Location $res
try {
    foreach ($f in Get-ChildItem *.rc) {
        $a = @('/nologo') + ($incs | ForEach-Object { "/i`"$_`"" }) + @("/fo$($f.BaseName).res", $f.Name)
        & $rc.FullName @a | Out-Null
        if ($LASTEXITCODE) { throw "rc failed on $($f.Name)" }
    }
} finally { Pop-Location }
$env:WACOS_RES = $res

# @(...) around the if: PS 5.1 unwraps a one-element array into a string, which then splats badly
$prof = @(if (-not $Debug) { '--release' })
$pdll = @(if (-not $Debug) { '--profile'; 'dll' })
Push-Location $ws
try {
    & cargo build @prof --workspace --exclude wacos-ferramentas
    if ($LASTEXITCODE) { throw 'cargo build (x64) failed' }
    & cargo build @pdll -p wacos-janelas -p wacos-dialogo
    if ($LASTEXITCODE) { throw 'cargo build (x64 DLLs) failed' }
    & cargo build @pdll --target i686-pc-windows-msvc -p wacos-janelas -p wacos-dialogo
    if ($LASTEXITCODE) { throw 'cargo build (x86 DLLs) failed; rustup target add i686-pc-windows-msvc' }
} finally { Pop-Location }

$o64  = Join-Path $tgt $(if ($Debug) { 'debug' } else { 'release' })
$odll = Join-Path $tgt $(if ($Debug) { 'debug' } else { 'dll' })
$o32  = Join-Path $tgt "i686-pc-windows-msvc\$(if ($Debug) { 'debug' } else { 'dll' })"
$bin  = Join-Path $ws 'dist\WacOS-Local\bin'
New-Item -ItemType Directory -Force $bin | Out-Null
Get-ChildItem $o64 -Filter 'WacOS*.exe' | Where-Object { $_.Name -ne 'WacOSTroca.exe' } | Copy-Item -Destination $bin -Force
Copy-Item (Join-Path $odll 'WacOSWindow.dll') $bin -Force
Copy-Item (Join-Path $odll 'DialogoMac.dll')  $bin -Force
Copy-Item (Join-Path $o32  'WacOSWindow.dll') (Join-Path $bin 'WacOSWindow32.dll') -Force
Copy-Item (Join-Path $o32  'DialogoMac.dll')  (Join-Path $bin 'DialogoMac32.dll') -Force
$sha = (git -C $repo rev-parse --short HEAD).Trim()
Set-Content -Encoding utf8 (Join-Path $bin 'versao.txt') @("local-$sha", $sha, (Get-Date -Format 'yyyy-MM-dd HH:mm'))
Write-Host "WacOS built at $sha -> $bin ($((Get-ChildItem $bin).Count) files). Nothing was installed."
