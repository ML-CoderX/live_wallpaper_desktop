$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$env:DOTNET_CLI_HOME = Join-Path $root '.build/cli'
$env:NUGET_PACKAGES = Join-Path $root '.build/packages'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$sdk = Join-Path $root '.tools/dotnet.exe'
if (!(Test-Path $sdk)) { $sdk = (Get-Command dotnet).Source }
function Invoke-Dotnet { & $sdk @args; if ($LASTEXITCODE) { throw "dotnet failed with exit code $LASTEXITCODE" } }

