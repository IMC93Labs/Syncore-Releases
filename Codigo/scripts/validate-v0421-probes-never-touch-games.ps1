$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~ProbeUsesIsolatedRoot|FullyQualifiedName~RemoteReadsForUnknownGame"
if($LASTEXITCODE-ne0){throw 'Una sonda o lectura puede tocar Juegos.'};Write-Output 'PASS v0.4.21 probes never touch Juegos'
