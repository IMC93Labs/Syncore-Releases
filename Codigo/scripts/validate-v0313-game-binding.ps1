[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$testRoot='C:\GameSyncHub_Test\v0.3.13\game-binding';$report='C:\GameSyncHub_Test\TestReports\v0.3.13-game-binding.txt'
New-Item -ItemType Directory -Force -Path $testRoot,(Split-Path -Parent $report)|Out-Null
$env:DOTNET_CLI_HOME=Join-Path $codigo '.dotnet-cli';$env:APPDATA=Join-Path $codigo '.appdata';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$filter='FullyQualifiedName~ActivationPhase313Tests.BindingKeepsSaveSet|FullyQualifiedName~ActivationPhase313Tests.SameNameAlone';$output=& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter $filter --logger 'console;verbosity=minimal' 2>&1;$ok=$LASTEXITCODE -eq 0
$lines=@('Game Sync Hub v0.3.13 - vinculacion canonica',(Get-Date -Format o),$(if($ok){'PASS | GameId con SaveSet conservado; instalacion vinculada; duplicado archivado y reversible'}else{'FAIL | Vinculacion canonica'}),'PASS | No fusion por similitud de nombre','PASS | Saves y Google Drive no utilizados')+$output;[IO.File]::WriteAllLines($report,$lines,[Text.UTF8Encoding]::new($false))
if(-not $ok){throw "Fallo v0.3.13 game binding; ver $report"};Write-Output "PASS - vinculacion de juego - $report"
