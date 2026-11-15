[CmdletBinding()]
param([string]$ExePath)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim()-ne'0.4.16'){throw 'VERSION no es v0.4.16.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --filter 'FullyQualifiedName~ConsolePolishV0416Tests|FullyQualifiedName~ConsolePolishV0415Tests|FullyQualifiedName~ConsolePolishV0414Tests|FullyQualifiedName~ConsoleFixesV0412Tests'
if($LASTEXITCODE-ne0){throw 'Fallaron las pruebas focalizadas v0.4.16.'}
if($ExePath)
{
    $exe=[IO.Path]::GetFullPath($ExePath);if(!(Test-Path -LiteralPath $exe)){throw "EXE ausente: $exe"}
    $root='C:\GameSyncHub_Test\v0.4.16';if(Test-Path -LiteralPath $root){Remove-Item -LiteralPath $root -Recurse -Force}
    $captures=Join-Path $root 'Captures';New-Item -ItemType Directory -Force -Path $captures|Out-Null
    $oldMode=$env:GAMESYNCHUB_TEST_MODE;$oldRoot=$env:GAMESYNCHUB_DATA_ROOT
    try
    {
        $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root
        $process=Start-Process -FilePath $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$captures) -WindowStyle Hidden -PassThru -Wait
        if($process.ExitCode-ne0){throw "El EXE publicado finalizó con código $($process.ExitCode)."}
    }
    finally{$env:GAMESYNCHUB_TEST_MODE=$oldMode;$env:GAMESYNCHUB_DATA_ROOT=$oldRoot}
    $report=Join-Path $captures 'v0416-runtime-validation.txt';if(!(Test-Path $report)){throw 'Informe runtime v0.4.16 ausente.'}
    $text=Get-Content $report -Raw;foreach($token in @('Marca horizontal integrada','ajuste uniforme sin recorte','centros de Jugar','sin caja','Timbre de navegación anterior','90 ms')){if($text.IndexOf($token,[StringComparison]::OrdinalIgnoreCase)-lt0){throw "Validación runtime incompleta: $token"}}
    if((Get-Item (Join-Path $captures 'v0416-layout-1920x1080.png')).Length-lt10000){throw 'Captura v0.4.16 inválida.'}
    $audio=Get-Content (Join-Path $root 'LocalAppData\GameSyncHub\Logs\console-audio.log');$moves=@($audio|Where-Object{$_-like'*Move reproducido*'})
    if($moves.Count-lt50-or@($moves|Where-Object{$_-notlike'*voz=1/1*'}).Count-ne0-or@($moves|Where-Object{$_-notlike'*margen=52*'}).Count-ne0){throw 'La protección final de audio no quedó activa.'}
}
Write-Output 'PASS v0.4.16 branding, uncropped artwork, aligned metadata, floating battery and restored audio'
