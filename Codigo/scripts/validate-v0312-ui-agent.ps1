$ErrorActionPreference='Stop'
$codigo=Split-Path -Parent $PSScriptRoot
$testRoot='C:\GameSyncHub_Test\v0.3.12\ui-agent'
$report='C:\GameSyncHub_Test\TestReports\v0.3.12-ui-agent.txt'
New-Item -ItemType Directory -Force -Path $testRoot,(Split-Path -Parent $report)|Out-Null
$app=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.App\App.xaml.cs')
$agent=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.Infrastructure\CloudAgentHost.cs')
$instanceCoordinator=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.Infrastructure\ApplicationInstanceCoordinator.cs')
$ui=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.App\MainWindow.xaml')
$checks=[ordered]@{
  'Modo --agent'=($app.Contains('--agent'))
  'Modo --launch-game'=($app.Contains('--launch-game'))
  'IPC CurrentUserOnly'=($agent.Contains('PipeOptions.CurrentUserOnly'))
  'Mutex por usuario'=($instanceCoordinator.Contains('Local\GameSyncHub.Agent') -and $instanceCoordinator.Contains('WindowsIdentity.GetCurrent'))
  'GameId validado'=($agent.Contains('Guid? GameId'))
  'Registro HKCU abstraído'=((Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.Infrastructure\AutoStartServices.cs')).Contains('IAutoStartManager'))
  'Nube automatica visible'=($ui.Contains('Nube autom'))
  'Perfil oculto'=(-not $ui.Contains('DisplayProfileName'))
}
& dotnet build (Join-Path $codigo 'tools\SynCore.FakeGame\SynCore.FakeGame.csproj') -c Release --no-restore|Out-Null
if($LASTEXITCODE -ne 0){throw 'FakeGame no compiló.'}
$lines=@('Game Sync Hub v0.3.12 - UI y agente',(Get-Date -Format o))
foreach($entry in $checks.GetEnumerator()){$lines+=("{0} | {1}" -f ($(if($entry.Value){'PASS'}else{'FAIL'}),$entry.Key))}
$lines|Set-Content -LiteralPath $report -Encoding utf8
if($checks.Values -contains $false){throw "Falló el contrato UI/agente; ver $report"}
Write-Output "PASS - UI/agente - $report"
