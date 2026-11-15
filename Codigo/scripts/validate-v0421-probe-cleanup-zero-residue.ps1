$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~ProbeUsesIsolatedRoot|FullyQualifiedName~FailedOrCancelledProbe"
if($LASTEXITCODE-ne0){throw 'Falló la limpieza verificable por ID.'};Write-Output 'PASS v0.4.21 probe cleanup zero residue'
