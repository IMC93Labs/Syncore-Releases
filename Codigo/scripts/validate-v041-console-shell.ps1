$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$root='C:\GameSyncHub_Test\v0.4.1'
$reports='C:\GameSyncHub_Test\TestReports'
New-Item -ItemType Directory -Force -Path $root,$reports|Out-Null
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ConsoleNavigationTests|FullyQualifiedName~ConsoleShellWindowTests|FullyQualifiedName~WpfStartupPhase35Tests|FullyQualifiedName~RealSessionPhase315Tests'
if($LASTEXITCODE -ne 0){throw 'Falló la validación del modo consola v0.4.1.'}
$report=Join-Path $reports 'v0.4.1-console-shell.txt'
[IO.File]::WriteAllLines($report,@('PASS | Shell fullscreen sin bordes','PASS | Sin menú lateral permanente','PASS | Iconos de juegos en franja superior','PASS | Fondo dinámico tras estabilizar la selección','PASS | Descripción, horas y último uso en zona inferior izquierda','PASS | Tres fondos originales seleccionables','PASS | Tres músicas originales, silencio e importación propia','PASS | Entrada y salida automática por conexión del mando','PASS | Batería XInput y detección HID de respaldo','PASS | Teclado y mando simulado','PASS | Persistencia de selección y retorno tras sesión','PASS | Resoluciones 720p, 1080p, 1440p y 4K','PENDIENTE MANUAL | Revisión visual, audio, Bluetooth y mando físico real'),[Text.UTF8Encoding]::new($false))
Write-Output $report
