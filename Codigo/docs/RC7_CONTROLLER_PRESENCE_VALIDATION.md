# v1.1.0-rc7 — presencia y haptic de entrada

Baseline protegido: `7c8be823a4cb7e5a96e6a6b1494e5a74bb6a8c32`, rama `codex/v1.1.0`. RC6 se conserva.

## Causas verificadas

El detector de `GamepadInputProvider.cs` es idéntico entre el baseline v1.0.15 (`d1d409f`) y RC6: no aparece un nuevo temporizador fijo de 15 segundos en v1.1. La entrada automática dependía de la confirmación del backend de lectura. XInput podía devolver estado antes de devolver batería física; la alternativa Bluetooth consultaba dispositivos recordados con un nombre concreto y no cubría Wireless Adapter. Si se elegía WinMM, la presencia exigía seis muestras neutrales y después un botón/POV: conectar sin pulsar nada podía dejar la entrada esperando indefinidamente.

La traza real del 05/09/2026 registra `XInputGetState first-success` a las 20:09:57.7924518 UTC y `ControllerConnected; backend=winmm; family=GenericHid` a las 20:10:12.2803335: **14.487882 s dentro de la validación de presencia**, antes de pedir consola. No era el debounce de desconexión (250 ms), el updater ni el helper.

El haptic de introducción retornaba sin emitir nada si el backend era GenericHid o todavía no había un slot XInput validado. Esa misma entrada inició vídeo sin ningún comando de vibración. En otra conexión con batería confirmada sí aparecen comandos XInput correctos.

## Cambio localizado

- Registro persistente de eventos GameInput v2, con enumeración inicial y presencia agregada de Xbox físico para ambos transportes. Los callbacks duplicados no repiten la transición lógica. La interfaz nativa sigue el [header oficial de Microsoft GameInput v2](https://raw.githubusercontent.com/microsoftconnect/GameInput/main/include/v2/GameInput.h).
- Presencia lógica separada de la validación del backend de navegación. El polling y sus filtros existentes permanecen como fallback de presencia cuando GameInput no está disponible, y conservan su función de lectura. Se excluyen dispositivos virtuales/agregados del camino normal.
- Relectura del estado tras suscribirse y al cargar MainWindow; acceso a WPF desde Dispatcher; exclusión de aperturas solapadas mientras `InitializeAsync` está pendiente.
- El haptic usa el dispositivo físico GameInput y el **mismo patrón existente** de 400/60/850 ms y potencias. Se conserva el fallback XInput. No se utiliza ni se modifica la ruta de rumble de gameplay.

## Medición física

Captura del 06/09/2026 en una instancia Demo con perfil aislado. El usuario realizó y confirmó dos ciclos por Bluetooth y dos por Wireless Adapter, con entrada automática y vibración correctas. No se simularon conexiones. Una emisión de haptic por cada intro, cuatro en total.

La pulsación eléctrica de encendido y la negociación radio no están instrumentadas. Para comparar antes/después se usa **la primera lectura XInput exitosa como referencia observable de conexión en Windows**, anterior al callback GameInput. El timestamp nativo y el callback se registran por separado; no se confunden sus milisegundos de entrega con todo el tiempo de conexión física. El transporte corresponde a las dos pruebas confirmadas por el usuario.

| Muestra | Conexión Windows → detección lógica | Detección → petición | Petición → consola revelada | Total conexión Windows → consola revelada |
| --- | ---: | ---: | ---: | ---: |
| Antes, traza 05/09 (mismo detector de RC6) | 14.488 s | 1.632 ms | 3.612 s | 18.102 s |
| Bluetooth 1 | 0.831 s | 1.293 ms | 4.064 s | 4.897 s |
| Bluetooth 2 | 0.221 s | 0.664 ms | 3.479 s | 3.701 s |
| Wireless Adapter 1 | 0.232 s | 0.670 ms | 3.487 s | 3.720 s |
| Wireless Adapter 2 | 0.213 s | 1.337 ms | 3.432 s | 3.646 s |

`ConsoleShellRevealed` significa consola completamente descubierta al terminar la intro, no solo Loaded detrás del vídeo. No se ha acortado la intro para mejorar esa cifra. Las muestras anteriores y posteriores son sesiones reales distintas, no un benchmark controlado de transporte.

| Muestra / conexión UTC | Timestamp nativo → callback | Callback → detección | Callback → intro aceptada | Callback → haptic emitido |
| --- | ---: | ---: | ---: | ---: |
| Bluetooth 1 / 07:55:55.7976467 | 2.257 ms | 0.483 ms | 771.681 ms | 774.365 ms |
| Bluetooth 2 / 07:56:47.0211730 | 0.131 ms | 0.491 ms | 301.654 ms | 302.217 ms |
| Adapter 1 / 07:58:07.2425138 | 0.072 ms | 0.397 ms | 312.883 ms | 313.321 ms |
| Adapter 2 / 07:58:22.8626853 | 0.098 ms | 0.403 ms | 272.688 ms | 273.108 ms |

Durante estas capturas el backend antiguo llegó a validarse a los 17.132 s y 21.399 s, después de la entrada e intro correctas: ya no determina su latencia. Los logs detallados y métricas están en `Codigo/artifacts/rc7/physical.log` y `physical-metrics.json`. La variable opcional `GSH_CONTROLLER_TIMING_LOG` permite separar capturas sin cambiar el destino habitual de diagnósticos.

## Validación y límites

- Focalizados: **96/96**, incluidos 11 casos RC7, gates de inicialización/rumble ejecutados en la Application WPF existente, reconexión, duplicados, estado inicial, ABI, exclusión virtual, 100 ciclos de suscripción y 100 cancelaciones del debounce. Sin sleeps largos añadidos.
- Suite completa: **1.443/1.443**, 0 fallos, 0 omitidos (Core 30, LegacyImport 6, Infrastructure 1.407; 4 min 13 s para Infrastructure).
- Build Release y publicación final: **0 advertencias / 0 errores**. El primer intento de publicación encontró bloqueado el EXE de la captura Demo; se cerró esa instancia y se repitió correctamente, sin cambiar código.
- Las cuatro pruebas físicas comprobaron entrada e haptic con el binario Release de los mismos cambios. Arranque ya conectado e inicialización pendiente están cubiertos por fakes/gates; no se presentan como ensayos físicos adicionales.
- Smoke de la entrega canónica: proceso ejecutado desde RC7, ventana Demo con HWND válido y Responding=True, callback GameInput registrado. Instancias de captura/prueba cerradas al terminar.
- No se ha repetido chaos SAVE/CLOUD.

## Protección y entrega

Diff cero en Core, Infrastructure, App.xaml.cs y herramientas/helper. Comparación exacta adicional de los bloques de startup/restore/updater RC6, lanzamiento desde MainWindow, salida de consola, patrón de intro, procesador de navegación, bucle de polling y debounce: sin cambios. El único cambio de ciclo de entrada en MainWindow es el descrito arriba.

SAVE/CLOUD, game launch, forwarding, neutralización, Resume, edgeGate, Guide, slots, rollback, aislamiento físico, mando virtual y rumble de gameplay conservan su implementación. UAC, RTSS y Control Center no se modifican.

Archivos de esta RC:

- `Codigo/src/SynCore.App/Services/GameInputPhysicalPresence.cs`
- `Codigo/src/SynCore.App/Services/GamepadInputProvider.cs`
- `Codigo/src/SynCore.App/Services/ControllerRuntimeDiagnostics.cs`
- `Codigo/src/SynCore.App/MainWindow.xaml.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/ControllerPresenceRc7Tests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/WpfStartupPhase35Tests.cs`
- `Codigo/scripts/publish-v110-rc7.ps1`
- `Codigo/docs/RC7_CONTROLLER_PRESENCE_VALIDATION.md`

Entrega canónica: `Versiones/v1.1.0-rc7/GameSyncHub.exe`, carpeta win-x64 autocontenida con ReadyToRun. Se deben conservar todos sus archivos. El script rechaza sobrescribir RC7 y copia los siete archivos del helper directamente de RC6. Tamaño y SHA-256 del EXE, DLL de aplicación y helper se registran en `RC7-MANIFEST.json` de la entrega.
