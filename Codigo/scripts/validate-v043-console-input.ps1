$ErrorActionPreference = 'Stop'
$codigo = Split-Path $PSScriptRoot -Parent
$navigation = Get-Content (Join-Path $codigo 'src/SynCore.App/Services/ConsoleNavigationService.cs') -Raw
$gamepad = Get-Content (Join-Path $codigo 'src/SynCore.App/Services/GamepadInputProvider.cs') -Raw
$shell = Get-Content (Join-Path $codigo 'src/SynCore.App/ConsoleShellViewModel.cs') -Raw
foreach ($value in @('ConsoleAction.Home','ConsoleAction.End','Key.Home','Key.End')) { if (-not $navigation.Contains($value)) { throw "Falta $value" } }
if ($gamepad.Contains('joyGetPosEx(id')) { throw 'El fallback de joystick puede causar falsos positivos.' }
if (-not $gamepad.Contains('IsPhysicalDevice')) { throw 'Falta distinguir mando físico.' }
if ($shell.Contains('while(carousel.Count<visible)') -or $shell.Contains('visible/2')) { throw 'El carrusel conserva rellenos repetidos.' }
Write-Host 'PASS v0.4.3 console input'
