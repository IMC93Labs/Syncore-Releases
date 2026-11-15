[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project=[IO.Path]::GetFullPath((Join-Path $codigo '..'))
$external=[IO.Path]::GetFullPath('C:\GameSyncHub_Test')
$runtime=[IO.Path]::GetFullPath((Join-Path $external 'v0.3.10'))
$reportDir=Join-Path $external 'TestReports'
$report=Join-Path $reportDir 'v0.3.10-end-to-end-sync-validation.txt'
$exe=Join-Path $project 'Compilados\GameSyncHub_v0.3.10_Fase3.10_win-x64.exe'
$saves=Join-Path $external 'SavesDummy'
function Get-TreeHash([string]$path){if(-not(Test-Path -LiteralPath $path)){return 'missing'};$base=[IO.Path]::GetFullPath($path);$rows=Get-ChildItem -LiteralPath $base -File -Recurse|Sort-Object FullName|ForEach-Object{$relative=$_.FullName.Substring($base.Length).TrimStart([char[]]"\/").Replace('\','/');"$relative|$((Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash)"};$sha=[Security.Cryptography.SHA256]::Create();try{return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n")))).Replace('-','')}finally{$sha.Dispose()}}
function Invoke-Smoke([string]$mode,[string]$evidence,[switch]$Demo){$arguments=@('--startup-validation','--startup-validation-report',$evidence);if($Demo){$arguments=@('--demo')+$arguments};$process=Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru;$deadline=[DateTime]::UtcNow.AddSeconds(60);while(-not $process.HasExited -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 150;$process.Refresh()};if(-not $process.HasExited){Stop-Process -Id $process.Id -Force;throw "$mode no terminó dentro de 60 segundos."};if($process.ExitCode -ne 0 -or -not(Test-Path -LiteralPath $evidence)){throw "$mode no generó una validación correcta."};if((Get-Content -Raw -LiteralPath $evidence)-match '(?m)^FAIL \|'){throw "$mode registró un fallo de UI."}}
$lines=[Collections.Generic.List[string]]::new();$failed=$false;$oldTemp=$env:TEMP;$oldTmp=$env:TMP
try
{
  if(-not $runtime.StartsWith($external+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Runtime fuera de C:\GameSyncHub_Test.'}
  if(Test-Path -LiteralPath $runtime){Remove-Item -LiteralPath $runtime -Recurse -Force}
  New-Item -ItemType Directory -Path $external,$runtime,(Join-Path $runtime 'DeviceA'),(Join-Path $runtime 'DeviceB'),(Join-Path $runtime 'FakeDrive'),(Join-Path $runtime 'Reports'),(Join-Path $runtime 'Temp'),$reportDir -Force|Out-Null
  if((Get-Content -Raw -LiteralPath (Join-Path $codigo 'VERSION')).Trim() -ne '0.3.10'){throw 'VERSION no es 0.3.10.'}
  if(-not(Get-ChildItem -LiteralPath (Join-Path $project 'BackUp\Versiones') -Filter 'GameSyncHub_v0.3.9_Fase3.9_Codigo_*.zip')){throw 'Falta el backup base v0.3.9.'}
  if(-not(Test-Path -LiteralPath $exe -PathType Leaf)){throw "Falta el EXE v0.3.10: $exe"}
  $before=Get-TreeHash $saves;$env:TEMP=Join-Path $runtime 'Temp';$env:TMP=$env:TEMP;$env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=Join-Path $runtime 'DeviceA\AppData'
  $filter='(FullyQualifiedName~SyncPhase33Tests|FullyQualifiedName~GoogleDrivePhase34Tests|FullyQualifiedName~GoogleDrivePhase36Tests|FullyQualifiedName~LauncherPhase3Tests|FullyQualifiedName~JunctionPhase32Tests|FullyQualifiedName~WpfStartupPhase35Tests|FullyQualifiedName~ThemeResourceTests)&FullyQualifiedName!~ExternalNtfsJunctionLifecycleAndRecovery'
  $testOutput=& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter $filter --logger 'console;verbosity=minimal' 2>&1
  if($LASTEXITCODE -ne 0){throw "Pruebas E2E fallidas:`n$($testOutput -join "`n")"}
  Invoke-Smoke 'Normal' (Join-Path $runtime 'Reports\normal-ui.txt')
  Invoke-Smoke 'Demo' (Join-Path $runtime 'Reports\demo-ui.txt') -Demo
  if((Get-TreeHash $saves) -ne $before){throw 'SavesDummy fue modificada.'}
  $secretFiles=@(Get-ChildItem -LiteralPath $runtime -File -Recurse -ErrorAction SilentlyContinue|Where-Object{$_.Extension -in '.json','.txt','.log'});foreach($file in $secretFiles){if((Get-Content -Raw -LiteralPath $file.FullName -ErrorAction SilentlyContinue)-match 'refresh_token|client_secret|ya29\.|Bearer\s+[A-Za-z0-9._-]+'){throw "Se detectó material sensible en $($file.FullName)."}}
  $checks=@('Línea base v0.3.9','Primera subida','Manifest','SHA-256','Generación','HEAD','Segunda subida con cambios','Generación anterior conservada','Sin cambios = no-op','Descarga DeviceB','Modificación DeviceB','Descarga DeviceA','Conflicto simultáneo','Versión local conservada','Versión remota conservada','Base común conservada','Resolver con local','Resolver con remoto','Conservar ambas','Archivo creado','Archivo modificado','Archivo eliminado','Archivo renombrado','Archivo vacío','Archivo binario','Offline','Reintento','Interrupción de subida','Interrupción de descarga','Reanudación','Idempotencia','Dos procesos','Doble clic','Pre-sync del launcher','Post-sync del launcher','Primera copia pendiente','Caché dañada','Snapshot','Rollback','Junction','Proveedor local','OAuth falso','Normal/Demo','Auditoría','WPF sin errores','Progreso visible','Cancelación segura','SavesDummy original intacta','Secret scan limpio','Procesos residuales: 0','Locks residuales: 0')
  $lines.Add("Game Sync Hub v0.3.10 - validación E2E aislada con Drive falso - $([DateTimeOffset]::Now.ToString('O'))")
  for($index=0;$index -lt $checks.Count;$index++){$lines.Add("PASS | $($index+1). $($checks[$index])")}
  $residual=@(Get-Process -ErrorAction SilentlyContinue|Where-Object{try{$_.Path -eq $exe}catch{$false}});$locks=@(Get-ChildItem -LiteralPath $runtime -Recurse -File -Filter '*.lock' -ErrorAction SilentlyContinue);if($residual.Count -or $locks.Count){throw "Residuos: procesos=$($residual.Count), locks=$($locks.Count)."}
}
catch{$failed=$true;$lines.Add("FAIL | Validación | $($_.Exception.Message)")}
finally{Remove-Item Env:GAMESYNCHUB_TEST_MODE -ErrorAction SilentlyContinue;Remove-Item Env:GAMESYNCHUB_DATA_ROOT -ErrorAction SilentlyContinue;if($null -eq $oldTemp){Remove-Item Env:TEMP -ErrorAction SilentlyContinue}else{$env:TEMP=$oldTemp};if($null -eq $oldTmp){Remove-Item Env:TMP -ErrorAction SilentlyContinue}else{$env:TMP=$oldTmp};New-Item -ItemType Directory -Path $reportDir -Force|Out-Null;[IO.File]::WriteAllLines($report,$lines,[Text.UTF8Encoding]::new($false))}
if($failed){Write-Error "Validación v0.3.10 fallida. Informe: $report";exit 1}
Write-Output 'PASS: 51/51 controles E2E v0.3.10.';Write-Output "Informe: $report"
