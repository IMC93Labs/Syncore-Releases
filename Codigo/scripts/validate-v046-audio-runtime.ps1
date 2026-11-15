[CmdletBinding()]
param([string]$PublishedExe)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$audio=Join-Path $codigo 'Assets\Console\Audio'
foreach($name in @('ambient-aurora.wav','focus.wav','accept.wav','back.wav','error.wav','notification.wav')){
    $path=Join-Path $audio $name
    if(!(Test-Path -LiteralPath $path)-or(Get-Item -LiteralPath $path).Length-le100){throw "Audio ausente o vacio: $name"}
    $bytes=[IO.File]::ReadAllBytes($path)
    if([Text.Encoding]::ASCII.GetString($bytes,0,4)-ne'RIFF'-or[Text.Encoding]::ASCII.GetString($bytes,8,4)-ne'WAVE'){throw "WAV incompatible: $name"}
}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsolePolishV046Tests.PublishedAudio|FullyQualifiedName~ConsolePolishV046Tests.MissingAudioKeys|FullyQualifiedName~ConsoleNavigationV045Tests.OneRealFocusChange'
if($LASTEXITCODE-ne0){throw 'Fallo el pipeline automatizado de audio v0.4.6.'}
if($PublishedExe){
    $exe=[IO.Path]::GetFullPath($PublishedExe);if(!(Test-Path -LiteralPath $exe)){throw 'No existe el EXE publicado indicado.'}
    $root='C:\GameSyncHub_Test\v0.4.6\AudioRuntime';$captures=Join-Path $root 'Captures'
    if(Test-Path -LiteralPath $root){Remove-Item -LiteralPath $root -Recurse -Force}
    New-Item -ItemType Directory -Force -Path $root,$captures|Out-Null
    $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root
    $process=Start-Process -FilePath $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$captures) -WindowStyle Hidden -PassThru -Wait
    if($process.ExitCode-ne0){throw "El EXE publicado fallo durante la prueba runtime de audio. ExitCode=$($process.ExitCode)"}
    $log=Join-Path $root 'LocalAppData\GameSyncHub\Logs\console-audio.log'
    if(!(Test-Path -LiteralPath $log)){throw 'El EXE publicado no genero diagnostico de audio.'}
    $content=Get-Content $log -Raw
    foreach($token in @('ambient-aurora.wav','focus.wav','reproducido por SoundPlayer','volumen solicitado=')){if($content-notmatch[regex]::Escape($token)){throw "Diagnostico de audio incompleto: $token"}}
    if($content-notmatch'Música abierta'-and$content-notmatch'Fallback SoundPlayer activo'){throw 'No se inició ni el reproductor principal ni el fallback WAV.'}
    $cache=Join-Path $root 'LocalAppData\GameSyncHub\Cache\ConsoleAudio-v046'
    foreach($name in @('ambient-aurora.wav','focus.wav','accept.wav','back.wav','error.wav','notification.wav')){if(!(Test-Path (Join-Path $cache $name))){throw "Cache runtime ausente: $name"}}
    Write-Output "PASS v0.4.6 published audio pipeline | $log"
}
else{Write-Output 'PASS v0.4.6 audio pipeline (runtime publicado pendiente)'}
