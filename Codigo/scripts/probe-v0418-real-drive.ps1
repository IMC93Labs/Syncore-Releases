[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$OAuthClientJson)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if(!(Test-Path -LiteralPath $OAuthClientJson -PathType Leaf)){throw 'No existe el JSON OAuth indicado.'}
$env:GAMESYNCHUB_TEST_MODE='1'
$env:GAMESYNCHUB_DATA_ROOT='C:\GameSyncHub_Test\RuntimeData\RemoteLibraryV0418RealProbe'
$env:GSH_GOOGLE_OAUTH_CLIENT_JSON=[IO.Path]::GetFullPath($OAuthClientJson)
$env:GSH_V0418_REAL_PROBE='1'
$env:GSH_V0418_REAL_PROBE_APPROVED='1'
$env:GSH_REAL_DRIVE_PROBE='1'
$env:GSH_REAL_DRIVE_PROBE_APPROVED='1'
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~RemoteLibraryRealDriveProbeV0418Tests'
if($LASTEXITCODE-ne0){throw 'La sonda real aislada no pudo confirmar creación, lectura y limpieza.'}
Write-Output 'PASS sonda real v0.4.18: carpeta y catálogo sintéticos eliminados por ID, cero residuos'
