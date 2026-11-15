[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$versions=Join-Path (Split-Path $codigo) 'Versiones'
$target=Join-Path $versions 'v1.1.0-rc8'
if(Test-Path -LiteralPath $target){throw 'RC8 ya existe; no se sobrescribe una entrega.'}
# Folder deployment avoids extracting the compressed runtime/media bundle before App startup.
dotnet publish (Join-Path $codigo 'src/SynCore.App/SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $target -p:PublishSingleFile=false -p:IncludeAllContentForSelfExtract=false -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false --nologo
if($LASTEXITCODE-ne 0){throw 'Falló la publicación RC8.'}
$helperFiles=@('GameSyncHub.ControllerVirtualization.exe','GameSyncHub.ControllerVirtualization.dll','GameSyncHub.ControllerVirtualization.deps.json','GameSyncHub.ControllerVirtualization.runtimeconfig.json','HIDMaestro.Core.dll','SDL3.dll','SDL3-LICENSE.txt')
$helperHashes=[ordered]@{}
foreach($name in $helperFiles){
    $source=Join-Path $versions "v1.1.0-rc7/$name"
    $destination=Join-Path $target $name
    Copy-Item -LiteralPath $source -Destination $destination
    $helperHashes[$name]=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
    if($helperHashes[$name] -ne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash){throw "El helper cambió: $name"}
}
$exe=Join-Path $target 'GameSyncHub.exe'
[ordered]@{Release='v1.1.0-rc8';SourceCommit=(git -C $codigo rev-parse HEAD);ProtectedBaseline='a5b640080c96c8d3dec6befca404cc1e52e5e3dd';Deployment='Self-contained win-x64 folder; keep all files together';HelperFilesSha256=$helperHashes;AppDllSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.dll') -Algorithm SHA256).Hash;ExeBytes=(Get-Item -LiteralPath $exe).Length;ExeSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash;HelperExeSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.ControllerVirtualization.exe') -Algorithm SHA256).Hash;HelperDllSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.ControllerVirtualization.dll') -Algorithm SHA256).Hash}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $target 'RC8-MANIFEST.json') -Encoding utf8NoBOM

'Game Sync Hub v1.1.0-rc8. Ejecuta GameSyncHub.exe desde esta carpeta y conserva todos sus archivos. RC7 permanece intacta. El helper es exactamente el de RC7.' | Set-Content -LiteralPath (Join-Path $target 'LEEME-RC8.txt') -Encoding utf8NoBOM
