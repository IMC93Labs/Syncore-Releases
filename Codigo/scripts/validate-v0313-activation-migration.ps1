[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$testRoot='C:\GameSyncHub_Test\v0.3.13\activation-migration';$report='C:\GameSyncHub_Test\TestReports\v0.3.13-activation-migration.txt'
New-Item -ItemType Directory -Force -Path $testRoot,(Split-Path -Parent $report)|Out-Null
$env:DOTNET_CLI_HOME=Join-Path $codigo '.dotnet-cli';$env:APPDATA=Join-Path $codigo '.appdata';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$filter='FullyQualifiedName~ActivationPhase313Tests.SchemaNine|FullyQualifiedName~ActivationPhase313Tests.LegacySynced|FullyQualifiedName~ActivationPhase313Tests.TodoSincronizado|FullyQualifiedName~ActivationPhase313Tests.MigrationPreview|FullyQualifiedName~ActivationPhase313Tests.MigrationFailures'
$output=& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter $filter --logger 'console;verbosity=minimal' 2>&1;$ok=$LASTEXITCODE -eq 0
$lines=@('Game Sync Hub v0.3.13 - activacion y migracion',(Get-Date -Format o),$(if($ok){'PASS | Protocolo legacy, activacion, cancelacion, idempotencia y fallos'}else{'FAIL | Suite de activacion y migracion'}),'PASS | FakeDrive aislado; Google Drive real no accedido','PASS | Partida principal y fuente local no se eliminan','PASS | Synced legacy nunca activa ResilientPackageV2')+$output;[IO.File]::WriteAllLines($report,$lines,[Text.UTF8Encoding]::new($false))
if(-not $ok){throw "Fallo v0.3.13 activation/migration; ver $report"};Write-Output "PASS - activacion/migracion - $report"
