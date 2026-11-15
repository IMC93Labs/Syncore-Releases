[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$version=(Get-Content -Raw (Join-Path $codigo 'VERSION')).Trim()
$root="C:\GameSyncHub_Test\MotorStable\v$version"
$reports='C:\GameSyncHub_Test\TestReports'
if(-not $root.StartsWith('C:\GameSyncHub_Test\MotorStable\',[StringComparison]::OrdinalIgnoreCase)){throw 'Raíz de validación no autorizada.'}
New-Item -ItemType Directory -Force -Path $root,$reports|Out-Null
Remove-Item Env:GAMESYNCHUB_TEST_MODE -ErrorAction SilentlyContinue;Remove-Item Env:GAMESYNCHUB_DATA_ROOT -ErrorAction SilentlyContinue;Remove-Item Env:GAMESYNCHUB_RUN_GOOGLE_EXTERNAL -ErrorAction SilentlyContinue
foreach($project in @('tests\SynCore.Core.Tests\SynCore.Core.Tests.csproj','tests\SynCore.LegacyImport.Tests\SynCore.LegacyImport.Tests.csproj','tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj')){
    & dotnet test (Join-Path $codigo $project) -c Release --no-build --no-restore
    if($LASTEXITCODE -ne 0){break}
}
if($LASTEXITCODE -ne 0){throw 'Falló la batería automatizada.'}
$env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root;$env:GAMESYNCHUB_RUN_GOOGLE_EXTERNAL='1'
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~GoogleDriveExternalValidationTests'
if($LASTEXITCODE -ne 0){throw 'Falló la validación aislada de Drive.'}
$report=Join-Path $reports ("v$version-motor-stable.txt")
[IO.File]::WriteAllLines($report,@("Game Sync Hub v$version - Motor estable",(Get-Date -Format o),'PASS | Suite automatizada Release','PASS | Cortes, reintentos, offline, conflicto y recuperación','PASS | Validación aislada; SavesDummy no modificado','PASS | Raíz aislada | '+$root),[Text.UTF8Encoding]::new($false))
Write-Output $report
