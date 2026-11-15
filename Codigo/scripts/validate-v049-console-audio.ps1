[CmdletBinding()]
param([string]$PublishedExe)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim()-ne'0.4.9'){throw 'VERSION no es v0.4.9.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsoleAudioV049Tests'
if($LASTEXITCODE-ne0){throw 'Fallo la validacion automatizada de audio v0.4.9.'}
$audio=Join-Path $codigo 'Assets\Console\Audio';$expected=@('navigation.wav','accept.wav','back.wav','error.wav','notification.wav','ambient-loop.wav')
foreach($name in $expected){$path=Join-Path $audio $name;$reader=[IO.BinaryReader]::new([IO.File]::OpenRead($path));try{if([Text.Encoding]::ASCII.GetString($reader.ReadBytes(4))-ne'RIFF'){throw "RIFF invalido: $name"};$reader.BaseStream.Position=20;if($reader.ReadInt16()-ne1){throw "No PCM: $name"};$reader.ReadInt16()|Out-Null;if($reader.ReadInt32()-ne48000){throw "Sample rate invalido: $name"}}finally{$reader.Dispose()}}
if($PublishedExe){
    $exe=[IO.Path]::GetFullPath($PublishedExe);if(!(Test-Path -LiteralPath $exe)){throw 'EXE publicado ausente.'}
    $root='C:\GameSyncHub_Test\v0.4.9';$captures=Join-Path $root 'Captures'
    if(Test-Path -LiteralPath $root){Remove-Item -LiteralPath $root -Recurse -Force}
    New-Item -ItemType Directory -Force -Path $root,$captures|Out-Null
    $oldMode=$env:GAMESYNCHUB_TEST_MODE;$oldRoot=$env:GAMESYNCHUB_DATA_ROOT
    try{$env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root;$p=Start-Process $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$captures) -WindowStyle Hidden -PassThru -Wait;if($p.ExitCode-ne0){throw "EXE v0.4.9 fallo: $($p.ExitCode)"}}finally{$env:GAMESYNCHUB_TEST_MODE=$oldMode;$env:GAMESYNCHUB_DATA_ROOT=$oldRoot}
    $cache=Join-Path $root 'LocalAppData\GameSyncHub\AudioCache\v0.4.9';foreach($name in $expected){if((Get-FileHash (Join-Path $cache $name)).Hash-ne(Get-FileHash (Join-Path $audio $name)).Hash){throw "Cache no verificada: $name"}}
    $navigation=Join-Path $cache 'navigation.wav';[IO.File]::WriteAllText($navigation,'cache corrupta',[Text.Encoding]::UTF8)
    $recovery=Join-Path $root 'Captures-Recovery';New-Item -ItemType Directory -Force $recovery|Out-Null
    try{$env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root;$p=Start-Process $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$recovery) -WindowStyle Hidden -PassThru -Wait;if($p.ExitCode-ne0){throw "Recuperacion de cache fallo: $($p.ExitCode)"}}finally{$env:GAMESYNCHUB_TEST_MODE=$oldMode;$env:GAMESYNCHUB_DATA_ROOT=$oldRoot}
    if((Get-FileHash $navigation).Hash-ne(Get-FileHash (Join-Path $audio 'navigation.wav')).Hash){throw 'La cache corrupta no fue reemplazada.'}
    $log=Get-Content (Join-Path $root 'LocalAppData\GameSyncHub\Logs\console-audio.log') -Raw
    foreach($token in @('ambient-loop.wav','pool=4','Accept reproducido','Back reproducido','voz=4/4','Reproducción ambiental iniciada','fade-out completado','fade-in completado')){if($log-notmatch[regex]::Escape($token)){throw "Diagnostico ausente: $token"}}
    if(([regex]::Matches($log,'Move reproducido')).Count-lt1100){throw 'No se registraron dos ciclos de navegacion rapida de 20 segundos.'}
}
Write-Output 'PASS v0.4.9 console audio'
