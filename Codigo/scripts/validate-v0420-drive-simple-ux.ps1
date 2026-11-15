[CmdletBinding()]param()
$ErrorActionPreference='Stop';$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$wizard=(Get-Content -Raw -Encoding utf8 (Join-Path $codigo 'src\SynCore.App\FirstRunWindow.xaml'))+(Get-Content -Raw -Encoding utf8 (Join-Path $codigo 'src\SynCore.App\FirstRunWindow.xaml.cs'))
foreach($text in @('Guarda y recupera tus partidas con Google Drive','Conectar con Google Drive','Usar solo este equipo','Recuperar biblioteca','Revisar detalles')){if(-not$wizard.Contains($text)){throw "Falta $text"}};Write-Output 'PASS v0.4.20 simple Drive UX'
