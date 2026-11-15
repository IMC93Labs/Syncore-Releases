$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~RemoteCatalogRebuildV0420Tests.GoogleFakeDriveReproducesIndexlessRealLayoutReadOnly"
if($LASTEXITCODE-ne0){throw 'Falló el clasificador 1+6.'};Write-Output 'PASS v0.4.21 remote probe filter'
