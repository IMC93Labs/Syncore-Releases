$ErrorActionPreference='Stop'
$codigo=Split-Path -Parent $PSScriptRoot
$testRoot='C:\GameSyncHub_Test\v0.3.12\two-pc'
$report='C:\GameSyncHub_Test\TestReports\v0.3.12-two-pc.txt'
New-Item -ItemType Directory -Force -Path $testRoot,(Split-Path -Parent $report)|Out-Null
$output=& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-restore --filter 'Name~SingleDevicePublishesAndSecondDevicePulls|Name~CommitDagDetectsSiblingConflict|Name~OfflineSession|FullyQualifiedName~RandomizedCloudModelTests' 2>&1
$code=$LASTEXITCODE
@("Game Sync Hub v0.3.12 - dos y tres PC",(Get-Date -Format o),$output)|Set-Content -LiteralPath $report -Encoding utf8
if($code -ne 0){throw "Falló la validación multi-PC; ver $report"}
Write-Output "PASS - dos/tres PC - $report"
