[CmdletBinding()]param()
$ErrorActionPreference='Stop';$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ResidualFoldersAreClassifiedAndNeverAdoptedOrDeleted'
if($LASTEXITCODE-ne0){throw 'Falló la clasificación de residuos.'};Write-Output 'PASS v0.4.20 orphan data detection'
