$ErrorActionPreference='Stop'
$codigo=Split-Path -Parent $PSScriptRoot
$testRoot='C:\GameSyncHub_Test\v0.3.12\chaos'
$report='C:\GameSyncHub_Test\TestReports\v0.3.12-chaos.txt'
New-Item -ItemType Directory -Force -Path $testRoot,(Split-Path -Parent $report)|Out-Null
$output=& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-restore --filter 'FullyQualifiedName~RandomizedCloudModelTests|Name~CrashAfterUpload|Name~PackageIsRestorable|Name~JournalChecksum' 2>&1
$code=$LASTEXITCODE
@("Game Sync Hub v0.3.12 - chaos",'500 semillas x 80 eventos; 100 reinicios aleatorios',(Get-Date -Format o),$output)|Set-Content -LiteralPath $report -Encoding utf8
if($code -ne 0){throw "Falló chaos testing; ver $report"}
Write-Output "PASS - chaos - $report"
