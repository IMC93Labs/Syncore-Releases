[CmdletBinding()]param([Parameter(Mandatory=$true)][string]$InteractiveUser)
$ErrorActionPreference='Stop'
# Only Setup calls this opt-in adapter. Reuse the existing reversible ETW configuration.
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'La configuración opcional corresponde al instalador elevado; SYNCORE no se eleva.'}
$account=[Security.Principal.NTAccount]::new($InteractiveUser)
$sid=([Security.Principal.SecurityIdentifier]$account.Translate([Security.Principal.SecurityIdentifier])).Value
if($sid -notmatch '^S-1-5-21-[0-9-]+$'){throw 'Usuario interactivo no compatible.'}
$configure=Join-Path $PSScriptRoot 'PresentMon\Configure-Permissions.ps1'
if(-not(Test-Path -LiteralPath $configure -PathType Leaf)){throw 'Falta la configuración ETW reversible.'}
& $configure -Mode Enable -UserSid $sid -Confirm:$false
