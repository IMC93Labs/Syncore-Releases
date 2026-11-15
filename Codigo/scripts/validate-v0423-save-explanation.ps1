$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~RemoteLibraryRecoveryV0418Tests.PreviousProfileJunctionCanBeAdoptedWithoutChangingSaveFiles"
if($LASTEXITCODE-ne0){throw 'Falló la explicación o adopción no destructiva.'};Write-Output 'PASS v0.4.23 save explanation'
