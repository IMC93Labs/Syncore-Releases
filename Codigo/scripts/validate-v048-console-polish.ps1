[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim()-ne'0.4.8'){throw 'VERSION no es v0.4.8.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsolePolishV048Tests|FullyQualifiedName~ConsoleNavigationV045Tests|FullyQualifiedName~ConsolePolishV047Tests'
if($LASTEXITCODE-ne0){throw 'Fallo la validacion ConsolePolish v0.4.8.'}
$audio=Join-Path $codigo 'Assets\Console\Audio'
foreach($name in @('ambient-nova.wav','ambient-aurora.wav','focus.wav','accept.wav','back.wav','error.wav','notification.wav')){
    $path=Join-Path $audio $name;if(!(Test-Path -LiteralPath $path)-or(Get-Item -LiteralPath $path).Length-le100){throw "Audio ausente: $name"}
    $bytes=[IO.File]::ReadAllBytes($path);if([Text.Encoding]::ASCII.GetString($bytes,0,4)-ne'RIFF'-or[Text.Encoding]::ASCII.GetString($bytes,8,4)-ne'WAVE'){throw "WAV invalido: $name"}
}
Write-Output 'PASS v0.4.8 console final polish'
