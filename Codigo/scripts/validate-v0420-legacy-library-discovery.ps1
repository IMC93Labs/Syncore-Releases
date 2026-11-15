[CmdletBinding()]param()
$ErrorActionPreference='Stop';$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'));$source=(Get-Content -Raw -Encoding utf8 (Join-Path $codigo 'src\SynCore.Infrastructure\RemoteLibraryServices.cs'))+(Get-Content -Raw -Encoding utf8 (Join-Path $codigo 'src\SynCore.Core\RemoteLibraryRecoveryDomain.cs'))
foreach($contract in @('Estado de la partida.json','Commits','Datos','DiscoverAsync','RequiresRecoveryConfirmation')){if(-not$source.Contains($contract)){throw "Falta $contract"}};Write-Output 'PASS v0.4.20 indexless and legacy discovery'
