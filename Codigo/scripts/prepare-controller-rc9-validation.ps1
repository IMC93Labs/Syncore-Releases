[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$target=Join-Path $codigo 'artifacts\rc9-validation'
$dotnet10=Join-Path $env:TEMP 'GSH-ControllerVirtualizationSpike\dotnet10\dotnet.exe'
$hidMaestro=Join-Path $env:TEMP 'GSH-ControllerVirtualizationSpike\HIDMaestro-v1.7.3\HIDMaestro.Core.dll'
foreach($project in @('src\SynCore.ControllerBroker\SynCore.ControllerBroker.csproj','src\SynCore.ControllerVirtualization\SynCore.ControllerVirtualization.csproj','tools\ControllerRc9Harness\ControllerRc9Harness.csproj')){
    & $dotnet10 build (Join-Path $codigo $project) -c Release --no-restore --nologo -p:HIDMaestroSdkPath=$hidMaestro
    if($LASTEXITCODE -ne 0){throw "No se pudo compilar $project"}
}
if(Test-Path -LiteralPath $target){Remove-Item -LiteralPath $target -Recurse -Force}
New-Item -ItemType Directory -Path $target -Force | Out-Null
$helper=Join-Path $codigo 'src\SynCore.ControllerVirtualization\bin\Release\net10.0-windows\win-x64'
$harness=Join-Path $codigo 'tools\ControllerRc9Harness\bin\Release\net10.0-windows\win-x64'
$broker=Join-Path $codigo 'src\SynCore.ControllerBroker\bin\Release\net10.0-windows\win-x64'
Get-ChildItem -LiteralPath $helper -File | Copy-Item -Destination $target
Get-ChildItem -LiteralPath $harness -File | Copy-Item -Destination $target
Copy-Item -LiteralPath (Join-Path $target 'ControllerRc9Harness.exe') -Destination (Join-Path $target 'ControllerRc9Game.exe')
$package=Join-Path $target 'BrokerPackage'
New-Item -ItemType Directory -Path $package -Force | Out-Null
$client=Join-Path $package 'Client'
New-Item -ItemType Directory -Path $client -Force | Out-Null
Get-ChildItem -LiteralPath $helper -File | Copy-Item -Destination $client
foreach($name in @('SynCore.ControllerBroker.dll','SynCore.ControllerBroker.deps.json','SynCore.ControllerBroker.runtimeconfig.json','HIDMaestro.Core.dll')){Copy-Item -LiteralPath (Join-Path $broker $name) -Destination $package}
$runtime=Join-Path $package 'runtime'
New-Item -ItemType Directory -Path $runtime -Force | Out-Null
$runtimeSource=Split-Path $dotnet10
Copy-Item -LiteralPath $dotnet10 -Destination $runtime
foreach($name in @('host','shared')){Copy-Item -LiteralPath (Join-Path $runtimeSource $name) -Destination $runtime -Recurse -Force}
$hashes=[ordered]@{}
Get-ChildItem -LiteralPath $package -Recurse -File | Where-Object Name -ne 'BROKER-PACKAGE.json' | Sort-Object FullName | ForEach-Object {$hashes[$_.FullName.Substring($package.Length+1)]=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
@{Files=$hashes}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $package 'BROKER-PACKAGE.json') -Encoding utf8
foreach($name in @('install-controller-device-broker.ps1','remove-controller-device-broker.ps1')){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $target}
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
@{UserSid=$sid;PackageDirectory=$package;Harness=(Join-Path $target 'ControllerRc9Harness.exe');Report=(Join-Path $target 'physical-results.json')}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $target 'VALIDATION-PATHS.json') -Encoding utf8
'Preparado: '+$target
