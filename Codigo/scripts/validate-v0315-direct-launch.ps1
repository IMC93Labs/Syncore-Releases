[CmdletBinding()]param()
. (Join-Path $PSScriptRoot 'v0315-common.ps1')
if((Invoke-FakeGame 'direct-exe' 'save' 2)-ne 0){throw 'Apertura directa real falló.'};$lines=@('PASS | EXE real abierto directamente por ruta completa')+(Invoke-PhaseTests 'FullyQualifiedName~DirectSession|FullyQualifiedName~ProcessRuntimeRejectsSameNameFromAnotherInstallation');$report=Write-V0315Report 'v0.3.15-direct-launch.txt' $lines;Write-Output "PASS - apertura directa - $report"
