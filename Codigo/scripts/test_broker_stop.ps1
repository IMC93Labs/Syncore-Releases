$ErrorActionPreference='Stop'
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'install-controller-device-broker.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw $errors[0]}
foreach($name in @('Wait-BrokerStopped','Stop-BrokerService')){
    $function=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name-eq $name},$true)
    Invoke-Expression $function.Extent.Text
}
$service='FakeBroker'
function Write-SetupLog($phase,$message){}
function sc.exe { $global:LASTEXITCODE=$script:exitCode; 'Fake SCM response' }
function Get-Service { [pscustomobject]@{Status=$script:states.Dequeue()} }
function Start-Sleep {}
foreach($case in @(
    @{Code=0;States=@('StopPending','Stopped')},
    @{Code=1061;States=@('Stopped')},
    @{Code=1061;States=@('StopPending','Stopped')},
    @{Code=1062;States=@('Stopped')}
)){
    $script:exitCode=$case.Code;$script:states=[Collections.Generic.Queue[string]]::new()
    foreach($state in $case.States){$script:states.Enqueue($state)}
    Stop-BrokerService
    if($script:states.Count){throw 'Stopped was not observed'}
}
$script:exitCode=5
$failed=$false
try{Stop-BrokerService}catch{$failed=$_.Exception.Message.Contains('5')}
if(-not $failed){throw 'Access denied was ignored'}
function Wait-BrokerStopped { return $false }
$script:exitCode=1061
$failed=$false
try{Stop-BrokerService}catch{$failed=$_.Exception.Message.Contains('Stopped')}
if(-not $failed){throw 'Timeout was ignored'}
'6/6 PASS: real stop function with fake SCM; no machine service changed'
