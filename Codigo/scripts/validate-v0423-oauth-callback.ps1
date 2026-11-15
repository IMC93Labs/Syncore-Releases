$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~UxMetadataV0423Tests.OAuthCallbackIsCompactAndRetriesAutomaticClose|FullyQualifiedName~OAuthBrowserFailureCanRetryAndListenerCloses"
if($LASTEXITCODE-ne0){throw 'Falló el callback OAuth robusto.'};Write-Output 'PASS v0.4.23 OAuth callback'
