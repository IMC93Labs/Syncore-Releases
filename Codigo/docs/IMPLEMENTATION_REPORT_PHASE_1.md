# Informe de implementación — Fase 1

## Actualización 0.1.2 — Fase 1.2

Pulido exclusivamente visual: `FirstRunWindow.xaml` reduce márgenes y alturas, mantiene el footer fuera del área desplazable y distribuye Bienvenida en dos columnas. El `ScrollViewer` conserva `VerticalScrollBarVisibility="Auto"` como fallback, pero el contenido ya no fuerza scroll en la ventana predeterminada de 900×640. La cabecera agrupa logo, estado seguro y cinco pasos; los completados, activo y pendientes tienen jerarquías distintas.

El logo horizontal del asistente y del shell se integra sobre un hero oscuro con acentos cian/magenta suaves. El splash usa `ImageBrush` uniforme, contenedor redondeado, overlay y sombra tenue; continúa identificado como decorativo. El sidebar usa un avatar compacto y Acerca de deja de repetir el logo horizontal. No se añadieron funciones, servicios, modelos, migraciones ni cambios de flujo.

- EXE: `Compilados/GameSyncHub_v0.1.2_Fase1.2_win-x64.exe` — 80.882.834 bytes.
- SHA-256 EXE: `8EC6637163B5204E93D67DFAD3BDB90F3A228BDFF4AE4D0A7A9212E68D0B5E2F`.
- ZIP: `Compilados/GameSyncHub_v0.1.2_Fase1.2_win-x64.zip` — 75.172.623 bytes.
- SHA-256 ZIP: `80938560A335F8865B54507E5EB404C748143CD61F6B77127AEAB94220F33EAB`.
- Build Release: 0 warnings, 0 errores. Tests: 42 superadas, 0 fallidas/omitidas.
- Validadores: tema, cinco pasos, scroll fallback, branding original, ICO y auditoría normal/Demo correctos.
- Smoke OneFile real: normal y `--demo` muestran el modo esperado y v0.1.2, responden, aplican DWM oscuro y cierran mediante `WM_CLOSE`.
- Entorno visual disponible: 1707×960, escala 100 %. La ventana predeterminada del asistente es 900×640 y cabe en áreas de trabajo de 1366×768 y 1920×1080 a 100 %.
- Backup fuente: `BackUp/Versiones/GameSyncHub_v0.1.2_Fase1.2_Codigo_2026-07-17_2137.zip` (`AEC0C7A342AC1675F151AA595446C1B9BC68725A472821D636EFEF18D3750FB7`).

Limitación de validación: el escritorio aislado permitió comprobar ventanas, controles accesibles, DWM y cierre, pero no capturar el contenido acelerado de WPF ni cambiar el escalado real del sistema. Por ello 125 % y 150 % se revisaron estructuralmente —footer fuera del scroll, `MinHeight`, `MaxHeight`, `Stretch=Uniform` y scroll automático—, pero no se declaran visualmente certificados.

## Actualización 0.1.1 — Fase 1.1

Se corrigió globalmente el tema visual: superficies oscuras, contraste, foco, hover, pressed, selected y disabled; navegación activa diferenciada; tarjetas/estados; asistente con stepper propio; diálogos temáticos; barra nativa oscura DWM y ajuste al área visible para DPI 100/125/150. Archivos: `Themes/Colors.xaml`, `Brushes.xaml`, `Typography.xaml`, `Controls.xaml` y `GameSyncHubTheme.xaml`.

Se eliminó `Microsoft.AspNetCore.App`, que solo aportaba DI/logging de forma excesiva. Se sustituyó por `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Logging` y `Microsoft.Extensions.Logging.Abstractions`. El runtimeconfig final contiene solo `Microsoft.NETCore.App` y `Microsoft.WindowsDesktop.App`.

Publicación anterior: carpeta de 612 archivos y 203.764.682 bytes; ZIP de 90.230.096 bytes. Publicación 0.1.1: EXE OneFile autocontenido de 80.878.719 bytes y ZIP de 75.171.954 bytes. No hay DLL, PDB ni runtime JSON sueltos en la entrega.

- EXE: `Compilados/GameSyncHub_v0.1.1_Fase1.1_win-x64.exe`.
- SHA-256 EXE: `7D5E14E7804143F6F9FA5F47F3E716FE45ECD545F4AF630A98399CDF92127FE1`.
- ZIP: `Compilados/GameSyncHub_v0.1.1_Fase1.1_win-x64.zip`.
- SHA-256 ZIP: `E424E7E58864A48DBC6A283584794C9789B5DA1D4234B4BD56D34AB0686E4D41`.
- Build: 0 warnings, 0 errores. Tests: 40 superadas, 0 fallidas/omitidas.
- Smoke OneFile: normal y `--demo` muestran MainWindow + asistente; SQLite normal/Demo permanece separado.
- Validación visual: barras nativas oscuras, branding cargado, asistente y Dashboard sin superficies blancas inesperadas.
- Backup fuente: `BackUp/Versiones/GameSyncHub_v0.1.1_Fase1.1_Codigo_2026-07-15_1948.zip` (`3495AE186CD06517489AF610C59CFC360C82538EB59C1C9ACDCAE67F78FF7485`).

Limitación: es una base visual coherente; el modo consola, accesibilidad avanzada y navegación real con mando no son definitivos. Las funciones peligrosas permanecen Dry Run/Mock/Not Implemented.

## Resultado

Versión 0.1.0 construida como solución .NET 8 WPF con cuatro proyectos de producción y tres de pruebas. Arquitectura MVVM/DI, SQLite con 10 tablas, migración 1, repositorios base, audit trail JSONL+SQLite, validador, importador Legacy Read Only, asistente, Demo aislado, UI y branding.

## Auditoría Legacy

ZIP verificado y extraído sin ejecutar. Se auditó el monolito Python y build PyInstaller. Riesgos principales: ruta/correo codificados, `rmtree` antes de junction, renombrados con fallos silenciados, ausencia de rollback/hash, migraciones sin journal y shortcuts vía PowerShell. Ver documentos `LEGACY_*`.

## Estados funcionales

- Real: WPF, branding, DI/logging, SQLite/migración, repositorios principales, first-run, audit append/verificación/exportación, validación y preview Legacy.
- Read Only: Legacy y catálogo/proveedor local.
- Dry Run: junctions y snapshots.
- Mock: detección, launcher, mando, metadatos, ajustes del sistema.
- Not Implemented: OAuth, nube directa, sincronización, operaciones reales de saves y consola final.

## Branding

Cinco PNG originales enlazados como recursos WPF y verificados por SHA-256. ICO multirresolución generado localmente e integrado mediante `ApplicationIcon`. Hash ICO: `C881991CFBD10CEA332E13DDFB0909466DD39C80122F98265410D373C237E1BC`.

## Validación

`dotnet restore`: correcto tras autorizar NuGet. `dotnet build -c Release`: correcto, 0 warnings/0 errores. `dotnet test`: 32 superadas, 0 fallidas/omitidas. Generación ICO: correcta. Publicación self-contained win-x64: correcta. Smoke tests: normal y `--demo` permanecen activos y crean bases separadas. El ejecutable expone icono integrado 32×32 y el ICO contiene 16/24/32/48/64/128/256 px.

- Compilado: `Compilados/GameSyncHub_v0.1.0_Fase1_win-x64/`.
- ZIP: `Compilados/GameSyncHub_v0.1.0_Fase1_win-x64.zip`.
- SHA-256 ZIP: `64E4C873904320AEE2DB02D26AED893D5F52D7D90CFBFD7A17BE8E72E1F57312`.
- Backup fuente: `BackUp/Versiones/GameSyncHub_v0.1.0_Fase1_Codigo_2026-07-15_1851.zip`.
- SHA-256 backup: `8813503A8FCD558AAC3C92BA45916BAEDC0146FF5F267A9A9A3DA56210A95F5F`.
- Verificación audit trail: correcta, cadena vacía válida en normal y Demo antes de operaciones auditables.

## Limitaciones y siguiente paso

La UI previsualiza, permite seleccionar registros permitidos y exige confirmación; los Blocked no son seleccionables. Quedan por endurecer la transacción conjunta/deduplicación, tamaño recursivo, allowlist UNC y resolución nativa de reparse tags. Próximo paso recomendado: 0.1.x de endurecimiento y reconciliación audit/SQLite; después Fase 2 de biblioteca autorizada.
