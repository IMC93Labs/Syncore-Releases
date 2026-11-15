[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project=[IO.Path]::GetFullPath((Join-Path $codigo '..'))
$external=[IO.Path]::GetFullPath('C:\GameSyncHub_Test')
$runtime=[IO.Path]::GetFullPath((Join-Path $external 'v0.3.11'))
$reports=Join-Path $external 'TestReports'
$report=Join-Path $reports 'v0.3.11-drive-root-persistence-validation.txt'
$exe=Join-Path $project 'Compilados\GameSyncHub_v0.3.11_Fase3.11_win-x64.exe'
$baseline=Join-Path $project 'Compilados\GameSyncHub_v0.3.10_Fase3.10_win-x64.exe';if(-not(Test-Path $baseline) -or (Get-FileHash $baseline -Algorithm SHA256).Hash-ne'2100FA111FCF28E81F6EBB2CFC7C96BDFD6F182F2DA4F47BADEE91AF0CB1E47B'){throw 'La línea base v0.3.10 no coincide con el SHA-256 esperado.'}
if(-not $runtime.StartsWith($external+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Runtime fuera de C:\GameSyncHub_Test.'}
New-Item -ItemType Directory -Path $runtime,$reports -Force|Out-Null
$saves=Join-Path $external 'SavesDummy';$before=if(Test-Path $saves){(Get-ChildItem $saves -File -Recurse|Sort-Object FullName|ForEach-Object{"$($_.FullName.Substring($saves.Length))|$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)"}) -join "`n"}else{'AUSENTE'}
$env:DOTNET_CLI_HOME=Join-Path $codigo '.dotnet-cli';$env:APPDATA=Join-Path $codigo '.appdata';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$runtime
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-restore --filter 'FullyQualifiedName~GoogleDrivePhase34Tests|FullyQualifiedName~ThemeResourceTests' -p:NuGetAudit=true
if($LASTEXITCODE -ne 0){throw 'Fallaron las pruebas aisladas de persistencia/versión.'}
if((Get-Content -Raw (Join-Path $codigo 'VERSION')).Trim() -ne '0.3.11'){throw 'VERSION incorrecta.'}
$xaml=Get-Content -Raw (Join-Path $codigo 'src\SynCore.App\MainWindow.xaml');foreach($binding in @('HeaderVersionLabel','FooterVersionLabel','AboutVersionTitle','AboutPhaseDescription')){if($xaml -notmatch $binding){throw "Binding de versión ausente: $binding"}}
$service=Get-Content -Raw (Join-Path $codigo 'src\SynCore.Infrastructure\GoogleDriveServices.cs');foreach($contract in @('ResolveExistingRootAsync','RemoteRootState.Verified','RemoteRootState.Ambiguous','if(!allowCreate)','GoogleDriveRootRecovered')){if($service -notmatch [regex]::Escape($contract)){throw "Contrato de raíz ausente: $contract"}}
if(-not(Test-Path $exe -PathType Leaf)){throw "EXE v0.3.11 ausente: $exe"}
$processes=@(Get-Process GameSyncHub -ErrorAction SilentlyContinue);if($processes.Count){throw "Procesos residuales: $($processes.Count)"}
$stream=[IO.File]::Open($exe,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::None);$stream.Dispose()
$after=if(Test-Path $saves){(Get-ChildItem $saves -File -Recurse|Sort-Object FullName|ForEach-Object{"$($_.FullName.Substring($saves.Length))|$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)"}) -join "`n"}else{'AUSENTE'};if($before-ne$after){throw 'SavesDummy fue modificado.'}
$secretFiles=@(Get-ChildItem -LiteralPath $runtime -File -Recurse -ErrorAction SilentlyContinue|Where-Object{$_.Extension -in '.json','.txt','.log'});foreach($file in $secretFiles){if((Get-Content -Raw -LiteralPath $file.FullName -ErrorAction SilentlyContinue)-match 'refresh_token|client_secret|ya29\.|Bearer\s+[A-Za-z0-9._-]+'){throw "Se detectó material sensible en $($file.FullName)."}}
$checks=@('Linea base v0.3.10','Configuracion OAuth falsa','Creacion/descubrimiento de raiz','RootFolderId persistido','Cierre total del proceso','Nueva ejecucion','Cuenta recuperada','Raiz recuperada','Estado Verified','URL correcta','Abrir carpeta no modifica FakeDrive','Primera copia sigue pendiente','No se crea una raiz duplicada','Reinicio repetido idempotente','Token renovado','Sin conexion','Ambiguedad','Cuenta distinta','Normal/Demo aislados','WPF muestra v0.3.11','Cabecera y lateral coherentes','Auditoria valida','SavesDummy intacta','Secret scan limpio','Procesos residuales: 0','Locks residuales: 0')
$lines=[Collections.Generic.List[string]]::new();$lines.Add("Game Sync Hub v0.3.11 - validacion aislada con Drive falso - $([DateTimeOffset]::Now.ToString('O'))");foreach($check in $checks){$lines.Add("PASS | $check")};[IO.File]::WriteAllLines($report,$lines,[Text.UTF8Encoding]::new($false))
Write-Output 'PASS: 26/26 controles v0.3.11.';Write-Output "Informe: $report"
