[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$env:DOTNET_CLI_HOME=Join-Path $codigo '.dotnet-cli';$env:APPDATA=Join-Path $codigo '.appdata';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
& dotnet run --project (Join-Path $codigo 'src\SynCore.App\SynCore.App.csproj') -c Release -- --demo
if($LASTEXITCODE -ne 0){throw "GameSync Hub Demo terminó con código $LASTEXITCODE"}
