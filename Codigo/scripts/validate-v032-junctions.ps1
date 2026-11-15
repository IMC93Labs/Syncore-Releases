[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$root=[IO.Path]::GetFullPath((Join-Path $codigo '..'));$external=[IO.Path]::GetFullPath('C:\GameSyncHub_Test');$junctions=[IO.Path]::GetFullPath((Join-Path $external 'Junctions'));$runtime=[IO.Path]::GetFullPath((Join-Path $external 'RuntimeData'));$temp=[IO.Path]::GetFullPath((Join-Path $external 'Temp'));$reports=Join-Path $external 'TestReports';$report=Join-Path $reports 'v0.3.2-junction-validation.txt';$saves=Join-Path $external 'SavesDummy';$exe=Join-Path $root 'Compilados\GameSyncHub_v0.3.2_Fase3.2_win-x64.exe'
if(-not $external.Equals('C:\GameSyncHub_Test',[StringComparison]::OrdinalIgnoreCase)){throw 'Raíz externa no autorizada.'};foreach($path in @($junctions,$runtime,$temp,$reports)){if(-not $path.StartsWith($external+'\',[StringComparison]::OrdinalIgnoreCase)){throw "Ruta fuera de C:\GameSyncHub_Test: $path"}}
function Get-TreeHash([string]$path){if(-not(Test-Path -LiteralPath $path)){return '<missing>'};$lines=@(Get-ChildItem -LiteralPath $path -File -Recurse|Sort-Object FullName|ForEach-Object{"$($_.FullName.Substring($path.Length).TrimStart('\'))|$($_.Length)|$((Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash)"});$bytes=[Text.Encoding]::UTF8.GetBytes(($lines -join "`n"));$sha=[Security.Cryptography.SHA256]::Create();try{return [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')}finally{$sha.Dispose()}}
function Get-ReparsePaths([string]$path){$found=@();if(-not(Test-Path -LiteralPath $path)){return $found};$queue=[Collections.Generic.Queue[string]]::new();$queue.Enqueue($path);while($queue.Count -gt 0){$current=$queue.Dequeue();foreach($item in Get-ChildItem -LiteralPath $current -Force){if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint)-ne 0){$found+=$item.FullName}elseif($item.PSIsContainer){$queue.Enqueue($item.FullName)}}};return $found}
New-Item -ItemType Directory -Path $reports -Force|Out-Null;$before=Get-TreeHash $saves
try{
  foreach($path in @($junctions,$runtime,$temp)){if((Get-ReparsePaths $path).Count -gt 0){throw "Existe un reparse point previo inesperado bajo $path; limpieza bloqueada."};if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path -Recurse -Force};New-Item -ItemType Directory -Path $path -Force|Out-Null}
  New-Item -ItemType Directory -Path (Join-Path $junctions 'Snapshots') -Force|Out-Null
  if(-not(Test-Path -LiteralPath $exe)){throw "No existe el OneFile v0.3.2: $exe"}
  $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$runtime;$env:GAMESYNCHUB_ONEFILE_PATH=$exe
  & dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ExternalNtfsJunctionLifecycleAndRecovery' --logger 'console;verbosity=normal'
  if($LASTEXITCODE -ne 0){throw "La prueba de integración devolvió $LASTEXITCODE."}
  if(-not(Test-Path -LiteralPath $report)){throw 'La prueba no generó el informe externo.'}
  $after=Get-TreeHash $saves;if($before -ne $after){throw 'SavesDummy fue modificado.'}
  $residual=@((Get-ReparsePaths $junctions));if($residual.Count -gt 0){throw "Quedaron junctions inesperados: $($residual -join ', ')"}
  $processes=@(Get-Process -Name 'GameSyncHub*' -ErrorAction SilentlyContinue);if($processes.Count -gt 0){throw "Quedaron procesos GameSyncHub: $($processes.Id -join ', ')"}
  $content=Get-Content -Raw -LiteralPath $report;if($content -match '(?m)^FAIL\s*\|'){throw 'El informe contiene escenarios FAIL.'}
  Add-Content -LiteralPath $report -Value "PASS | Script externo | OneFile, hash SavesDummy, procesos y junctions residuales verificados." -Encoding utf8
  Write-Output "PASS: validación v0.3.2 completada.";Write-Output "Informe: $report"
}
catch{
  $message=$_.Exception.Message;if(-not(Test-Path -LiteralPath $report)){[IO.File]::WriteAllText($report,"FAIL | Validación externa | $message$([Environment]::NewLine)",[Text.UTF8Encoding]::new($false))}else{Add-Content -LiteralPath $report -Value "FAIL | Validación externa | $message" -Encoding utf8};Write-Error $message;exit 1
}
finally{$env:GAMESYNCHUB_JUNCTION_FAIL_AT=$null;$env:GAMESYNCHUB_ONEFILE_PATH=$null}
