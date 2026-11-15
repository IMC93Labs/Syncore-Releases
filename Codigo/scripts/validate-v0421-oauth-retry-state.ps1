$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~OAuthBrowserFailureCanRetry|FullyQualifiedName~OAuthTimeoutIsControlled"
if($LASTEXITCODE-ne0){throw 'Falló el reintento o timeout OAuth.'};Write-Output 'PASS v0.4.21 OAuth retry state'
