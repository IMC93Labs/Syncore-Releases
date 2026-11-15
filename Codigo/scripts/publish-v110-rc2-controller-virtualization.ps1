[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$target=Join-Path $codigo 'artifacts\publish\v1.1.0-rc2'
$staging=Join-Path $codigo 'artifacts\publish\v1.1.0-rc2.staging'
$helperProject=Join-Path $codigo 'src\SynCore.ControllerVirtualization\SynCore.ControllerVirtualization.csproj'
$helperOutput=Join-Path $codigo 'src\SynCore.ControllerVirtualization\bin\Release\net10.0-windows\win-x64'
$dotnet10=Join-Path $env:TEMP 'GSH-ControllerVirtualizationSpike\dotnet10\dotnet.exe'
$hidMaestro=Join-Path $env:TEMP 'GSH-ControllerVirtualizationSpike\HIDMaestro-v1.7.3\HIDMaestro.Core.dll'
$sdl3=Join-Path $codigo 'src\SynCore.ControllerVirtualization\ThirdParty\SDL3\win-x64\SDL3.dll'
if(Test-Path -LiteralPath $staging){Remove-Item -LiteralPath $staging -Recurse -Force}
foreach($required in @($dotnet10,$hidMaestro,$sdl3)){if(-not(Test-Path -LiteralPath $required)){throw "Dependencia RC2 ausente: $required"}}
New-Item -ItemType Directory -Path $staging|Out-Null
dotnet publish (Join-Path $codigo 'src\SynCore.App\SynCore.App.csproj') -c Release -r win-x64 --self-contained true --no-restore -o $staging -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:DebugType=none -p:DebugSymbols=false -p:UseAppHost=true -p:NuGetAudit=true
if($LASTEXITCODE-ne 0){throw 'Falló la publicación de GameSyncHub.exe.'}
& $dotnet10 build $helperProject -c Release --no-restore -p:HIDMaestroSdkPath=$hidMaestro --nologo
if($LASTEXITCODE-ne 0){throw 'Falló la compilación del helper de virtualización.'}
foreach($name in @('GameSyncHub.ControllerVirtualization.exe','GameSyncHub.ControllerVirtualization.dll','GameSyncHub.ControllerVirtualization.deps.json','GameSyncHub.ControllerVirtualization.runtimeconfig.json','HIDMaestro.Core.dll','SDL3.dll','SDL3-LICENSE.txt')){Copy-Item -LiteralPath (Join-Path $helperOutput $name) -Destination (Join-Path $staging $name)}
$guideReport=Join-Path $staging 'RC2-GUIDE-INTEGRATION.json';& $dotnet10 (Join-Path $staging 'GameSyncHub.ControllerVirtualization.dll') --guide-integration-test --report $guideReport
if($LASTEXITCODE-ne 0){throw 'Falló la prueba integrada Guide de RC2.'}
$guide=Get-Content -LiteralPath $guideReport -Raw|ConvertFrom-Json;if(-not $guide.Passed){throw 'La prueba integrada Guide no confirmó dos toggles sin duplicados.'}
$rumbleReport=Join-Path $staging 'RC2-RUMBLE-INTEGRATION.json';& $dotnet10 (Join-Path $staging 'GameSyncHub.ControllerVirtualization.dll') --rumble-integration-test --report $rumbleReport
if($LASTEXITCODE-ne 0){throw 'Falló la prueba integrada rumble de RC2.'}
$rumble=Get-Content -LiteralPath $rumbleReport -Raw|ConvertFrom-Json;if(-not $rumble.Passed){throw 'La prueba integrada rumble no confirmó latest-wins/overlay/fail-safe.'}
$main=Join-Path $staging 'GameSyncHub.exe';if(-not(Test-Path -LiteralPath $main)){throw 'GameSyncHub.exe ausente.'}
$publishedHelper=Join-Path $staging 'GameSyncHub.ControllerVirtualization.dll'
$manifest=[ordered]@{Version='1.1.0-rc2';FeatureFlag='--controller-virtualization-test';GameSyncHubExeBytes=(Get-Item -LiteralPath $main).Length;GameSyncHubExeSha256=(Get-FileHash -LiteralPath $main -Algorithm SHA256).Hash;ControllerVirtualizationDllBytes=(Get-Item -LiteralPath $publishedHelper).Length;ControllerVirtualizationDllSha256=(Get-FileHash -LiteralPath $publishedHelper -Algorithm SHA256).Hash;Sdl3Version='3.4.12';Sdl3Sha256=(Get-FileHash -LiteralPath (Join-Path $staging 'SDL3.dll') -Algorithm SHA256).Hash;GuideLifecycleCycles=$guide.Cycles;GuideLifecyclePassed=$guide.Passed;RumbleIntegrationPassed=$rumble.Passed;RumbleStressCommands=$rumble.Stress.Commands;RumbleStressLosses=$rumble.Stress.Losses;Files=@(Get-ChildItem -LiteralPath $staging -File|Sort-Object Name|ForEach-Object{$_.Name})}
$manifest|ConvertTo-Json -Depth 3|Set-Content -LiteralPath (Join-Path $staging 'RC2-MANIFEST.json') -Encoding utf8NoBOM
if(Test-Path -LiteralPath $target){Remove-Item -LiteralPath $target -Recurse -Force}
Move-Item -LiteralPath $staging -Destination $target
$manifest|ConvertTo-Json -Depth 3
