[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if([Version]((Get-Content -Raw (Join-Path $codigo 'VERSION')).Trim()) -lt [Version]'0.4.18'){throw 'La versión es anterior a v0.4.18.'}
foreach($required in @('src\SynCore.Core\RemoteLibraryRecoveryDomain.cs','src\SynCore.Infrastructure\RemoteLibraryServices.cs')){
    if(!(Test-Path (Join-Path $codigo $required))){throw "Falta $required"}
}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~RemoteLibraryRecoveryV0418Tests'
if($LASTEXITCODE-ne0){throw 'Falló la validación del catálogo remoto.'}
Write-Output 'PASS v0.4.18 remote library catalog, clean profile and canonical GameId'
