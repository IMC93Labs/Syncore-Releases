$ErrorActionPreference='Stop'
$codigo=Split-Path $PSScriptRoot -Parent
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim() -notin @('0.4.4','0.4.5','0.4.6','0.4.7','0.4.8','0.4.9','0.4.10','0.4.11','0.4.12')){throw 'VERSION no conserva ConsoleUX v0.4.4+'}
$vm=Get-Content (Join-Path $codigo 'src/SynCore.App/ConsoleShellViewModel.cs') -Raw
$window=Get-Content (Join-Path $codigo 'src/SynCore.App/ConsoleShellWindow.xaml.cs') -Raw
$view=Get-Content (Join-Path $codigo 'src/SynCore.App/ConsoleShellView.xaml.cs') -Raw
$top=Get-Content (Join-Path $codigo 'src/SynCore.App/ConsoleTopBar.xaml') -Raw
if($vm.Contains('carousel.Add(new(null,true,false))')){throw 'La tarjeta Añadir juego sigue en el carrusel.'}
foreach($value in @('FocusCarousel','FocusActions','FocusTop')){if(-not $view.Contains($value)){throw "Falta $value"}}
foreach($value in @('ConsoleAction.Down','ConsoleAction.Up','ReturnToDesktop()')){if(-not $window.Contains($value)){throw "Falta $value"}}
foreach($value in @('BatteryFillHeight','HasBattery','TopSettingsButton')){if(-not $top.Contains($value)){throw "Falta $value"}}
$audio=Get-ChildItem (Join-Path $codigo 'Assets/Console/Audio') -Filter *.wav
if($audio.Count-ne6){throw "Audio inesperado: $($audio.Count) archivos"}
Write-Host 'PASS v0.4.4 console UX'
