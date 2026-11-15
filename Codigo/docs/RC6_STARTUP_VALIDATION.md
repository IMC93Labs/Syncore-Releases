# v1.1.0-rc6 — arranque, activación y updater

Base: `codex/v1.1.0`, `5c0d462f40c2aa48dd512e2dd322f65a3a3702a2`. RC5 no se sobrescribe.

## Causas y alcance

- La creación de MainWindow iniciaba el refresh en su constructor y el coordinador esperaba biblioteca y salud de saves antes de Show, manteniendo también ocupado el gate de activación. La bandeja y el inicio del agente precedían al primer frame. Ahora la biblioteca/salud empieza después del frame y se mantiene el orden interno de esas operaciones. La bandeja y el agente también se inician después del frame en el arranque visible; se conserva el camino del agente oculto y del lanzamiento solicitado.
- El Hide encolado al minimizar no comprobaba si la ventana ya había sido restaurada. Ahora vuelve a comprobar el estado dentro del mismo gate. Show/restore/Activate continúa usando la misma MainWindow. Los procesos secundarios ya no inicializan LibVLC antes de reenviar la activación.
- El updater empezaba en Loaded, descartaba el resultado de llamadas posteriores mediante un flag y mantenía el texto anterior cuando la búsqueda automática no encontraba una versión nueva. Ahora una tarea singleton arranca en background tras registrar servicios, retiene el resultado y alimenta la presentación existente de Biblioteca, About y Console. Navegar a About no inicia búsquedas; el botón manual sí lo permite. El error de red sigue siendo un error, sin presentarlo como confirmación de última versión.
- La entrega usa una carpeta win-x64 autocontenida con ReadyToRun, evitando la extracción del bundle comprimido. Hay que conservar todos los archivos junto al EXE. El helper y sus dependencias son los siete archivos originales de RC5, sin recompilar.

## Medidas

Perfil Demo explícito y aislado en `Codigo/artifacts/rc6/profile`, sin saves ni cuenta reales. Las medidas externas comprueban ventana visible/habilitada y respuesta a WM_NULL; las internas registran ContentRendered y una sonda Dispatcher de prioridad Input. No equivalen a una prueba física del perfil del usuario.

| Condición | RC5/base | RC6 final |
| --- | ---: | ---: |
| EXE entregado, primera ejecución medida | 8.317 s (extracción nueva) | 5.134 s visible/responsive; 5.087 s frame/Input |
| Caché estabilizada, muestra 2 | 1.467 s | 0.990 s |
| Caché estabilizada, muestra 3 | 1.460 s | 0.976 s |
| Primera muestra tras las ejecuciones en frío | 1.536 s | 3.117 s |

**Limitación pendiente:** el primer arranque medido aún supera cinco segundos. No se afirma que el objetivo de arranque en frío prácticamente inmediato esté satisfecho. Las ejecuciones intermedias con compilación/suite concurrente oscilaron entre 6.8 y 9.8 s y no se usan para afirmar una mejora estable.

Traza interna RC6 estabilizada (ms desde creación del proceso):

| Hito | ms |
| --- | ---: |
| AppStartup | 136.2 |
| Servicios registrados / inicio updater | 170.6 |
| Base de datos y preferencias preparadas | 229.2 |
| Creación MainWindow: inicio / fin | 239.1 / 717.3 |
| Show: inicio / fin | 732.7 / 920.9 |
| ContentRendered / Dispatcher Input | 974.8 / 976.0 |
| Inicio agente / retorno inicial | 1045.2 / 1093.6 |
| Biblioteca lista | 1335.5 |

La base instrumentada, antes de modificar el flujo, registró 7.562 s hasta frame/Input en su primera ejecución y 1.458 s en la siguiente. Su espera previa a Show fue 219/127 ms en este perfil pequeño; la regresión con una inicialización detenida se comprueba con gates, no mediante sleeps.

La prueba de activación usa una orden Show después de Hide, comprueba una única MainWindow y vuelve a ejecutar el EXE: el proceso secundario termina con código 0 y permanece el mismo agente. Las muestras RC6 estabilizadas devolvieron la activación en 31 y 101 ms mientras terminaba la inicialización secundaria. El test STA cubre además minimizar y restaurar antes de ejecutar el Hide pendiente.

## Validación

- 77 tests focalizados pasan, sin omisiones: gates de carga lenta/resultado de red, MainWindow real en el Application STA existente, mismo objeto tras un clic, ausencia de duplicados, retención del updater, aviso condicionado a Biblioteca, estado About sin update, navegación sin consultas extra, botón manual y consumidores Console.
- Suite final: 1432/1432 pasan (Core 30, LegacyImport 6, Infrastructure 1396), cero fallos y cero omisiones; Infrastructure tarda 4 min 59 s. Ejecución final sin cargas de medición/publicación concurrentes.
- Release: 0 warnings y 0 errors.
- Una ejecución anterior de la suite pasó 1431/1431; otra, después de añadir un test, tuvo un fallo temporal en `WatchdogMeasuresAbsenceOfProgressInsteadOfAbsoluteTransferDuration` mientras se publicaba/medía. No se cambió ese test ni el motor de nube.
- No se ejecutó chaos 700/400/6.
- Evidencia de timings, TRX, builds y comparación protegida: `Codigo/artifacts/rc6/`.

## Protección RC5

- Diff de los proyectos Core, Infrastructure, LegacyImport y ControllerVirtualization: cero.
- Métodos de controller, entrada/salida de consola, rumble, shutdown y OnExit: idénticos a la base.
- Algoritmos SAVE/CLOUD y launcher: sin cambios. Solo se difiere su inicialización de presentación ya existente.
- Siete archivos auxiliares de RC5: identidad byte a byte. RC5 permanece intacta.
- RC6 está preparada para prueba física; permanece la limitación de arranque en frío indicada arriba.

## Archivos modificados

- `Codigo/src/SynCore.App/App.xaml.cs`
- `Codigo/src/SynCore.App/MainViewModel.cs`
- `Codigo/src/SynCore.App/MainWindow.xaml.cs`
- `Codigo/src/SynCore.App/MainWindowCoordinator.cs`
- `Codigo/src/SynCore.App/Services/PublicReleaseUpdater.cs`
- `Codigo/src/SynCore.App/Services/StartupTiming.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/StartupRestoreUpdaterRc6Tests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/WpfStartupPhase35Tests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/StartupExperienceV1012Tests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/StartupSaveHealthV109Tests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/VisualFlowV1013Rc2Tests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/RemoteDeleteBackgroundV058dTests.cs`
- `Codigo/scripts/publish-v110-rc6.ps1`
- `Codigo/docs/RC6_STARTUP_VALIDATION.md`

Entrega: `Versiones/v1.1.0-rc6/GameSyncHub.exe`. `RC6-MANIFEST.json` contiene los SHA-256 del EXE, DLL principal y helper. El commit final queda asociado también en ese manifiesto.
