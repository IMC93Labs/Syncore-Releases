$ErrorActionPreference='Stop';$root=Split-Path $PSScriptRoot -Parent
dotnet test "$root/tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj" -c Release --no-restore --filter "FullyQualifiedName~UxMetadataV0423Tests.SettingsAndConsoleUseCompactUnifiedLayout|FullyQualifiedName~WpfStartupPhase35Tests.AppResourcesMainWindowAndEveryMainSectionLoadOnSta"
if($LASTEXITCODE-ne0){throw 'Falló el layout compacto de Ajustes.'};Write-Output 'PASS v0.4.23 settings layout'
