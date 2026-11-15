[CmdletBinding()]
param([string]$ExePath)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim()-ne'0.4.13'){throw 'VERSION no es v0.4.13.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --filter 'FullyQualifiedName~ConsoleInputLayoutV0413Tests|FullyQualifiedName~ConsoleLayoutV0410Tests|FullyQualifiedName~ConsoleShellWindowTests'
if($LASTEXITCODE-ne0){throw 'Fallaron las pruebas focalizadas v0.4.13.'}
if($ExePath)
{
    $exe=[IO.Path]::GetFullPath($ExePath);if(!(Test-Path -LiteralPath $exe)){throw "EXE ausente: $exe"}
    $root='C:\GameSyncHub_Test\v0.4.13';$captures=Join-Path $root 'Captures';New-Item -ItemType Directory -Force -Path $captures|Out-Null
    $oldMode=$env:GAMESYNCHUB_TEST_MODE;$oldRoot=$env:GAMESYNCHUB_DATA_ROOT
    try
    {
        $env:GAMESYNCHUB_TEST_MODE='1';$env:GAMESYNCHUB_DATA_ROOT=$root
        $process=Start-Process -FilePath $exe -ArgumentList @('--demo','--v043-visual-validation','--v043-visual-validation-dir',$captures) -WindowStyle Hidden -PassThru -Wait
        if($process.ExitCode-ne0){throw "El EXE publicado finalizó con código $($process.ExitCode)."}
    }
    finally{$env:GAMESYNCHUB_TEST_MODE=$oldMode;$env:GAMESYNCHUB_DATA_ROOT=$oldRoot}
    $report=Join-Path $captures 'v0413-runtime-validation.txt';if(!(Test-Path $report)){throw 'Informe runtime v0.4.13 ausente.'}
    $text=Get-Content $report -Raw;foreach($token in @('menú contextual captura foco','menú rápido captura foco','Cierre de juego restaura Biblioteca','Desconexión física del mando','Bloques inferiores flotantes')){if($text.IndexOf($token,[StringComparison]::OrdinalIgnoreCase)-lt0){throw "Validación runtime incompleta: $token"}}
    foreach($name in @('v0413-layout-1920x1080.png','v0413-game-actions-1920x1080.png','v0413-quick-menu-1920x1080.png')){if((Get-Item (Join-Path $captures $name)).Length-lt10000){throw "Captura inválida: $name"}}
}
Write-Output 'PASS v0.4.13 console input, focus, layout and controller lifecycle'
