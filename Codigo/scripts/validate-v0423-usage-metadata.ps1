$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~UxMetadataV0423Tests.RemoteCatalogRestoresUsageWithoutDoubleCounting|FullyQualifiedName~RemoteLibraryRecoveryV0418Tests.AdoptionRestoresPreviousProfileUsageMetadata"
if($LASTEXITCODE-ne0){throw 'Falló la recuperación idempotente de tiempo jugado.'};Write-Output 'PASS v0.4.23 usage metadata'
