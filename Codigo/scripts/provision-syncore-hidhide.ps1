[CmdletBinding()]param(
    [Parameter(Mandatory=$true)][ValidateSet('Provision','Remove')][string]$Operation,
    [string]$ReleaseDirectory
)
$ErrorActionPreference='Stop'
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'El provisioning de HidHide requiere administrador.'}
$cli='C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe'
if(-not (Test-Path -LiteralPath $cli -PathType Leaf)){throw 'HidHideCLI no está instalado en la ruta esperada.'}
$data=[IO.Path]::GetFullPath((Join-Path $env:ProgramData 'GameSyncHub.ControllerDeviceBroker'))
$configuration=Join-Path $data 'configuration.json'
$saved=if(Test-Path -LiteralPath $configuration){Get-Content -LiteralPath $configuration -Raw|ConvertFrom-Json}else{[pscustomobject]@{}}
$registered=@(& $cli --app-list | ForEach-Object { if($_ -match '^--app-reg "(.+)"$'){$matches[1]} })
if($Operation -eq 'Provision'){
    if([string]::IsNullOrWhiteSpace($ReleaseDirectory)){throw 'ReleaseDirectory es obligatorio.'}
    $release=[IO.Path]::GetFullPath($ReleaseDirectory)
    $manifestPath=Join-Path $release 'package.json'; $exe=[IO.Path]::GetFullPath((Join-Path $release 'SynCore.exe'))
    if(-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or -not (Test-Path -LiteralPath $exe -PathType Leaf)){throw 'La carpeta no es una publicación válida de SYNCORE.'}
    $manifest=Get-Content -LiteralPath $manifestPath -Raw|ConvertFrom-Json
    $entry=@($manifest.Files|Where-Object {$_.Path -eq 'SynCore.exe'})
    if($entry.Count -ne 1 -or (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $entry[0].Sha256){throw 'SynCore.exe no coincide con el manifiesto de la publicación.'}
    $previous=[string]$saved.AuthorizedGameSyncHubExecutable
    if($registered -notcontains $exe){& $cli --app-reg $exe; if($LASTEXITCODE -ne 0){throw 'No se pudo autorizar SynCore.exe.'}}
    if($previous -and $previous -ne $exe -and [IO.Path]::GetFileName($previous) -in @('SynCore.exe','GameSyncHub.exe') -and $registered -contains $previous){& $cli --app-unreg $previous; if($LASTEXITCODE -ne 0){throw 'No se pudo retirar la ruta administrada anterior.'}}
    $saved|Add-Member -NotePropertyName AuthorizedGameSyncHubExecutable -NotePropertyValue $exe -Force
    New-Item -ItemType Directory -Path $data -Force|Out-Null
    $saved|ConvertTo-Json|Set-Content -LiteralPath $configuration -Encoding utf8
    "SynCore.exe autorizado: $exe"
}else{
    $previous=[string]$saved.AuthorizedGameSyncHubExecutable
    if($previous -and [IO.Path]::GetFileName($previous) -in @('SynCore.exe','GameSyncHub.exe') -and $registered -contains $previous){& $cli --app-unreg $previous; if($LASTEXITCODE -ne 0){throw 'No se pudo retirar el ejecutable administrado de SYNCORE en HidHide.'}}
    if($saved.PSObject.Properties.Name -contains 'AuthorizedGameSyncHubExecutable'){$saved.PSObject.Properties.Remove('AuthorizedGameSyncHubExecutable');$saved|ConvertTo-Json|Set-Content -LiteralPath $configuration -Encoding utf8}
}
