[CmdletBinding(SupportsShouldProcess=$true,ConfirmImpact='High')]
param(
    [Parameter(Mandatory=$true)][ValidateSet('Enable','Undo')][string]$Mode,
    [Parameter(Mandatory=$true)][ValidatePattern('^S-1-5-21-[0-9-]+$')][string]$UserSid
)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
$principal=[Security.Principal.WindowsPrincipal]::new($identity)
if(!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Ejecutar únicamente este script en PowerShell x64 con UAC; no elevar SYNCORE.'}
$group=Get-LocalGroup -SID 'S-1-5-32-559'
$user=Get-LocalUser -SID $UserSid
if(!$user.Enabled){throw 'Usuario local deshabilitado.'}
$statePath=Join-Path $PSScriptRoot ('permissions-'+$UserSid+'.json')
$present=[bool](Get-LocalGroupMember -Group $group.Name | Where-Object {$_.SID.Value -eq $UserSid})
if($Mode -eq 'Enable'){
    if($present){Write-Output 'El usuario ya pertenece al grupo; no se modifica ni se crea un rollback que retire permisos previos.';return}
    if(Test-Path -LiteralPath $statePath){throw 'Ya existe un journal. Revisar o ejecutar Undo antes de otra habilitación.'}
    if(!$PSCmdlet.ShouldProcess($user.Name,'Añadir solo a Performance Log Users (ETW). Permiso persistente, reversible; puede requerir cerrar sesión.')){return}
    @{UserSid=$UserSid;GroupSid='S-1-5-32-559';WasMember=$false;Utc=[DateTimeOffset]::UtcNow.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding utf8
    Add-LocalGroupMember -Group $group.Name -Member $user
    if(!(Get-LocalGroupMember -Group $group.Name | Where-Object {$_.SID.Value -eq $UserSid})){throw 'No se confirmó la pertenencia al grupo.'}
    Write-Output 'Permiso confirmado. Cierra sesión y vuelve a entrar para actualizar el token; SYNCORE continúa sin administrador.'
}else{
    if(!(Test-Path -LiteralPath $statePath)){throw 'No existe journal: no se retiran permisos que pudieran ser anteriores.'}
    $state=Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if($state.UserSid -ne $UserSid -or $state.GroupSid -ne 'S-1-5-32-559' -or $state.WasMember -ne $false){throw 'Journal incompatible.'}
    if(!$PSCmdlet.ShouldProcess($user.Name,'Retirar únicamente la pertenencia ETW añadida por esta configuración')){return}
    if($present){Remove-LocalGroupMember -Group $group.Name -Member $user}
    if(Get-LocalGroupMember -Group $group.Name | Where-Object {$_.SID.Value -eq $UserSid}){throw 'No se confirmó el rollback.'}
    Move-Item -LiteralPath $statePath -Destination ($statePath+'.restored-'+[DateTime]::UtcNow.ToString('yyyyMMddHHmmss'))
    Write-Output 'Rollback confirmado. Cierra sesión para retirar el permiso del token existente.'
}
