[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$env:DOTNET_CLI_HOME=Join-Path $codigo '.dotnet-cli';$env:APPDATA=Join-Path $codigo '.appdata';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
& dotnet build (Join-Path $codigo 'SynCore.sln') -c Release -p:NuGetAudit=true
if($LASTEXITCODE -ne 0){throw "dotnet build falló con código $LASTEXITCODE"}
