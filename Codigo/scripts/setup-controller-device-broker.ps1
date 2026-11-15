[CmdletBinding()]param(
    [Parameter(Mandatory=$true)][string]$ReleaseDirectory,
    [Parameter(Mandatory=$true)][string]$InteractiveUser,
    [string]$LogFile,
    [string]$StatusFile,
    [switch]$PrepareVirtualController
)
$ErrorActionPreference='Stop'
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Setup debe ejecutar el provisioning como administrador.'}
$release=[IO.Path]::GetFullPath($ReleaseDirectory)
$expected=[IO.Path]::GetFullPath((Join-Path $env:ProgramFiles 'SYNCORE'))
$legacy=[IO.Path]::GetFullPath((Join-Path $env:ProgramFiles 'Game Sync Hub'))
if($release -ne $expected -and $release -ne $legacy){throw 'La ruta de instalación no corresponde a SYNCORE ni a una instalación anterior compatible.'}
$account=[Security.Principal.NTAccount]::new($InteractiveUser)
$sid=([Security.Principal.SecurityIdentifier]$account.Translate([Security.Principal.SecurityIdentifier])).Value
if(-not $sid.StartsWith('S-1-5-21-')){throw 'No se pudo resolver una cuenta interactiva válida.'}
$installer=Join-Path $release 'install-controller-device-broker.ps1'
$package=Join-Path $release 'BrokerPackage'
if(-not (Test-Path -LiteralPath $installer -PathType Leaf)){throw 'Falta el instalador controlado del broker.'}
& $installer -PackageDirectory $package -AllowedUserSid $sid -LogFile $LogFile
if($PrepareVirtualController){
    $runtime=Join-Path $package 'runtime\dotnet.exe'
    $broker=Join-Path $package 'SynCore.ControllerBroker.dll'
    if(-not(Test-Path -LiteralPath $runtime -PathType Leaf) -or -not(Test-Path -LiteralPath $broker -PathType Leaf)){throw 'Faltan componentes verificados para preparar HIDMaestro.'}
    & $runtime $broker --install-driver
    if($LASTEXITCODE -ne 0){throw "No se pudo preparar HIDMaestro (código $LASTEXITCODE)."}
}
$provision=Join-Path $release 'provision-syncore-hidhide.ps1'
if(-not(Test-Path -LiteralPath $provision -PathType Leaf)){throw 'Falta el provisioning de HidHide.'}
if(-not(Test-Path -LiteralPath 'C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe' -PathType Leaf)){
    if($StatusFile){Set-Content -LiteralPath $StatusFile -Value 'HidHideMissing' -Encoding ascii}
    if($LogFile){Add-Content -LiteralPath $LogFile -Value 'Optional HidHide dependency missing; SYNCORE core installation completed.' -Encoding utf8}
    return
}
& $provision -Operation Provision -ReleaseDirectory $release
if($StatusFile){Set-Content -LiteralPath $StatusFile -Value 'Ready' -Encoding ascii}
