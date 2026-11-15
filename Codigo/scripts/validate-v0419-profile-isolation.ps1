[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$app=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.App\App.xaml.cs')
$audio=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.App\Services\ConsoleAmbientSound.cs')
$artwork=Get-Content -Raw -Encoding utf8 -LiteralPath (Join-Path $codigo 'src\SynCore.App\Services\LibraryImageResolver.cs')
if($app-notmatch'AppPaths\.FromArguments\(IsDemo,e\.Args\)'){throw '--data-root no se procesa antes de construir servicios.'}
if($audio-match'AudioDataRoot|SpecialFolder\.LocalApplicationData'){throw 'Audio conserva una ruta local paralela.'}
if($artwork-match'SpecialFolder\.LocalApplicationData|GAMESYNCHUB_DATA_ROOT'){throw 'Carátulas conservan una ruta local paralela.'}
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~DataRootFixV0419Tests' --logger 'console;verbosity=minimal'
if($LASTEXITCODE-ne0){throw 'Fallaron las pruebas de aislamiento v0.4.19.'}
$report=Join-Path $codigo 'artifacts\validation-v0419-profile-isolation.txt'
[IO.File]::WriteAllLines($report,@('Game Sync Hub v0.4.19 - aislamiento de perfil',(Get-Date -Format o),'PASS | argumentos antes de servicios','PASS | rutas centralizadas de SQLite, configuración, OAuth, logs, operaciones, audio e imágenes','PASS | pruebas DataRootFixV0419Tests'),[Text.UTF8Encoding]::new($false))
Write-Output 'PASS validate-v0419-profile-isolation'

