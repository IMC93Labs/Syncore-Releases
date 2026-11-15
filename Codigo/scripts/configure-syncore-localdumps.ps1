[CmdletBinding()]
param(
    [ValidateSet('Enable','Disable')]
    [string]$Mode='Enable',
    [string]$DumpFolder=(Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'GameSyncHub\CrashDumps')
)

$key='HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\GameSyncHub.exe'
$principal=New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))
{
    $quotedScript='"'+$PSCommandPath.Replace('"','\"')+'"'
    $quotedFolder='"'+$DumpFolder.Replace('"','\"')+'"'
    Start-Process -FilePath powershell.exe -Verb RunAs -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',$quotedScript,'-Mode',$Mode,'-DumpFolder',$quotedFolder)
    return
}

if($Mode -eq 'Enable')
{
    New-Item -ItemType Directory -Path $DumpFolder -Force | Out-Null
    New-Item -Path $key -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $DumpFolder -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value 2 -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 3 -Force | Out-Null
    Write-Output "LocalDumps enabled for GameSyncHub.exe: $DumpFolder"
    return
}

if(Test-Path -LiteralPath $key){Remove-Item -LiteralPath $key -Force}
Write-Output 'LocalDumps configuration removed for GameSyncHub.exe. Existing dumps were preserved.'
