$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~RemoteCatalogRebuildV0420Tests"
if($LASTEXITCODE-ne0){throw 'Falló la recuperación exclusiva de juegos reales.'};Write-Output 'PASS v0.4.21 recover only real games'
