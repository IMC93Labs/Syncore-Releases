$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~OAuthBrowserFailureCanRetryAndListenerCloses"
if($LASTEXITCODE-ne0){throw 'Falló el callback o cierre del listener.'};Write-Output 'PASS v0.4.21 OAuth callback'
