[CmdletBinding()]
param([string]$PublishedExe)
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~GameArtworkV049Tests'
if($LASTEXITCODE-ne0){throw 'Fallo la validacion de portadas v0.4.9.'}
$cover=Join-Path $codigo 'Assets\Console\Images\default-game-cover.png';if(!(Test-Path $cover)-or(Get-Item $cover).Length-lt100000){throw 'Fallback generico ausente.'}
if($PublishedExe){
    if(!(Test-Path -LiteralPath $PublishedExe)){throw 'EXE publicado ausente.'}
    $captures='C:\GameSyncHub_Test\v0.4.9\Captures'
    foreach($name in @('v049-fallback-console-1920x1080.png','desktop-library-1920x1080.png','v049-runtime-validation.txt')){if(!(Test-Path (Join-Path $captures $name))){throw "Captura de fallback ausente: $name"}}
}
Write-Output 'PASS v0.4.9 game artwork fallback'
