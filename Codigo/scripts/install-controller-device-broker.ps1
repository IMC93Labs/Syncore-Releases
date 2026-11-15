[CmdletBinding()]param(
    [Parameter(Mandatory=$true)][string]$PackageDirectory,
    [Parameter(Mandatory=$true)][string]$AllowedUserSid,
    [string]$LogFile
)
$ErrorActionPreference='Stop'
$service='GameSyncHub.ControllerDeviceBroker'
$install=[IO.Path]::GetFullPath((Join-Path $env:ProgramFiles $service))
$data=[IO.Path]::GetFullPath((Join-Path $env:ProgramData $service))
$package=[IO.Path]::GetFullPath($PackageDirectory)
$backup=$null
$serviceExisted=$false
$serviceWasRunning=$false

function Write-SetupLog([string]$phase,[string]$message){
    $line="$(Get-Date -Format o)|$phase|$message"
    if($LogFile){Add-Content -LiteralPath $LogFile -Value $line -Encoding utf8}
    Write-Output $line
}
function New-BrokerService([string]$binary){
    $displayName='SYNCORE Controller Device Broker'
    Write-SetupLog 'Create' "mechanism=New-Service ServiceName=$service DisplayName='$displayName' StartupType=Automatic Account=LocalSystem BinaryPathName=$binary"
    New-Service -Name $service -BinaryPathName $binary -DisplayName $displayName -StartupType Automatic -ErrorAction Stop|Out-Null
    Write-SetupLog 'Create' 'result=created'
}
function Set-BrokerServiceImagePath([string]$binary){
    Write-SetupLog 'Change' "mechanism=Win32_Service.Change ServiceName=$service PathName=$binary StartMode=Automatic"
    $instance=Get-CimInstance -ClassName Win32_Service -Filter "Name='$service'" -ErrorAction Stop
    if(-not $instance){throw 'Win32_Service no encontró el servicio existente.'}
    $result=Invoke-CimMethod -InputObject $instance -MethodName Change -Arguments @{PathName=$binary;StartMode='Automatic'} -ErrorAction Stop
    Write-SetupLog 'Change' "ReturnValue=$($result.ReturnValue)"
    if([uint32]$result.ReturnValue-ne 0){throw "Win32_Service.Change falló con ReturnValue=$($result.ReturnValue)."}
}
function Invoke-ScDescription{
    $description='Gestión limitada del dispositivo virtual HIDMaestro de SYNCORE. No ejecuta juegos ni instala drivers.'
    $output=@(& sc.exe description $service $description 2>&1);$code=$LASTEXITCODE
    Write-SetupLog 'Describe' "sc.exe description $service '$description'"
    Write-SetupLog 'Describe' "exit=$code output=$(($output|ForEach-Object{"$_"})-join [Environment]::NewLine)"
    if($code-ne 0){throw "sc.exe description falló con exit code $code."}
}
function Wait-BrokerStopped([TimeSpan]$timeout){
    $deadline=[DateTime]::UtcNow+$timeout
    do{
        $current=Get-Service -Name $service -ErrorAction Stop
        if($current.Status-eq 'Stopped'){return $true}
        Start-Sleep -Milliseconds 200
    }while([DateTime]::UtcNow-lt $deadline)
    return $false
}
function Stop-BrokerService{
    Write-SetupLog 'Stop' "sc.exe stop $service"
    $output=@(& sc.exe stop $service 2>&1);$code=$LASTEXITCODE
    Write-SetupLog 'Stop' "exit=$code output=$(($output|ForEach-Object{"$_"})-join [Environment]::NewLine)"
    # A fast stop can finish before ControlService returns (1061/1062).
    # Only SCM's observed Stopped state permits replacing files; never kill the process.
    if($code-ne 0-and $code-ne 1061-and $code-ne 1062){throw "sc.exe stop falló con exit code $code."}
    if(-not(Wait-BrokerStopped ([TimeSpan]::FromSeconds(30)))){throw "El broker no alcanzó el estado Stopped; sc.exe stop exit=$code. No se sustituirán archivos."}
    Write-SetupLog 'Stop' 'FinalState=Stopped'
}
function Wait-ServiceAbsent([TimeSpan]$timeout){
    $deadline=[DateTime]::UtcNow+$timeout
    do{if(-not(Get-Service -Name $service -ErrorAction SilentlyContinue)){return};Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow-lt $deadline)
    throw 'SCM no confirmó la desaparición del servicio; no se ejecutará sc create.'
}
function Protect-BrokerDirectory([string]$path,[bool]$allowRead,[Security.Principal.SecurityIdentifier]$userSid){
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetAccessRuleProtection($true,$false)
    $inherit=[Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
    foreach($id in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($id),'FullControl',$inherit,'None','Allow'))}
    if($allowRead){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($userSid,'ReadAndExecute',$inherit,'None','Allow'))}
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'));Set-Acl -LiteralPath $path -AclObject $acl
}

try{
    $principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if(-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Ejecuta esta configuración puntual como administrador.'}
    $userSid=[Security.Principal.SecurityIdentifier]::new($AllowedUserSid)
    if(-not $AllowedUserSid.StartsWith('S-1-5-21-')){throw 'Se requiere el SID de una cuenta de usuario concreta.'}
    Write-SetupLog 'Validate' "Package=$package"
    $manifest=Get-Content -LiteralPath (Join-Path $package 'BROKER-PACKAGE.json') -Raw|ConvertFrom-Json;$entries=@($manifest.Files.PSObject.Properties)
    foreach($entry in $entries){$file=[IO.Path]::GetFullPath((Join-Path $package $entry.Name));if(-not $file.StartsWith($package+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Ruta fuera del paquete.'};if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash-ne $entry.Value){throw "Hash inválido: $($entry.Name)"}}
    if(Test-Path -LiteralPath $data){foreach($lease in Get-ChildItem -LiteralPath $data -Filter '*.lease.json' -File){if(-not(Get-Content -LiteralPath $lease.FullName -Raw|ConvertFrom-Json).Completed){throw "Actualización bloqueada: existe un lease activo ($($lease.Name))."}}}

    $binary='"'+(Join-Path $install 'runtime\dotnet.exe')+'" "'+(Join-Path $install 'SynCore.ControllerBroker.dll')+'"'
    $current=Get-Service -Name $service -ErrorAction SilentlyContinue;$serviceExisted=$null-ne $current;$serviceWasRunning=$serviceExisted-and $current.Status-ne 'Stopped'
    $changed=@($entries|Where-Object{$destination=[IO.Path]::GetFullPath((Join-Path $install $_.Name));-not(Test-Path -LiteralPath $destination -PathType Leaf)-or(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash-ne $_.Value})
    Write-SetupLog 'Plan' "ServiceExists=$serviceExisted ServiceRunning=$serviceWasRunning ChangedFiles=$($changed.Count)"
    if($serviceExisted-and $changed.Count-gt 0){Write-SetupLog 'Stop' 'Stopping existing service in place';Stop-BrokerService}

    New-Item -ItemType Directory -Path $install -Force|Out-Null;New-Item -ItemType Directory -Path $data -Force|Out-Null
    Protect-BrokerDirectory $install $true $userSid;Protect-BrokerDirectory $data $false $userSid
    if($changed.Count-gt 0){
        $backup=Join-Path $data ('.setup-backup-'+[Guid]::NewGuid().ToString('N'));New-Item -ItemType Directory -Path $backup|Out-Null
        foreach($entry in $changed){$destination=[IO.Path]::GetFullPath((Join-Path $install $entry.Name));if(Test-Path -LiteralPath $destination -PathType Leaf){$saved=Join-Path $backup $entry.Name;New-Item -ItemType Directory -Path (Split-Path $saved) -Force|Out-Null;Copy-Item -LiteralPath $destination -Destination $saved}}
        Write-SetupLog 'Copy' "Replacing $($changed.Count) validated files"
        foreach($entry in $changed){$destination=[IO.Path]::GetFullPath((Join-Path $install $entry.Name));New-Item -ItemType Directory -Path (Split-Path $destination) -Force|Out-Null;Copy-Item -LiteralPath (Join-Path $package $entry.Name) -Destination $destination -Force;if((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash-ne $entry.Value){throw "La copia protegida no coincide con el paquete: $($entry.Name)"}}
        Protect-BrokerDirectory $install $true $userSid
    }

    @{AllowedUserSid=$AllowedUserSid}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $data 'configuration.json') -Encoding utf8
    if(-not $serviceExisted){
        Wait-ServiceAbsent ([TimeSpan]::FromSeconds(30))
        New-BrokerService $binary
        Invoke-ScDescription
    }else{
        $registered=(Get-CimInstance -ClassName Win32_Service -Filter "Name='$service'" -ErrorAction Stop).PathName
        if($registered-ne $binary){Set-BrokerServiceImagePath $binary}
    }
    $registered=(Get-CimInstance -ClassName Win32_Service -Filter "Name='$service'" -ErrorAction Stop).PathName
    Write-SetupLog 'VerifyImagePath' "Expected=$binary Registered=$registered"
    if($registered-ne $binary){throw 'El ImagePath registrado no coincide exactamente con el comando esperado.'}
    Write-SetupLog 'Start' 'Starting and verifying broker';$current=Get-Service -Name $service;if($current.Status-ne 'Running'){Start-Service -Name $service;(Get-Service -Name $service).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))}
    $current=Get-Service -Name $service
    Write-SetupLog 'Start' "FinalState=$($current.Status)"
    if($current.Status-ne 'Running'){throw 'El broker no alcanzó el estado Running.'}
    foreach($entry in $entries){$destination=Join-Path $install $entry.Name;if((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash-ne $entry.Value){throw "Verificación final falló: $($entry.Name)"}}
    if($backup){Remove-Item -LiteralPath $backup -Recurse -Force;$backup=$null};Write-SetupLog 'Healthy' 'Broker installed, running and hash-verified'
}catch{
    Write-SetupLog 'Failed' ($_.Exception.GetType().FullName+': '+$_.Exception.Message)
    if($backup-and(Test-Path -LiteralPath $backup)){Write-SetupLog 'Rollback' 'Restoring previous broker files';Get-ChildItem -LiteralPath $backup -Recurse -File|ForEach-Object{$relative=$_.FullName.Substring($backup.Length+1);Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $install $relative) -Force}}
    if($serviceExisted){$existing=Get-Service -Name $service -ErrorAction SilentlyContinue;if($existing-and $serviceWasRunning-and $existing.Status-ne 'Running'){try{Start-Service -Name $service;(Get-Service -Name $service).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))}catch{Write-SetupLog 'RollbackFailed' $_.Exception.Message}}}
    throw
}finally{if($backup-and(Test-Path -LiteralPath $backup)){Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue}}
