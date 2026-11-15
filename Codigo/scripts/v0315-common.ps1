$ErrorActionPreference='Stop'
$script:Codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$script:TestRoot=[IO.Path]::GetFullPath('C:\GameSyncHub_Test\v0.3.15')
$script:Reports=[IO.Path]::GetFullPath('C:\GameSyncHub_Test\TestReports')
if(-not $script:TestRoot.StartsWith('C:\GameSyncHub_Test\v0.3.15',[StringComparison]::OrdinalIgnoreCase)){throw 'Raíz v0.3.15 no autorizada.'}
foreach($name in @('FakeGame','Saves','LocalAppData','FakeDrive','Reports','Logs','Shortcuts')){New-Item -ItemType Directory -Force -Path (Join-Path $script:TestRoot $name)|Out-Null};New-Item -ItemType Directory -Force -Path $script:Reports|Out-Null
$source=Join-Path $script:Codigo 'tools\SynCore.FakeGame\bin\Release\net8.0-windows';$script:FakeExe=Join-Path $script:TestRoot 'FakeGame\GameSyncHub.FakeGame.exe'
if(-not(Test-Path -LiteralPath (Join-Path $source 'GameSyncHub.FakeGame.exe'))){throw 'FakeGame Release no está compilado.'}
Copy-Item -Path (Join-Path $source '*') -Destination (Join-Path $script:TestRoot 'FakeGame') -Force
function Join-ProcessArguments([string[]]$values){return (($values|ForEach-Object{'"'+($_-replace '"','\"')+'"'})-join ' ')}
function Invoke-FakeGame([string]$case,[string]$action='none',[int]$seconds=0,[string[]]$extra=@()){$save=Join-Path $script:TestRoot ('Saves\'+$case);New-Item -ItemType Directory -Force -Path $save|Out-Null;$info=[Diagnostics.ProcessStartInfo]::new($script:FakeExe);$info.UseShellExecute=$false;$info.Arguments=Join-ProcessArguments (@('--headless-test','--save-root',$save,'--log-root',(Join-Path $script:TestRoot 'Logs'),'--session-id',$case,'--test-action',$action,'--exit-after-seconds',[string]$seconds)+$extra);$process=[Diagnostics.Process]::Start($info);if(-not $process.WaitForExit(30000)){try{$process.Kill()}catch{};throw "FakeGame timeout: $case"};return $process.ExitCode}
function Invoke-PhaseTests([string]$filter){$output=& dotnet test (Join-Path $script:Codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter $filter 2>&1;if($LASTEXITCODE-ne 0){throw ($output|Out-String)};return @($output)}
function Write-V0315Report([string]$name,[string[]]$lines){$path=Join-Path $script:Reports $name;[IO.File]::WriteAllLines($path,@('Game Sync Hub v0.3.15 - Fase 3.15',(Get-Date -Format o))+$lines,[Text.UTF8Encoding]::new($false));return $path}
