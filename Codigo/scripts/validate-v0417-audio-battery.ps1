[CmdletBinding()]
param([string]$ExePath)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim()-ne'0.4.17'){throw 'VERSION no es v0.4.17.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --filter 'FullyQualifiedName~ConsolePolishV0417Tests|FullyQualifiedName~ConsolePolishV0416Tests|FullyQualifiedName~ConsoleAudioV049Tests'
if($LASTEXITCODE-ne0){throw 'Fallaron las pruebas focalizadas v0.4.17.'}
if($ExePath)
{
    $exe=[IO.Path]::GetFullPath($ExePath);if(!(Test-Path -LiteralPath $exe)){throw "EXE ausente: $exe"}
    $root='C:\GameSyncHub_Test\v0.4.17';if(Test-Path -LiteralPath $root){Remove-Item -LiteralPath $root -Recurse -Force}
    $captures=Join-Path $root 'Captures';New-Item -ItemType Directory -Force -Path $captures|Out-Null
    $oldMode=$env:GAMESYNCHUB_TEST_MODE;$oldRoot=$env:GAMESYNCHUB_DATA_ROOT
    try
    {
        $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root
        $process=Start-Process -FilePath $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$captures) -WindowStyle Hidden -PassThru -Wait
        if($process.ExitCode-ne0){throw "El EXE publicado finalizó con código $($process.ExitCode)."}
    }
    finally{$env:GAMESYNCHUB_TEST_MODE=$oldMode;$env:GAMESYNCHUB_DATA_ROOT=$oldRoot}
    $report=Join-Path $captures 'v0417-runtime-validation.txt';if(!(Test-Path $report)){throw 'Informe runtime v0.4.17 ausente.'}
    $text=Get-Content $report -Raw;foreach($token in @('derecha de la hora','sin cambios','30 % y 48 %','90 ms','70 ms')){if($text.IndexOf($token,[StringComparison]::OrdinalIgnoreCase)-lt0){throw "Validación runtime incompleta: $token"}}
    if((Get-Item (Join-Path $captures 'v0417-layout-1920x1080.png')).Length-lt10000){throw 'Captura v0.4.17 inválida.'}
    $audio=Get-Content (Join-Path $root 'LocalAppData\GameSyncHub\Logs\console-audio.log');$moves=@($audio|Where-Object{$_-like'*Move reproducido*'})
    if($moves.Count-lt50-or@($moves|Where-Object{$_-notlike'*voz=1/1*'}).Count-ne0-or@($moves|Where-Object{$_-notlike'*margen=30*'}).Count-ne0){throw 'La protección final de audio no quedó activa.'}
}
Write-Output 'PASS v0.4.17 right-side battery and saturation-safe unchanged sounds'
