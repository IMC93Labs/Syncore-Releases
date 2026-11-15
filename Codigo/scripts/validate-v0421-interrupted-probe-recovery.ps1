$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~PartialCleanupFailsAndNextRunRecoversJournal"
if($LASTEXITCODE-ne0){throw 'Falló la recuperación de journal pendiente.'};Write-Output 'PASS v0.4.21 interrupted probe recovery'
