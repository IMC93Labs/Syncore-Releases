[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'v0419-common.ps1')
$exe=Ensure-V0419RuntimeExe -Force
$integration=Assert-V0419TestPath 'C:\GameSyncHub_Test\v0.4.19\Integration'
if(Test-Path -LiteralPath $integration){Remove-Item -LiteralPath $integration -Recurse -Force}
$defaultContainer=Join-Path $integration 'DefaultProfile';$defaultRoot=Join-Path $defaultContainer 'Normal';$alternateRoot=Join-Path $integration 'AlternateProfile'
$defaultReport=Join-Path $defaultRoot 'profile-diagnostics.json';$alternateReport=Join-Path $alternateRoot 'profile-diagnostics.json'
$environment=@{GAMESYNCHUB_TEST_MODE='1';GAMESYNCHUB_DATA_ROOT=$defaultContainer}

Invoke-V0419Process $exe @('--v0419-profile-diagnostics','--v0419-profile-diagnostics-report',$defaultReport,'--v0419-seed-sentinel') $environment
if(-not(Test-Path -LiteralPath $defaultReport)){throw 'El proceso real no creó el diagnóstico predeterminado.'}
$default=Get-Content -Raw -Encoding utf8 -LiteralPath $defaultReport|ConvertFrom-Json
if($default.Games-notcontains'SENTINEL_DEFAULT_PROFILE'-or-not$default.OnboardingCompleted){throw 'No se preparó el perfil predeterminado sintético.'}
$normalBefore=Get-V0419TreeHash $defaultRoot

Invoke-V0419Process $exe @('--data-root',$alternateRoot,'--v0419-profile-diagnostics','--v0419-profile-diagnostics-report',$alternateReport) $environment
if(-not(Test-Path -LiteralPath $alternateReport)){throw 'El proceso real no creó el diagnóstico alternativo.'}
$alternate=Get-Content -Raw -Encoding utf8 -LiteralPath $alternateReport|ConvertFrom-Json
if([IO.Path]::GetFullPath($alternate.EffectiveRoot)-ne[IO.Path]::GetFullPath($alternateRoot)){throw '--data-root no es la raíz efectiva.'}
if($alternate.Games-contains'SENTINEL_DEFAULT_PROFILE'-or@($alternate.Games).Count-ne0){throw 'El perfil alternativo cargó juegos del perfil predeterminado.'}
if($alternate.OnboardingCompleted){throw 'El onboarding no quedó pendiente en el perfil vacío.'}
if($alternate.SessionCount-ne0){throw 'El perfil alternativo cargó sesiones previas.'}
if($alternate.MachineId-eq$default.MachineId){throw 'El perfil alternativo reutilizó MachineId.'}
if($alternate.OAuthFiles-ne0){throw 'El perfil alternativo reutilizó OAuth.'}
foreach($path in @($alternate.DatabasePath,$alternate.ConfigDirectory,$alternate.CacheDirectory,$alternate.LogsDirectory,$alternate.OAuthDirectory,$alternate.OperationsDirectory,$alternate.TempDirectory,$alternate.MediaDirectory)){
    if(-not[IO.Path]::GetFullPath([string]$path).StartsWith([IO.Path]::GetFullPath($alternateRoot)+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw "Ruta fuera del perfil: $path"}
}
foreach($directory in @('Config','Database','Cache','Logs','OAuth','Operations','Temp','Media')){if(-not(Test-Path -LiteralPath (Join-Path $alternateRoot $directory))){throw "No se creó $directory."}}
if(-not(Test-Path -LiteralPath $alternate.DatabasePath)){throw 'SQLite no se creó dentro del perfil alternativo.'}
$normalAfter=Get-V0419TreeHash $defaultRoot
if($normalBefore-ne$normalAfter){throw 'La ejecución alternativa modificó el perfil predeterminado.'}

$report=Join-Path $script:Codigo 'artifacts\validation-v0419-data-root-runtime.txt'
[IO.File]::WriteAllLines($report,@(
    'Game Sync Hub v0.4.19 - proceso real --data-root',
    (Get-Date -Format o),
    "PASS | EXE publicado real | $exe",
    "PASS | Perfil predeterminado | $defaultRoot",
    'PASS | Sentinel y onboarding completado existen solo en el perfil predeterminado',
    "PASS | Perfil alternativo efectivo | $alternateRoot",
    'PASS | 0 juegos, 0 sesiones, onboarding pendiente y OAuth vacío',
    "PASS | MachineId separado | $($alternate.MachineId)",
    'PASS | SQLite, Config, Cache, Logs, OAuth, Operations, Temp y Media dentro de --data-root',
    "PASS | Perfil predeterminado intacto | SHA256 árbol $normalAfter"
),[Text.UTF8Encoding]::new($false))
Write-Output 'PASS validate-v0419-data-root-runtime'

