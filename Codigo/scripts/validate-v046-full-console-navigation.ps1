[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if((Get-Content (Join-Path $codigo 'VERSION') -Raw).Trim()-ne'0.4.6'){throw 'VERSION no es v0.4.6.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsolePolishV046Tests|FullyQualifiedName~ConsoleNavigationV045Tests|FullyQualifiedName~ConsoleNavigationTests'
if($LASTEXITCODE-ne0){throw 'Fallo la navegacion completa v0.4.6.'}
$window=Get-Content (Join-Path $codigo 'src\SynCore.App\ConsoleShellWindow.xaml.cs') -Raw
$view=Get-Content (Join-Path $codigo 'src\SynCore.App\ConsoleShellView.xaml.cs') -Raw
foreach($token in @('DetailsActions','CopiesList','SearchKeyboard','SettingsTabs','SettingsOptions','SettingsActions','CloudActions','QuickMenu','ActivityList','HandleConsoleAction')){
    if(($window+$view+(Get-Content (Join-Path $codigo 'src\SynCore.App\Services\ConsoleFullNavigation.cs') -Raw))-notmatch [regex]::Escape($token)){throw "Superficie de navegacion ausente: $token"}
}
Write-Output 'PASS v0.4.6 full console navigation'
