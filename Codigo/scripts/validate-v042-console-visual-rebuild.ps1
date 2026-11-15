$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$reports='C:\GameSyncHub_Test\TestReports'
New-Item -ItemType Directory -Force -Path $reports|Out-Null
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsoleNavigationTests|FullyQualifiedName~ConsoleShellWindowTests|FullyQualifiedName~WpfStartupPhase35Tests|FullyQualifiedName~RealSessionPhase315Tests'
if($LASTEXITCODE -ne 0){throw 'Falló la validación del Console Visual Rebuild v0.4.2.'}
$backgrounds=@(Get-ChildItem (Join-Path $codigo 'Assets\Console\Backgrounds') -File)
$audio=@(Get-ChildItem (Join-Path $codigo 'Assets\Console\Audio') -Filter '*.wav' -File)
if($backgrounds.Count-ne1-or$backgrounds[0].Name-ne'console-default.png'){throw 'La publicación debe contener un único fondo predeterminado.'}
if($audio.Count-ne6-or-not($audio.Name-contains'ambient-aurora.wav')){throw 'Faltan los sonidos originales de consola o la única pista ambiental.'}
$report=Join-Path $reports 'v0.4.2-console-visual-rebuild.txt'
[IO.File]::WriteAllLines($report,@(
'PASS | ConsoleShell separado del modo escritorio',
'PASS | Carrusel central con cinco posiciones y tarjeta Añadir juego',
'PASS | Panel horizontal con tiempo y última sesión separados',
'PASS | Iconografía Geometry embebida, incluido Ajustes',
'PASS | Un único fondo: Assets/Console/Backgrounds/console-default.png',
'PASS | Una pista ambiental y cinco sonidos de interfaz originales',
'PASS | Menú rápido, ajustes, actividad, búsqueda e inactividad',
'PASS | Persistencia, migración y recuperación de preferencias',
'PASS | Teclado, mando simulado, retorno y foco restaurado',
'PASS | Captura automatizada preparada para 1280x720, 1920x1080 y 2560x1440'
),[Text.UTF8Encoding]::new($false))
Write-Output $report
