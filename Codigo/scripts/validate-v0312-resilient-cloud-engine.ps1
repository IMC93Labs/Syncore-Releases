$ErrorActionPreference='Stop'
$codigo=Split-Path -Parent $PSScriptRoot
$testRoot='C:\GameSyncHub_Test\v0.3.12\resilient-engine'
$report='C:\GameSyncHub_Test\TestReports\v0.3.12-resilient-cloud-engine.txt'
New-Item -ItemType Directory -Force -Path $testRoot,(Split-Path -Parent $report)|Out-Null
$env:GAMESYNCHUB_TEST_MODE='1'
$env:GAMESYNCHUB_DATA_ROOT=$testRoot
try {
  $output=& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-restore --filter 'FullyQualifiedName~CloudEnginePhase312Tests' 2>&1
  $code=$LASTEXITCODE
  @("Game Sync Hub v0.3.12 - motor resiliente",(Get-Date -Format o),$output)|Set-Content -LiteralPath $report -Encoding utf8
  if($code -ne 0){throw "Falló la validación del motor; ver $report"}
  Write-Output "PASS - motor resiliente - $report"
} finally { Remove-Item Env:GAMESYNCHUB_TEST_MODE -ErrorAction SilentlyContinue;Remove-Item Env:GAMESYNCHUB_DATA_ROOT -ErrorAction SilentlyContinue }
