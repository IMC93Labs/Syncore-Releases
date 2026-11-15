[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$ui=Get-Content -Raw (Join-Path $codigo 'src\SynCore.App\ConfigureThisDeviceWindow.xaml')
foreach($text in @('x:Name="CloudChoice"','x:Name="LocalChoice"','x:Name="BothChoice"')){
    if(!$ui.Contains($text)){throw "Falta la opción: $text"}
}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~KeepBothPreservesLocalAndDoesNotCreateJunction|FullyQualifiedName~CloudChoiceRestoresVerifiedPackageThenCreatesJunction|FullyQualifiedName~CancelDoesNotModifyLocalSave'
if($LASTEXITCODE-ne0){throw 'Falló la elección local/remota.'}
Write-Output 'PASS v0.4.18 cloud/local/both choices preserve non-selected variants'
