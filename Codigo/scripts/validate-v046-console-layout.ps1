[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$shell=Get-Content (Join-Path $codigo 'src\SynCore.App\ConsoleShellView.xaml') -Raw
$top=Get-Content (Join-Path $codigo 'src\SynCore.App\ConsoleTopBar.xaml') -Raw
$details=Get-Content (Join-Path $codigo 'src\SynCore.App\ConsoleGameDetails.xaml') -Raw
$command=Get-Content (Join-Path $codigo 'src\SynCore.App\ConsoleCommandBar.xaml') -Raw
if($shell-match'BIBLIOTECA DE JUEGOS'){throw 'El titulo de biblioteca sigue presente.'}
if(($details|Select-String 'Width="35\*"' -AllMatches).Matches.Count-ne2-or$details-notmatch'Width="30\*"'){throw 'Los paneles inferiores no son simetricos 35/30/35.'}
if($details-notmatch'DESCRIPCI'-or$details-notmatch'Height="190"'){throw 'El panel Descripcion no tiene la composicion compacta.'}
if($command-notmatch'Height="46"'-or$command-notmatch'HorizontalAlignment="Center"'){throw 'La leyenda inferior no es compacta y centrada.'}
$cloud=$top.IndexOf('TopCloudButton');$battery=$top.IndexOf('BatteryFillWidth');$settings=$top.IndexOf('TopSettingsButton');$clock=$top.IndexOf('IconClock')
if($cloud-lt0-or$battery-le$cloud-or$settings-le$battery-or$clock-le$settings){throw 'Orden incorrecto de la barra superior.'}
if($top-match'ControllerStatus'){throw 'El estado de entrada permanece en la barra superior.'}
if(!(Test-Path (Join-Path $codigo 'Assets\Console\Images\default-game-cover.png'))){throw 'Falta la portada fallback.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsolePolishV046Tests.ConsoleLayout|FullyQualifiedName~ConsolePolishV046Tests.TopBar|FullyQualifiedName~ConsolePolishV046Tests.MissingGameArtwork'
if($LASTEXITCODE-ne0){throw 'Fallo la validacion de layout v0.4.6.'}
Write-Output 'PASS v0.4.6 console layout'
