[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$source=Get-Content -Raw (Join-Path $codigo 'src\SynCore.Infrastructure\ConfigureThisDeviceService.cs')
if(!$source.Contains('LocalSaveInspectionState.ManagedJunction')){throw 'El relink no exige junction gestionado.'}
if(!$source.Contains('canRelink?')){throw 'Falta la acción específica de relink verificado.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ValidManagedJunctionRelinksWithoutMovingFiles|FullyQualifiedName~JunctionFailureLeavesOperationRecoverable|FullyQualifiedName~SameOperationIdDoesNotConfigureTwice'
if($LASTEXITCODE-ne0){throw 'Falló el relink seguro.'}
Write-Output 'PASS v0.4.18 safe relink, junction-last rollback and idempotency'
