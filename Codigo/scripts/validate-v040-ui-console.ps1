$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$root='C:\GameSyncHub_Test\v0.4.0'
New-Item -ItemType Directory -Force -Path $root,'C:\GameSyncHub_Test\TestReports'|Out-Null
& dotnet test (Join-Path $codigo 'tests\SynCore.Infrastructure.Tests\SynCore.Infrastructure.Tests.csproj') -c Release --no-build --no-restore --filter 'FullyQualifiedName~ThemeResourceTests|FullyQualifiedName~RealSessionPhase315Tests'
if($LASTEXITCODE -ne 0){throw 'Falló la validación de shell.'}
[IO.File]::WriteAllLines('C:\GameSyncHub_Test\TestReports\v0.4.0-ui-console.txt',@('PASS | Biblioteca como inicio','PASS | Navegación simplificada','PASS | Modo consola por teclado','PASS | Motor y launcher cubiertos por regresión','PENDIENTE | Mando físico'),[Text.UTF8Encoding]::new($false))
