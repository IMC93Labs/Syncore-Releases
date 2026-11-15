$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$audio=Join-Path $codigo 'Assets\Console\Audio'
foreach($name in @('ambient-aurora.wav','focus.wav','accept.wav','back.wav','error.wav','notification.wav')){
    $path=Join-Path $audio $name
    if(!(Test-Path -LiteralPath $path) -or (Get-Item -LiteralPath $path).Length -le 100){throw "Audio ausente o vacio: $name"}
}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsoleUxV044Tests.OriginalAmbientTrackAndUiSoundsArePackaged|FullyQualifiedName~ConsoleNavigationV045Tests.OneRealFocusChangeRaisesOneAudioEventAndNoOpRaisesNone'
if($LASTEXITCODE-ne0){throw 'Fallo la validacion de audio v0.4.5.'}
Write-Output 'PASS v0.4.5 embedded console audio'
