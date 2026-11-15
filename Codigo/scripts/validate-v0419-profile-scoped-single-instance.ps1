[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'v0419-common.ps1')
$exe=Ensure-V0419RuntimeExe
$scope=Assert-V0419TestPath 'C:\GameSyncHub_Test\v0.4.19\SingleInstance'
if(Test-Path -LiteralPath $scope){Remove-Item -LiteralPath $scope -Recurse -Force}
$profileA=Join-Path $scope 'ProfileA';$profileB=Join-Path $scope 'ProfileB';$started=[Collections.Generic.List[Diagnostics.Process]]::new()
function Wait-Status([string]$Path){
    $until=(Get-Date).AddSeconds(30);do{if(Test-Path -LiteralPath $Path){$value=Get-Content -Raw -Encoding utf8 -LiteralPath $Path|ConvertFrom-Json;if($value.AgentCount-eq1){return $value}};Start-Sleep -Milliseconds 100}while((Get-Date)-lt$until)
    throw "No apareció un agente activo en $Path"
}
try{
    $agentA=Start-V0419Process $exe @('--agent','--data-root',$profileA);$started.Add($agentA)
    $agentB=Start-V0419Process $exe @('--agent','--data-root',$profileB);$started.Add($agentB)
    $statusA=Wait-Status (Join-Path $profileA 'instance-status.json');$statusB=Wait-Status (Join-Path $profileB 'instance-status.json')
    $agentA.Refresh();$agentB.Refresh();if($agentA.HasExited-or$agentB.HasExited){throw 'Dos perfiles distintos no permanecieron activos simultáneamente.'}
    if($statusA.Identity-eq$statusB.Identity-or$statusA.PipeName-eq$statusB.PipeName){throw 'Los perfiles distintos comparten identidad de instancia.'}
    Invoke-V0419Process $exe @('--agent','--data-root',$profileA) @{} 30000
    Start-Sleep -Milliseconds 300;$agentA.Refresh();if($agentA.HasExited){throw 'La segunda llamada del mismo perfil sustituyó al agente propietario.'}
    $same=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $profileA 'instance-status.json')|ConvertFrom-Json
    if($same.AgentCount-ne1-or$same.AgentProcessId-ne$agentA.Id){throw 'Dos instancias del mismo perfil no se redirigieron al agente existente.'}
    Invoke-V0419Process $exe @('--shutdown-application','--data-root',$profileA) @{} 30000
    Invoke-V0419Process $exe @('--shutdown-application','--data-root',$profileB) @{} 30000
    if(-not$agentA.WaitForExit(15000)-or-not$agentB.WaitForExit(15000)){throw 'Los agentes no terminaron ordenadamente.'}
    $finalA=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $profileA 'instance-status.json')|ConvertFrom-Json
    $finalB=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $profileB 'instance-status.json')|ConvertFrom-Json
    if($finalA.AgentCount-ne0-or$finalB.AgentCount-ne0){throw 'Quedó una instancia registrada.'}
    $report=Join-Path $script:Codigo 'artifacts\validation-v0419-profile-scoped-single-instance.txt'
    [IO.File]::WriteAllLines($report,@('Game Sync Hub v0.4.19 - instancia por perfil',(Get-Date -Format o),"PASS | ProfileA | $($statusA.Identity)","PASS | ProfileB | $($statusB.Identity)",'PASS | dos perfiles simultáneos','PASS | mismo perfil redirigido a un único agente','PASS | cierre ordenado y AgentCount=0'),[Text.UTF8Encoding]::new($false))
    Write-Output 'PASS validate-v0419-profile-scoped-single-instance'
}finally{
    foreach($process in $started){try{$process.Refresh();if(-not$process.HasExited){$process.Kill($true);$process.WaitForExit(5000)|Out-Null}}catch{}finally{$process.Dispose()}}
}
