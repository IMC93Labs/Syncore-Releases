[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$source=Get-Content -Raw (Join-Path $codigo 'src\SynCore.Infrastructure\ConfigureThisDeviceService.cs')
foreach($invariant in @('RemoteSaveChoice.Cloud','RemoteSaveChoice.Local','RemoteSaveChoice.KeepBoth','LocalPreserved','JunctionVerified','Registered')){
    if(!$source.Contains($invariant)){throw "Falta la invariante $invariant"}
}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~RemoteLibraryRecoveryV0418Tests'
if($LASTEXITCODE-ne0){throw 'Falló Configurar en este equipo.'}
Write-Output 'PASS v0.4.18 configure this device, restore and durable journal'
