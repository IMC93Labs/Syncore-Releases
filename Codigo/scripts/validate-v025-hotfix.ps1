[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$root=[IO.Path]::GetFullPath((Join-Path $codigo '..'))
$controlled=[IO.Path]::GetFullPath('C:\GameSyncHub_Test')
$runtime=Join-Path $controlled 'RuntimeData';$reports=Join-Path $controlled 'TestReports';$saves=Join-Path $controlled 'SavesDummy'
$report=Join-Path $reports 'v0.2.5-validation.txt';$serviceReport=Join-Path $reports '.v025-services.txt'
$exe=Join-Path $root 'Compilados\GameSyncHub_v0.2.5_Fase2.5_win-x64.exe'
$testProject=Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj'
$auditScript=Join-Path $PSScriptRoot 'verify-audit-trail.ps1'
$started=New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]';$lines=New-Object 'System.Collections.Generic.List[string]';$failed=$false

function Add-Result([string]$text){$script:lines.Add($text);Write-Output $text}
function Get-Inventory([string]$path){
  $items=@(Get-ChildItem -LiteralPath $path -Recurse -Force)
  [pscustomobject]@{
    Files=@($items|Where-Object{-not $_.PSIsContainer}|ForEach-Object{[pscustomobject]@{Path=$_.FullName.Substring($path.Length).TrimStart('\');Length=$_.Length;Hash=(Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash}})
    Directories=@($items|Where-Object{$_.PSIsContainer}|ForEach-Object{$_.FullName.Substring($path.Length).TrimStart('\')}|Sort-Object)
    ReparsePoints=@($items|Where-Object{$_.Attributes-band[IO.FileAttributes]::ReparsePoint}|ForEach-Object{$_.FullName.Substring($path.Length).TrimStart('\')}|Sort-Object)
  }
}
function Assert-InventoryEqual($before,$after){
  $left=@($before.Files|Sort-Object Path|ForEach-Object{"$($_.Path)|$($_.Length)|$($_.Hash)"});$right=@($after.Files|Sort-Object Path|ForEach-Object{"$($_.Path)|$($_.Length)|$($_.Hash)"})
  if((Compare-Object $left $right) -or (Compare-Object $before.Directories $after.Directories) -or (Compare-Object $before.ReparsePoints $after.ReparsePoints)){throw 'SavesDummy cambió durante la validación.'}
  if($after.Files.Path -match '\.zip$' -or $after.Directories -match '(^|\\)(_old|snapshots?)(\\|$)' -or $after.ReparsePoints.Count -ne 0){throw 'SavesDummy contiene ZIP, _old, snapshot o junction no permitido.'}
}
function Invoke-Test([string]$name){
  $output=& dotnet test $testProject -c Release --no-build --no-restore --filter "FullyQualifiedName~$name" 2>&1
  $output|ForEach-Object{Add-Result "  $_"};if($LASTEXITCODE-ne 0){throw "Falló $name"}
}
function Invoke-Smoke([switch]$Demo,[string]$label){
  $arguments=if($Demo){'--demo'}else{''};$process=if($arguments){Start-Process -FilePath $exe -ArgumentList $arguments -PassThru}else{Start-Process -FilePath $exe -PassThru};$started.Add($process)
  $ready=$false;for($i=0;$i-lt 100;$i++){Start-Sleep -Milliseconds 200;$process.Refresh();if($process.HasExited){throw "$label terminó antes de mostrar una ventana (código $($process.ExitCode))."};if($process.MainWindowHandle-ne 0-and $process.Responding){$ready=$true;break}}
  if(-not $ready){throw "$label no mostro una ventana respondiendo en 20 segundos."};Add-Result "${label}: ventana abierta y respondiendo (PID $($process.Id))."
  [void]$process.CloseMainWindow();if(-not $process.WaitForExit(8000)){Stop-Process -Id $process.Id -Force;$process.WaitForExit()};Add-Result "${label}: cierre controlado sin proceso residual."
}

try{
  if(-not(Test-Path -LiteralPath $controlled -PathType Container)){throw "No existe $controlled"};if(-not(Test-Path -LiteralPath $saves -PathType Container)){throw "No existe $saves"};if(-not(Test-Path -LiteralPath $exe -PathType Leaf)){throw "No existe el OneFile: $exe"}
  New-Item -ItemType Directory -Path $reports -Force|Out-Null
  $runtimeFull=[IO.Path]::GetFullPath($runtime);if(-not $runtimeFull.StartsWith($controlled+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'RuntimeData quedó fuera de la raíz autorizada.'};if(Test-Path -LiteralPath $runtimeFull){Remove-Item -LiteralPath $runtimeFull -Recurse -Force};New-Item -ItemType Directory -Path $runtimeFull -Force|Out-Null
  $beforeProcesses=@(Get-Process -Name GameSyncHub -ErrorAction SilentlyContinue|ForEach-Object{$_.Id});$before=Get-Inventory $saves
  $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$runtimeFull;$env:GAMESYNCHUB_EXTERNAL_VALIDATION='1'
  Add-Result "GameSync Hub v0.2.5 - validacion aislada $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
  Add-Result "Raiz autorizada: $controlled";Add-Result "SavesDummy inicial: $($before.Files.Count) archivo(s), hashes SHA-256 calculados."
  Invoke-Test 'ExternalValidationSeedCreatesVersionTwoDuplicateDatabase'
  Invoke-Smoke -label 'OneFile normal (migracion)'
  Invoke-Smoke -Demo -label 'OneFile Demo aislado'
  Invoke-Test 'ExternalValidationVerifiesMigrationSafetyAssociationsAuditAndIsolation'
  if(Test-Path -LiteralPath $serviceReport){Get-Content -LiteralPath $serviceReport -Encoding UTF8|ForEach-Object{Add-Result $_};Remove-Item -LiteralPath $serviceReport -Force}else{throw 'No se generó el resultado de integración de servicios.'}
  Invoke-Smoke -label 'OneFile normal (reinicio y persistencia)'
  Invoke-Smoke -Demo -label 'OneFile Demo (reinicio tras reset)'
  $normalAudit=Join-Path $runtimeFull 'Normal\Audit\audit-trail.jsonl';$demoAudit=Join-Path $runtimeFull 'Demo\Audit\audit-trail.jsonl'
  $normalAuditResult=& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $auditScript -Path $normalAudit 2>&1;if($LASTEXITCODE-ne 0){throw 'Audit trail normal invalido.'};$normalCount=[regex]::Match([string]$normalAuditResult,'\d+').Value;Add-Result "Audit normal: cadena valida, $normalCount entradas."
  $demoAuditResult=& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $auditScript -Path $demoAudit 2>&1;if($LASTEXITCODE-ne 0){throw 'Audit trail Demo invalido.'};$demoCount=[regex]::Match([string]$demoAuditResult,'\d+').Value;Add-Result "Audit Demo: cadena valida, $demoCount entradas."
  $after=Get-Inventory $saves;Assert-InventoryEqual $before $after;Add-Result "SavesDummy final: mismos archivos, tamanos y SHA-256; sin _old, ZIP, snapshot, junction, movimientos ni renombrados."
  $newProcesses=@(Get-Process -Name GameSyncHub -ErrorAction SilentlyContinue|Where-Object{$beforeProcesses-notcontains $_.Id});if($newProcesses){throw "Procesos residuales nuevos: $($newProcesses.Id -join ', ')"};Add-Result 'Procesos residuales iniciados por el script: 0.'
  Add-Result 'RESULTADO: CORRECTO.'
}
catch{$failed=$true;Add-Result "RESULTADO: ERROR - $($_.Exception.Message)";Add-Result $_.ScriptStackTrace}
finally{
  foreach($process in $started){try{$process.Refresh();if(-not $process.HasExited){Stop-Process -Id $process.Id -Force}}catch{}}
  New-Item -ItemType Directory -Path $reports -Force|Out-Null;[IO.File]::WriteAllLines($report,$lines,[Text.UTF8Encoding]::new($false))
  Remove-Item Env:GAMESYNCHUB_TEST_MODE,Env:GAMESYNCHUB_DATA_ROOT,Env:GAMESYNCHUB_EXTERNAL_VALIDATION -ErrorAction SilentlyContinue
}
if($failed){exit 1};exit 0
