[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$PublishedExe)
$ErrorActionPreference='Stop'
$exe=[IO.Path]::GetFullPath($PublishedExe);if(!(Test-Path -LiteralPath $exe)){throw 'No existe el EXE publicado.'}
$root='C:\GameSyncHub_Test\v0.4.8\ConsoleFinalPolish';$captures=Join-Path $root 'Captures'
if(Test-Path -LiteralPath $root){Remove-Item -LiteralPath $root -Recurse -Force}
New-Item -ItemType Directory -Force -Path $root,$captures|Out-Null
$previousMode=$env:GAMESYNCHUB_TEST_MODE;$previousRoot=$env:GAMESYNCHUB_DATA_ROOT
try{
    $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root
    $process=Start-Process -FilePath $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$captures) -WindowStyle Hidden -PassThru -Wait
    if($process.ExitCode-ne0){throw "El EXE publicado fallo. ExitCode=$($process.ExitCode)"}
}finally{$env:GAMESYNCHUB_TEST_MODE=$previousMode;$env:GAMESYNCHUB_DATA_ROOT=$previousRoot}
$log=Join-Path $root 'LocalAppData\GameSyncHub\Logs\console-audio.log';if(!(Test-Path -LiteralPath $log)){throw 'No se genero diagnostico de audio.'}
$content=Get-Content $log -Raw
foreach($token in @('ambient-nova.wav','pool=3','Move reproducido','Accept reproducido','Back reproducido','voz=3/3','Reproducción ambiental iniciada','estado=Playing')){
    if($content-notmatch[regex]::Escape($token)){throw "Diagnostico incompleto: $token"}
}
$cache=Join-Path $root 'LocalAppData\GameSyncHub\Cache\ConsoleAudio-v048'
foreach($name in @('ambient-nova.wav','focus.wav','accept.wav','back.wav','error.wav','notification.wav')){if(!(Test-Path -LiteralPath (Join-Path $cache $name))){throw "Cache ausente: $name"}}
foreach($name in @('v048-card-focused-1920x1080.png','v048-action-play-1920x1080.png','v048-topbar-1920x1080.png','v048-keyboard-legend-1920x1080.png','v048-controller-legend-1920x1080.png','v048-runtime-validation.txt')){if(!(Test-Path -LiteralPath (Join-Path $captures $name))){throw "Captura o informe ausente: $name"}}
Write-Output "PASS v0.4.8 runtime navigation, audio and captures | $root"
