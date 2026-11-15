[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$root=[IO.Path]::GetFullPath((Join-Path $codigo '..'))
$backupDir=Join-Path $root 'BackUp'
if(Test-Path -LiteralPath $backupDir){throw "Backups deshabilitados: elimina la carpeta antes de continuar: $backupDir"}
Write-Output 'Backups deshabilitados. Los entregables aprobables se conservan exclusivamente en Versiones.'
