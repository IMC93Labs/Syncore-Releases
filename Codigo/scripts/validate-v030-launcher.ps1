[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'));$external='C:\GameSyncHub_Test';$launcherRoot=Join-Path $external 'Launcher';$runtimeRoot=Join-Path $external 'RuntimeData';$reports=Join-Path $external 'TestReports';$report=Join-Path $reports 'v0.3.0-launcher-validation.txt';$saves=Join-Path $external 'SavesDummy';$exe=Join-Path $root 'Compilados\GameSyncHub_v0.3.0_Fase3A_win-x64.exe';$started=@()
if(-not $external.Equals('C:\GameSyncHub_Test',[StringComparison]::OrdinalIgnoreCase)){throw 'Raíz externa no autorizada.'};if(-not(Test-Path -LiteralPath $exe)){throw "No existe el OneFile v0.3.0: $exe"}
function Get-Inventory([string]$path){if(-not(Test-Path -LiteralPath $path)){return @()};return @(Get-ChildItem -LiteralPath $path -File -Recurse|Sort-Object FullName|ForEach-Object{"$($_.FullName.Substring($path.Length))|$($_.Length)|$((Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash)"})}
function Add-Result([string]$value){[IO.File]::AppendAllText($report,$value+[Environment]::NewLine,[Text.UTF8Encoding]::new($false))}
function Start-Smoke([switch]$Demo){$arguments=if($Demo){'--demo'}else{''};$process=if($Demo){Start-Process -FilePath $exe -ArgumentList $arguments -PassThru}else{Start-Process -FilePath $exe -PassThru};$script:started+=,$process;Start-Sleep -Seconds 3;$process.Refresh();if($process.HasExited){throw "OneFile terminó durante smoke $arguments con código $($process.ExitCode)."};[void]$process.CloseMainWindow();if(-not $process.WaitForExit(5000)){Stop-Process -Id $process.Id -Force;$process.WaitForExit()};Add-Result "OneFile $($(if($Demo){'Demo'}else{'Normal'})): OK"}

New-Item -ItemType Directory -Path $external,$reports -Force|Out-Null;$before=Get-Inventory $saves
if(Test-Path -LiteralPath $launcherRoot){Remove-Item -LiteralPath $launcherRoot -Recurse -Force};if(Test-Path -LiteralPath $runtimeRoot){Remove-Item -LiteralPath $runtimeRoot -Recurse -Force};New-Item -ItemType Directory -Path $launcherRoot,$runtimeRoot -Force|Out-Null
$project=Join-Path $launcherRoot 'GameSyncHubProbe.csproj';$source=Join-Path $launcherRoot 'Program.cs';$publish=Join-Path $launcherRoot 'publish';$probe=Join-Path $publish 'GameSyncHubProbe.exe';$shortcut=Join-Path $launcherRoot 'GameSyncHubProbe.lnk'
$projectText=@'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net8.0-windows</TargetFramework><RuntimeIdentifier>win-x64</RuntimeIdentifier><PublishSingleFile>true</PublishSingleFile><SelfContained>false</SelfContained><DebugType>none</DebugType><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>
'@
$sourceText=@'
using System.Diagnostics;
var seconds=2;for(var index=0;index<args.Length-1;index++)if(args[index]=="--seconds"&&int.TryParse(args[index+1],out var parsed))seconds=Math.Clamp(parsed,1,8);
if(args.Contains("--handoff")){Process.Start(new ProcessStartInfo{FileName=Environment.ProcessPath!,Arguments="--seconds 2 --child",WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=false})?.Dispose();return;}
await Task.Delay(TimeSpan.FromSeconds(seconds));
'@
[IO.File]::WriteAllText($project,$projectText,[Text.UTF8Encoding]::new($false));[IO.File]::WriteAllText($source,$sourceText,[Text.UTF8Encoding]::new($false))
& dotnet publish $project -c Release -o $publish -p:NuGetAudit=true;if($LASTEXITCODE -ne 0){throw "No se pudo generar el auxiliar: $LASTEXITCODE"};if(-not(Test-Path -LiteralPath $probe)){throw 'No se generó GameSyncHubProbe.exe.'}
$shell=New-Object -ComObject WScript.Shell;$link=$shell.CreateShortcut($shortcut);$link.TargetPath=$probe;$link.Arguments='--seconds 2';$link.WorkingDirectory=$publish;$link.Save();[Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)|Out-Null;[Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)|Out-Null
[IO.File]::WriteAllText($report,"Game Sync Hub v0.3.0 - validación launcher aislada $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')$([Environment]::NewLine)",[Text.UTF8Encoding]::new($false))
try{
  $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$runtimeRoot;$env:GAMESYNCHUB_EXTERNAL_V030='1';$env:GAMESYNCHUB_PROBE_EXE=$probe;$env:GAMESYNCHUB_PROBE_LNK=$shortcut
  & dotnet test (Join-Path $root 'Codigo\tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~LauncherExternalValidationTests';if($LASTEXITCODE -ne 0){throw "Validación funcional falló: $LASTEXITCODE"};Add-Result 'EXE/LNK, Running, duración, horas, persistencia, doble lanzamiento, handoff y recuperación: OK'
  Start-Smoke;Start-Smoke -Demo
  if(-not(Test-Path -LiteralPath (Join-Path $runtimeRoot 'Normal\Data\gamesynchub.db')) -or -not(Test-Path -LiteralPath (Join-Path $runtimeRoot 'Demo\Data\gamesynchub.db'))){throw 'No se verificó la persistencia separada Normal/Demo.'};Add-Result 'Normal/Demo aislados: OK'
  $after=Get-Inventory $saves;if(Compare-Object $before $after){throw 'SavesDummy cambió durante la validación.'};Add-Result 'SavesDummy intacta: OK'
  Start-Sleep -Seconds 1;$probeResidual=@(Get-Process -Name 'GameSyncHubProbe' -ErrorAction SilentlyContinue);if($probeResidual.Count){throw "Procesos auxiliares residuales: $($probeResidual.Id -join ', ')"};$hubResidual=@($started|Where-Object{try{$_.Refresh();-not $_.HasExited}catch{$false}});if($hubResidual.Count){throw "Procesos Game Sync Hub residuales: $($hubResidual.Id -join ', ')"};Add-Result 'Procesos auxiliares residuales: 0';Add-Result 'Procesos Game Sync Hub iniciados por el script: 0';Add-Result 'RESULTADO: OK'
}
catch{Add-Result "RESULTADO: ERROR - $($_.Exception.Message)";throw}
finally{foreach($process in $started){try{$process.Refresh();if(-not $process.HasExited){Stop-Process -Id $process.Id -Force}}catch{}};Remove-Item Env:GAMESYNCHUB_EXTERNAL_V030,Env:GAMESYNCHUB_PROBE_EXE,Env:GAMESYNCHUB_PROBE_LNK -ErrorAction SilentlyContinue}
Write-Output "Informe: $report"
