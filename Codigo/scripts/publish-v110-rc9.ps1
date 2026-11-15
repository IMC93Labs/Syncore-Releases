[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$versions=Join-Path (Split-Path $codigo) 'Versiones'
$target=Join-Path $versions 'v1.1.0-rc9'
if(Test-Path -LiteralPath $target){throw 'RC9 ya existe; no se sobrescribe una entrega.'}
$evidence=Join-Path $codigo 'artifacts\rc9-tests\PHYSICAL-APPROVAL.json'
if(-not(Test-Path -LiteralPath $evidence)){throw 'Falta la validación física aprobada para cerrar RC9.'}
$physical=Get-Content -LiteralPath $evidence -Raw|ConvertFrom-Json
if(-not($physical.Bluetooth -and $physical.WirelessAdapter -and $physical.A02 -and $physical.Restored)){throw 'Validación física RC9 incompleta.'}
# Folder deployment avoids extracting the compressed runtime/media bundle before App startup.
dotnet publish (Join-Path $codigo 'src/SynCore.App/SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $target -p:PublishSingleFile=false -p:IncludeAllContentForSelfExtract=false -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false --nologo
if($LASTEXITCODE-ne 0){throw 'Falló la publicación RC9.'}
$helperFiles=@('GameSyncHub.ControllerVirtualization.exe','GameSyncHub.ControllerVirtualization.dll','GameSyncHub.ControllerVirtualization.deps.json','GameSyncHub.ControllerVirtualization.runtimeconfig.json','HIDMaestro.Core.dll','SDL3.dll','SDL3-LICENSE.txt')
$helperOutput=Join-Path $codigo 'src\SynCore.ControllerVirtualization\bin\Release\net10.0-windows\win-x64'
$helperHashes=[ordered]@{}
foreach($name in $helperFiles){
    Copy-Item -LiteralPath (Join-Path $helperOutput $name) -Destination (Join-Path $target $name)
    $helperHashes[$name]=(Get-FileHash -LiteralPath (Join-Path $target $name) -Algorithm SHA256).Hash
}
Copy-Item -LiteralPath (Join-Path $codigo 'artifacts\rc9-validation\BrokerPackage') -Destination $target -Recurse
foreach($name in @('install-controller-device-broker.ps1','remove-controller-device-broker.ps1')){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $target}
$validation=Join-Path $target 'Validation';New-Item -ItemType Directory -Path $validation | Out-Null
Get-ChildItem -LiteralPath (Join-Path $codigo 'artifacts\rc9-tests') -File | Where-Object Extension -in @('.json','.trx','.log','.txt') | Copy-Item -Destination $validation
$exe=Join-Path $target 'GameSyncHub.exe'
[ordered]@{Release='v1.1.0-rc9';SourceCommit=(git -C $codigo rev-parse HEAD);ProtectedBaseline='8dacda647c0c02f781aae55e2c6c595dc494b974';Deployment='Self-contained win-x64 folder; keep all files together';HelperFilesSha256=$helperHashes;AppDllSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.dll') -Algorithm SHA256).Hash;ExeBytes=(Get-Item -LiteralPath $exe).Length;ExeSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash;HelperExeSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.ControllerVirtualization.exe') -Algorithm SHA256).Hash;HelperDllSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.ControllerVirtualization.dll') -Algorithm SHA256).Hash}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $target 'RC9-MANIFEST.json') -Encoding utf8NoBOM

'Game Sync Hub v1.1.0-rc9. Ejecuta GameSyncHub.exe desde esta carpeta y conserva todos sus archivos. RC8 permanece intacta. Controller Virtualization requiere configurar una vez Controller Device Broker mediante install-controller-device-broker.ps1 como administrador. El uso posterior no solicita elevación. No se instalan drivers.' | Set-Content -LiteralPath (Join-Path $target 'LEEME-RC9.txt') -Encoding utf8NoBOM
