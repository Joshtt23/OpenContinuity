<#
.SYNOPSIS
  Store a secret for CustomGalaxy's PC features, encrypted for the current Windows user (DPAPI).

.DESCRIPTION
  Writes %LOCALAPPDATA%\CustomGalaxy\secrets\<Name>.bin (DPAPI CurrentUser, UTF-8 inside). FoldLink and the local
  WacOS build read secrets from there. Nothing is printed or logged.
    scripts\set-secret.ps1 google-calendar-ics        # prompts; paste the value (input hidden)
    scripts\set-secret.ps1 stripe-key -FromEnv STRIPE_RESTRICTED_KEY   # import from the repo's .env
  Known names: stripe-key (rk_ restricted key), google-calendar-ics (one or more secret iCal URLs, separated by
  spaces or new lines), spotify-client-id,
  apollo-web (FoldLink's Fold Display toggle ends the Apollo stream with it): the Apollo web UI login as one line of
  JSON, {"user":"<web UI username>","password":"<web UI password>"}.
#>
param([Parameter(Mandatory)][string]$Name, [string]$FromEnv)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
if ($Name -notmatch '^[a-z0-9-]+$') { throw 'Name: lowercase letters, digits and dashes only.' }

if ($FromEnv) {
    $envFile = Join-Path $PSScriptRoot '..\.env'
    $line = Get-Content -LiteralPath $envFile | Where-Object { $_ -match "^\s*$FromEnv\s*=" } | Select-Object -First 1
    if (-not $line) { throw "$FromEnv not found in .env" }
    $value = ($line -replace "^\s*$FromEnv\s*=\s*", '').Trim().Trim('"').Trim("'")
} else {
    $sec = Read-Host -AsSecureString "Paste the value for '$Name' (hidden), then Enter"
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try { $value = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b).Trim() } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}
if (-not $value) { throw 'Empty value; nothing stored.' }
if ($Name -eq 'stripe-key' -and $value -notmatch '^rk_') { throw 'Only a restricted key (rk_...) is accepted.' }
if ($Name -eq 'apollo-web') {
    $ok = $false
    # same rule as FoldLink's ApolloLogin.Parse: one JSON object, "user" (or "username") and "password" non-empty strings
    try {
        $j = $value | ConvertFrom-Json
        $u = if ($j.PSObject.Properties['user']) { $j.user } else { $j.username }
        $ok = ($j -is [pscustomobject]) -and ($u -is [string]) -and $u -ne '' -and ($j.password -is [string]) -and $j.password -ne ''
    } catch { }
    if (-not $ok) { throw 'apollo-web: paste {"user":"<web UI username>","password":"<web UI password>"} (one line of JSON).' }
}

$dir = Join-Path $env:LOCALAPPDATA 'CustomGalaxy\secrets'
New-Item -ItemType Directory -Force $dir | Out-Null
$enc = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($value), $null, 'CurrentUser')
[IO.File]::WriteAllBytes((Join-Path $dir "$Name.bin"), $enc)
"Stored '$Name' (encrypted for $env:USERNAME)."
