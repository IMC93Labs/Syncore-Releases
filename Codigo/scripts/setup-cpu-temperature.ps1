[CmdletBinding()]param([switch]$VerifyOnly,[string]$StatusFile)
$ErrorActionPreference='Stop'
$minimum=[version]'2.2.0.0'
function Get-CpuProviderState {
    $key=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO' -ErrorAction SilentlyContinue
    $version=$null;if($key){[version]::TryParse([string]$key.DisplayVersion,[ref]$version)|Out-Null}
    $driver=Get-CimInstance Win32_SystemDriver -Filter "Name='PawnIO'" -ErrorAction SilentlyContinue
    $signed=$false
    if($driver -and (Test-Path -LiteralPath $driver.PathName -PathType Leaf)){$signed=(Get-AuthenticodeSignature -LiteralPath $driver.PathName).Status -eq 'Valid'}
    [pscustomobject]@{Available=($null-ne $version -and $version-ge $minimum -and $signed -and $driver.State-eq 'Running');Version=[string]$version;Signed=$signed}
}
$state=Get-CpuProviderState
if($VerifyOnly){$state|ConvertTo-Json -Compress;exit 0}
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Solo el instalador autorizado puede preparar el proveedor CPU.'}
$log=Join-Path $PSScriptRoot 'setup-cpu-temperature.log'
"$(Get-Date -Format o)|Prepare|CPU provider" | Add-Content -LiteralPath $log
if($state.Available){if($StatusFile){'Ready'|Set-Content -LiteralPath $StatusFile};exit 0}
$setup=Join-Path $PSScriptRoot 'Dependencies\PawnIO_setup.exe'
if((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash-ne '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'){throw 'El instalador PawnIO no coincide con la edición oficial aprobada.'}
if((Get-AuthenticodeSignature -LiteralPath $setup).Status-ne 'Valid'){throw 'La firma de PawnIO no es válida.'}
# Fixed signed edition; no unrestricted switch, ACL changes or forced restart.
$process=Start-Process -FilePath $setup -ArgumentList '-install','-silent' -Wait -PassThru -WindowStyle Hidden
if($process.ExitCode -notin @(0,3010)){throw "PawnIO no pudo instalarse: $($process.ExitCode)"}
if($process.ExitCode-eq 3010){if($StatusFile){'RestartRequired'|Set-Content -LiteralPath $StatusFile};exit 0}
if(-not (Get-CpuProviderState).Available){throw 'El proveedor CPU no está disponible después de instalar.'}
if($StatusFile){'Ready'|Set-Content -LiteralPath $StatusFile}
