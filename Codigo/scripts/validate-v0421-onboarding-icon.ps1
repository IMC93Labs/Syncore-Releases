$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~OnboardingAndConnectedSettingsExposeCorrectState"
if($LASTEXITCODE-ne0){throw 'Falló el recurso del onboarding o el estado conectado.'};Write-Output 'PASS v0.4.21 onboarding icon'
