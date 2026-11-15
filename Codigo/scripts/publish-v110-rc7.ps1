[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$versions=Join-Path (Split-Path $codigo) 'Versiones'
$target=Join-Path $versions 'v1.1.0-rc7'
if(Test-Path -LiteralPath $target){throw 'RC7 ya existe; no se sobrescribe una entrega.'}
# Folder deployment avoids extracting the compressed runtime/media bundle before App startup.
dotnet publish (Join-Path $codigo 'src/SynCore.App/SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $target -p:PublishSingleFile=false -p:IncludeAllContentForSelfExtract=false -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false --nologo
if($LASTEXITCODE-ne 0){throw 'Falló la publicación RC7.'}
$helperFiles=@('GameSyncHub.ControllerVirtualization.exe','GameSyncHub.ControllerVirtualization.dll','GameSyncHub.ControllerVirtualization.deps.json','GameSyncHub.ControllerVirtualization.runtimeconfig.json','HIDMaestro.Core.dll','SDL3.dll','SDL3-LICENSE.txt')
foreach($name in $helperFiles){Copy-Item -LiteralPath (Join-Path $versions "v1.1.0-rc6/$name") -Destination (Join-Path $target $name)}
$exe=Join-Path $target 'GameSyncHub.exe'
[ordered]@{Release='v1.1.0-rc7';Deployment='Self-contained win-x64 folder; keep all files together';AppDllSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.dll') -Algorithm SHA256).Hash;ExeBytes=(Get-Item -LiteralPath $exe).Length;ExeSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash;HelperExeSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.ControllerVirtualization.exe') -Algorithm SHA256).Hash;HelperDllSha256=(Get-FileHash -LiteralPath (Join-Path $target 'GameSyncHub.ControllerVirtualization.dll') -Algorithm SHA256).Hash}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $target 'RC7-MANIFEST.json') -Encoding utf8NoBOM

'Game Sync Hub v1.1.0-rc7. Ejecuta GameSyncHub.exe desde esta carpeta y conserva todos sus archivos. RC6 permanece intacta. El helper es exactamente el de RC6.' | Set-Content -LiteralPath (Join-Path $target 'LEEME-RC7.txt') -Encoding utf8NoBOM
