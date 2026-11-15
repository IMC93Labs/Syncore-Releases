$ErrorActionPreference = 'Stop'
$codigo = Split-Path $PSScriptRoot -Parent
if ((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim() -notin @('0.4.3','0.4.4','0.4.5','0.4.6','0.4.7','0.4.8','0.4.9','0.4.10','0.4.11','0.4.12')) { throw 'VERSION no conserva el flujo simplificado v0.4.3+' }
$main = Get-Content (Join-Path $codigo 'src/SynCore.App/MainWindow.xaml') -Raw
$first = Get-Content (Join-Path $codigo 'src/SynCore.App/FirstRunWindow.xaml') -Raw
$add = Get-Content (Join-Path $codigo 'src/SynCore.App/AddGameWizardWindow.xaml') -Raw
if (([regex]::Matches($main,'NavigationToggleStyle').Count) -ne 2) { throw 'La navegación normal no está simplificada.' }
foreach ($value in @('Paso 1 de 2','Conectar Google Drive','Configurar más adelante')) { if (-not $first.Contains($value)) { throw "Falta $value" } }
foreach ($value in @('Paso 1 de 3','Juego','partidas','Todo preparado')) { if (-not $add.Contains($value)) { throw "Falta $value" } }
if ($main.Contains('NavigationToggleStyle}" Content="Copias')) { throw 'Copias sigue como navegación principal.' }
Write-Host 'PASS v0.4.3 simplified flow'
