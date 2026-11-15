# RC9 — A02 / K01

Baseline: RC8 `8dacda647c0c02f781aae55e2c6c595dc494b974`.

## Diagnóstico reproducible sin modificar dispositivos

El proceso de comprobación no estaba elevado. HidHideCLI instalado respondió correctamente a `--cloak-state`, `--app-list` y `--dev-list`: cloak desactivado, ninguna ocultación y únicamente sus dos aplicaciones oficiales registradas. No se modificaron estas listas durante el diagnóstico.

Se revisó la fuente local HIDMaestro v1.7.3 correspondiente al SDK cuyo SHA-256 es `95C6D3EC0D41CD7B3ADDA80DA3FFBCD19C9466CC50E08A973C7745A16C7E0BDE`.

| Operación | Privilegio | Evidencia |
|---|---|---|
| GameInput / presencia / Guide | Usuario | Runtime actual y callback GameInput usado por la app no elevada; sin SetupAPI ni cambios de seguridad |
| Mapeo y forwarding de estados | Usuario | Cálculo de estados y canales de entrada del SDK; no operaciones administrativas |
| SDL3 / rumble físico | Usuario | Apertura y órdenes al gamepad; no operaciones administrativas |
| HidHide consultas / Apply / Restore / cloak | Usuario con acceso al dispositivo de control instalado | `ControlDevice.c`: `SDDL_DEVOBJ_SYS_ALL_ADM_RWX_WORLD_RWX_RES_RWX`; GET y SET usan `FILE_READ_DATA`; CLI abre `GENERIC_READ`. Consultas locales verificadas; mutaciones reservadas a prueba física con restauración |
| HIDMaestro CreateController / Dispose | Administrador | `HMContext.CreateController` llama a `DeviceOrchestrator.SetupController`; este modifica HKLM y crea nodos mediante `SetupDiCallClassInstaller(DIF_REGISTERDEVICE)`. Teardown retira nodos |
| PnP rollback / pnputil remove-device | Administrador | Retirada de dispositivos del sistema; se limita a IDs escritos por el broker en diarios protegidos |
| Instalar drivers | Administrador, autorización separada | Fuera de RC9: ni scripts ni protocolo ofrecen esta operación |

Fuentes primarias: [HMContext](https://github.com/hifihedgehog/HIDMaestro/blob/v1.7.3/sdk/HIDMaestro.Core/HMContext.cs), [DeviceNodeCreator](https://github.com/hifihedgehog/HIDMaestro/blob/v1.7.3/sdk/HIDMaestro.Core/Internal/DeviceNodeCreator.cs), [HidHide ControlDevice](https://github.com/nefarius/HidHide/blob/master/HidHide/src/ControlDevice.c), [contrato IOCTL](https://github.com/nefarius/HidHide/blob/master/Shared/HidHideIoctlContract.h).

No se ejecutó CreateController como prueba de permisos: la fuente muestra que también puede ejecutar limpieza y preparación. Leer el código evita una prueba potencialmente modificadora a ciegas.

## Decisión

Quitar `runas` sin separar el ciclo PnP rompe la creación del virtual. La instalación previa del driver no elimina el requisito administrativo de crear cada instancia. El SDK publicado no expone una operación Attach que permita mantener el virtual y reutilizarlo desde procesos normales sin cambiar su ciclo de vida.

Se utiliza un servicio dedicado para poseer el objeto HIDMaestro y su ciclo PnP, instalado una sola vez mediante un script explícito. GameSyncHub y el helper normal no se elevan. El servicio no ejecuta juegos, rutas recibidas, comandos, perfiles arbitrarios ni instala drivers. Acepta únicamente el perfil Xbox 360 y estados validados del usuario configurado, mediante un named pipe local con ACL específica y comprobación del SID, PID, imagen del helper protegido y token no elevado del cliente. El helper y su runtime se instalan en la carpeta protegida; el apphost usa ese runtime y desactiva startup hooks. Los binarios/runtime residen en Program Files con escritura reservada a administradores/SYSTEM; configuración y diarios residen en ProgramData con la misma restricción.

El helper mantiene Guide, HidHide Apply/Restore, overlay, neutralización/resume, SDL y las mismas transformaciones de ejes/botones. El adaptador transporta los estados SDK y su feedback de salida. Su confirmación de envío permite conservar el orden neutralizar → mostrar overlay y reanudar → ocultar. Una pérdida del broker detiene el helper y activa su restauración. El watchdog solicita recuperación por identidad de sesión; nunca suministra IDs PnP al servicio.

## Propiedad A02

Cada intento adquiere un lease opaco. Un fallo libera solo ese lease. Los callbacks se vinculan a la identidad de sesión y liberan de forma idempotente; los callbacks antiguos no afectan a sesiones posteriores del mismo juego. El último consumidor libera el helper. Shutdown invalida todos los leases; Recover reconstruye consumidores por session ID y no duplica adquisiciones.

## Estado de validación

Validaciones sintéticas en `Codigo/artifacts/rc9-tests`. La prueba física requiere configurar el broker y usar `Codigo/artifacts/rc9-validation/ControllerRc9Harness.exe`. El observador se ejecuta bajo otro nombre de EXE para comprobar la visión del juego sin estar en la whitelist HidHide. No se usa ningún juego, cuenta o partida real.

RC9 no se debe declarar lista hasta completar Bluetooth, Wireless Adapter, continuidad A02 y restauración física.

Resultados: 73/73 tests focalizados, 1495/1495 suite Release, 0 warnings / 0 errors en app/helper/broker/harness. Protocolo y autorización 19/19; Guide 100/100 ciclos; rumble sintético 10030/10030, sin pérdidas.

Instalación LocalSystem autorizada explícitamente. La ACL se verificó contra el SID de la cuenta interactiva (no contra el usuario aislado de herramientas). Solo SYSTEM y Administradores pueden escribir los binarios; el usuario configurado tiene lectura/ejecución. La comprobación del proceso cliente rechaza otro EXE del mismo usuario y tokens elevados. El servicio no incorpora endpoints de red y el pipe deniega tokens de red.

Bluetooth y Wireless Adapter: el usuario confirmó entrada, rumble y ausencia de UAC durante el lanzamiento. En ambos, el fallo de B conservó A y el mismo helper en Forwarding. Tras reiniciar el broker se inició correctamente la sesión de Adapter. El primer cierre Bluetooth reveló que el guard de recuperación no reconocía los nodos ROOT/SWD/HID del SDK; el watchdog completó su limpieza. Se corrigió el guard al perfil Xbox 360 fijo, siempre sobre IDs del diario protegido. El cierre posterior de Adapter confirmó HelperStopped y WatchdogNoRollbackNeeded, con HidHide restaurado.

El primer benchmark del transporte encontró P99 7,377 ms. Se agruparon los campos binarios de cada mensaje en buffers separados de lectura y escritura para preservar full duplex y la confirmación síncrona. No cambió el protocolo, el mapeo ni el orden de neutralización. Benchmark final: PASS, 10332 muestras, media 0,443 ms, P99 1,198 ms (<2 ms), CPU 0,117%, 30 ciclos, 0 infracciones de orden. Hubo 8 observaciones XInput que excedieron la ventana del medidor; no equivalen a pérdida confirmada de estados. Los registros físicos anteriores reportaron missed=0 y 0 fallos de rumble.

Comprobación final del transporte agrupado: Bluetooth y Wireless Adapter confirmados por el usuario, incluyendo rumble y ausencia de UAC. A02 PASS en ambos. Los cierres posteriores terminaron sin recuperación adicional. Medición física final: Adapter P99 1,324 ms, Bluetooth P99 1,637 ms, missed=0 en ambos. Verificación administrativa final: todos los diarios completos, 0 dispositivos huérfanos, 0 endpoints TCP/UDP, servicio LocalSystem en ejecución e inicio automático. HidHide vuelve a cloak-off, sin dispositivos ocultos y con sus dos aplicaciones originales. Sin cambios de UAC, HVCI, TESTSIGNING, Secure Boot ni políticas de Windows. La entrega canónica incluirá el manifiesto, hashes y pruebas.
