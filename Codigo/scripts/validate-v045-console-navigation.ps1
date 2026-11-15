$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsoleNavigationV045Tests'
if($LASTEXITCODE-ne0){throw 'Fallo la maquina de navegacion v0.4.5.'}
Write-Output 'PASS v0.4.5 console navigation state machine'
