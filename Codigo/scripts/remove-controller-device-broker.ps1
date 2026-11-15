[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'La retirada del broker requiere administrador.'}
$service='GameSyncHub.ControllerDeviceBroker'
$install=[IO.Path]::GetFullPath((Join-Path $env:ProgramFiles 'GameSyncHub.ControllerDeviceBroker'))
$data=[IO.Path]::GetFullPath((Join-Path $env:ProgramData 'GameSyncHub.ControllerDeviceBroker'))
if(Get-Service -Name $service -ErrorAction SilentlyContinue){try{Stop-Service -Name $service}catch{if((Get-Service -Name $service).Status -ne 'Stopped'){throw}}}
if(Test-Path -LiteralPath $data){foreach($file in Get-ChildItem -LiteralPath $data -Filter '*.lease.json'){if(-not (Get-Content -LiteralPath $file.FullName -Raw|ConvertFrom-Json).Completed){throw 'Hay recuperación pendiente; se conservan los binarios y diarios.'}}}
$provision=Join-Path $PSScriptRoot 'provision-syncore-hidhide.ps1'
if(Test-Path -LiteralPath $provision -PathType Leaf){& $provision -Operation Remove}
if(Get-Service -Name $service -ErrorAction SilentlyContinue){& sc.exe delete $service; if($LASTEXITCODE -ne 0){throw 'No se pudo retirar el servicio.'}}
if($install -ne [IO.Path]::GetFullPath((Join-Path $env:ProgramFiles 'GameSyncHub.ControllerDeviceBroker')) -or $data -ne [IO.Path]::GetFullPath((Join-Path $env:ProgramData 'GameSyncHub.ControllerDeviceBroker'))){throw 'Ruta de retirada inválida.'}
if(Test-Path -LiteralPath $install){Remove-Item -LiteralPath $install -Recurse -Force}
if(Test-Path -LiteralPath $data){Remove-Item -LiteralPath $data -Recurse -Force}
'Broker retirado. No se han desinstalado drivers.'
