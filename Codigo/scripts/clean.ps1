[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$targets=Get-ChildItem -LiteralPath $codigo -Directory -Recurse | Where-Object { $_.Name -in @('bin','obj') }
foreach($target in $targets){$resolved=[IO.Path]::GetFullPath($target.FullName);if(-not $resolved.StartsWith($codigo+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw "Ruta fuera de Codigo: $resolved"};Remove-Item -LiteralPath $resolved -Recurse -Force}
Write-Output "Limpieza limitada a bin/obj completada."
