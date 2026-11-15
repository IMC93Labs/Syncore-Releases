# DLSS 5: orquestación de componentes externos

Fecha: 4 de octubre de 2026. **Resultado parcial: arquitectura y primer adaptador implementados; ninguna ruta completa de producción habilitada todavía.**

No se ha reconstruido el contrato NR oficial, copiado código GPL, ejecutado NR en la RTX 4070 ni modificado RDR2. `DLSS5_BACKEND_OFICIAL_BLOQUEO.md` permanece como documento histórico. Guide, HidHide, virtualización, transporte, aislamiento, navegación, audio y OSD no se han modificado.

## Auditoría fijada

Se conservaron fuentes, metadatos de releases y hashes en `artifacts/dlss5-orchestration-audit`. Las conclusiones corresponden a estas revisiones, no a futuras versiones:

| Proyecto | Commit | Licencia y uso en esta fase |
| --- | --- | --- |
| Kizzuwatnaa/DLSS5-Autopilot | d5f335d56de809c46d4d34a7e72087db875f4dcb | MIT; referencia de selección/instalación, no dependencia ejecutada |
| jlrouzies-fr/DLSS5-Feeder | 7b41f5f3e57c260dec6012695c258e876fdfe6c5 | MIT según LICENSE; GitHub devuelve NOASSERTION, por eso se leyó el archivo |
| optiscaler/OptiScaler | 500ed3354f61c7463e086243f6968645c2a90148 | GPLv3; upstream no equivale a una rama NR |
| Dagherbou/OptiScaler_DLSSNR | 973761621353b99bee3dc7d4bb27b117fef2644f | GPLv3; solamente inspección |
| Janblade/OptiScaler-F5-DLSSNR-Multipass | fc4e535ce94d60b931454dfd313bcab4ccc39eed | GPLv3; solamente inspección |
| wilsjo2/OptiScaler-DLSSNR-PreSR-Multipass | 1bd39091337cc07ba961c8e59ded57e21dc95b18 | GPLv3; metadatos/licencia, sin validación de control |
| NIGos/dlss5-bridge | d1cc508a7097534c5c0e01a868ebe3b6657b932b | MIT; puente, no motor NR autónomo |
| RankFTW/rhi-repo | 7ba4207610318daeebdb6f76af152e7e3d2da298 | Mirror sin LICENSE identificada; no aprobado para distribución automática |

Autopilot también enumera otras alternativas, entre ellas y4my4my4m, standalone y Remix. No se han convertido en adaptadores ni declarado compatibles en SYNCORE.

### Selección y preparación externas

Autopilot distingue archivos propios/originales, integra análisis PE, busca DLSS/FSR/XeSS y componentes de motor, elige ejecutable de juego y registra backups. Usa varias fuentes y mirrors; una URL pública no demuestra por sí sola permiso para redistribuir todos sus binarios. La revisión actual puede preferir standalone en ciertos drivers, por lo que Feeder no es su ruta universal. Fuentes: [selección](https://github.com/Kizzuwatnaa/DLSS5-Autopilot/blob/d5f335d56de809c46d4d34a7e72087db875f4dcb/core/dlss.py), [componentes y restricciones de driver](https://github.com/Kizzuwatnaa/DLSS5-Autopilot/blob/d5f335d56de809c46d4d34a7e72087db875f4dcb/core/sources.py), [instalación](https://github.com/Kizzuwatnaa/DLSS5-Autopilot/blob/d5f335d56de809c46d4d34a7e72087db875f4dcb/core/installer.py).

| Ruta auditada | Capacidades externas | Control observado | Estado en SYNCORE |
| --- | --- | --- | --- |
| Native | DLSS propio D3D12; consumidor RenoDX | Addon reciente ofrece toggle; configuración inicial NeuralUplift. No se demostró recarga externa del consumidor | Sin adaptador habilitado |
| Bridge | DLSS D3D11/Vulkan, contrato espejo D3D12 | Config propia con recarga; desactivar el puente no basta para demostrar OFF del consumidor | Sin adaptador habilitado |
| OptiScaler NR | Upscaler existente DLSS/FSR/XeSS; cobertura D3D12/Vulkan y puente DX11 según rama | Menú o tecla configurable cambian DlssNrEnabled en memoria; ini persiste estado. Sin IPC/API externa fiable verificada | Sin adaptador habilitado |
| Feeder | Contrato sintético; fuentes para D3D10/11/12, Vulkan y OpenGL; helpers para otras arquitecturas | Config live; mode=0/2 con enabled=1 | Primer adaptador; despliegue acotado a x64 D3D11/D3D12 y recetas revisadas |

No se ha demostrado compatibilidad de un juego concreto en RTX50. Presencia de una DLL o importaciones PE ambiguas no equivale a API activa confirmada. Las versiones actuales usan otras rutas para x86/DX8/DX9; no se implementan en esta fase.

En Dagherbou el toggle cambia el estado en memoria y genera un aviso; el overlay participa en el procesamiento de entrada aunque su menú no sea visible. No se encontró un watcher público que convierta editar el ini en un ON/OFF externo confirmado. En Janblade, `ApplyModel=false` sigue procesando NR para comparación: **no es OFF real**. Fuentes: [control de tecla](https://github.com/Dagherbou/OptiScaler_DLSSNR/blob/973761621353b99bee3dc7d4bb27b117fef2644f/OptiScaler/menu/menu_common.cpp), [release, APIs y modelo separado](https://github.com/Dagherbou/OptiScaler_DLSSNR/releases/tag/v0.2.0-dlssnr), [rama multipass](https://github.com/Janblade/OptiScaler-F5-DLSSNR-Multipass/blob/fc4e535ce94d60b931454dfd313bcab4ccc39eed/OptiScaler/dlssnr/DlssNr_Menu.cpp).

## Primer adaptador: Feeder

Código propio de SYNCORE, separado de los binarios externos. Flujo conectado al lanzamiento existente:

1. Rechazar preparación en GPU distinta de GeForce RTX50/Blackwell; no analizar ni descargar en RTX40.
2. Analizar PE, hash, API, componentes y señales anti-cheat. Una regla revisada debe acreditar offline, inputs y rango de driver. Sin override de preferencias.
3. Elegir solamente adaptadores implementados. La receta fija versiones, URL, archivo y paquete SHA256, licencia y distribución revisada.
4. Descargar con límites, verificar archivo/paquete y firma NVIDIA del runtime. Extraer únicamente rutas inventariadas; rechazar enlaces y escapes de carpeta.
5. Reutilizar `ExperimentalGameFileTransaction` antes de lanzar. Guardar plan de recuperación antes de modificar y manifest/fingerprint después.
6. Reutilizar la preparación si exe, driver, argumentos, dependencias y archivos preparados no han cambiado. Archivar logs anteriores para distinguir la sesión real.

La preparación generada comienza `enabled=1`, `mode=0`. ON escribe `mode=2`; OFF escribe `mode=0`. Feeder consulta configuración cada 500 ms antes de sus puertas de procesamiento, por lo que OFF no retira los hooks. El controlador espera confirmación hasta 45 s, con consulta cada 500 ms durante la transición. No utiliza teclado, clicks ni interfaz de ReShade. [Fuente del control y gates](https://github.com/jlrouzies-fr/DLSS5-Feeder/blob/7b41f5f3e57c260dec6012695c258e876fdfe6c5/src/dlss5-feed.cpp).

Para Vulkan se conserva este contrato de infraestructura desde el arranque, pero **el despliegue de capa Vulkan todavía no está implementado/aprobado**; el orquestador rechaza esa ruta. No hay instalación tardía de hooks al pulsar ON.

### Evidencia de estado

El monitor distingue Prepared, Off, Activating, Active, Deactivating y Failed. Requiere PID/start/exe actuales, módulos de la misma carpeta con hashes esperados, logs creados en esta ejecución, cabecera del ejecutable, creación de feature **18**, reconocimiento de modo, NR-VERDICT ENGAGED con evaluaciones/submissions y entrega de frames Feeder.

`feature ready` de Feeder acredita su feature DLAA/SR, no NR. `submitted` es el contador reportado por el consumidor, no una medición independiente de finalización GPU. El protocolo NR-VERDICT auditado emite heartbeat de 30 s: se conserva su timestamp original y una validez máxima de 35 s. No se renueva artificialmente al leer. ON/OFF están comprobados **con fixtures de protocolo y archivos reales aislados**, no con un consumidor NR ejecutándose en RTX50. Debe validarse este dialecto con el consumidor/versiones concretas antes de aprobar la receta.

### Archivos y recuperación

La receta inventaría proxy ReShade, Feeder, consumidor, runtimes, provider y shaders. Se generan `ReShade.ini`, `ReShadePreset.ini` y `dlss5-feed.cfg`; la lista exacta debe quedar en el manifest. Logs y datos de preparación viven en la caché DLSS5 existente bajo LocalAppData/SynCore/Dlss5.

Cambio de modo usa intención durable, reemplazo atómico y actualización del hash del manifest. Recuperación admite ambos lados del reemplazo. La restauración comprueba todos los hashes antes de tocar archivos, conserva backups y difiere eliminar DLLs mientras el proceso sigue vivo. Cambios desconocidos de Steam/Epic/Rockstar o del usuario bloquean la restauración, conservando archivo y registro. Un ini reescrito por la herramienta también se trata conservadoramente como cambio desconocido: falta validar sus mutaciones legítimas para la receta final; no se autoriza ciegamente su nuevo hash.

No se sustituye una configuración ReShade preexistente. Esta limitación inicial evita apropiarse de modificaciones del usuario.

## Paquete comprobado y licencias

Se descargó únicamente para auditoría [Feeder v1.18.0-beta.1](https://github.com/jlrouzies-fr/DLSS5-Feeder/releases/tag/v1.18.0-beta.1):

- ZIP SHA256: `DF5E5DD5D15A88DE73885AD164FE6BF9E6CAFC728DB1133B9BE3FC8A25F5BBCB`.
- Addon SHA256: `0BA63410222478E5D17AB760763868D8D4AA25CA4C3D347B03FDE145D94A756D`.
- Inventario íntegro: `feeder-package.json`; licencia fuente MIT archivada. No se cargó código del paquete ni se copió a juegos.

Usar una aplicación instalada, descargar una dependencia, redistribuirla y copiar código son decisiones diferentes. No se ha aprobado automáticamente la redistribución de OptiScaler por separarlo como DLL. No se han incorporado sus fuentes GPL al producto. Feeder/Autopilot MIT no conceden derechos sobre el modelo NVIDIA o todos los contenidos de mirrors. El fork Dagherbou excluye expresamente el modelo de su distribución. La firma acredita procedencia del binario, no sustituye sus condiciones de distribución.

## Bloqueo concreto y pasos mínimos restantes

**El objetivo de una ruta completa automatizada aún no está cumplido.** El catálogo Release está deliberadamente vacío; no contiene una receta ficticia ni un juego declarado compatible sin evidencia. La UI existente muestra «No disponible para este juego», o «No disponible en esta GPU» en la RTX4070.

Antes de habilitar la primera receta falta:

1. Fijar una cadena completa de ReShade/provider/Feeder/consumidor/runtime con procedencia y distribución aprobadas. El mirror de NR no aporta por sí solo esa aprobación.
2. Validar el protocolo y las escrituras de configuración de ese consumidor concreto; las restricciones de driver de Autopilot no son una garantía independiente.
3. Validar ejecutable real/API/guías de un juego offline y publicar la regla de compatibilidad. No hay todavía una regla RDR2 ni ejecución física NR.
4. En RTX50: OFF→ON→OFF→ON sin reiniciar, guías reales, calidad, coste, cierre/reinicio y restauración íntegra. Profundidad, motion y rendimiento NR no se han medido en esta fase.

Los tres primeros puntos son trabajo de software/procedencia pendiente; **no se atribuyen únicamente a falta de RTX50**. La regresión física de Guide permanece pendiente del usuario, separada de esta tarea y sin nuevas solicitudes de prueba.

## Archivos modificados en esta fase

- `src/SynCore.App/Services/Dlss5RouteResolver.cs`: análisis y reglas.
- `Dlss5ComponentManager.cs`: paquetes fijados y extracción.
- `Dlss5PreparationManager.cs`: fingerprint, transacción y recuperación.
- `Dlss5RuntimeMonitor.cs`: evidencia por sesión.
- `FeederAdapter.cs`: contrato de control por configuración.
- `Dlss5Orchestration.cs`: selección/preparación anterior al lanzamiento y catálogo cerrado.
- `Dlss5Paths.cs`: rechazo de rutas enlazadas.
- `Dlss5Service.cs`: catálogo de adaptadores, cierre conservando preparación, validez de evidencia y OFF idempotente confirmado.
- `OfficialDlss5PackageStore.cs`: reutilización interna de verificación de firma existente.
- `src/SynCore.App/App.xaml.cs`: recuperación de preparaciones; excluye demo/simulación/validación.
- `src/SynCore.App/MainViewModel.cs`: enlace previo al lanzador existente.
- `tests/SynCore.Infrastructure.Tests/Dlss5OfficialCapabilityTests.cs`: uso del catálogo nuevo.
- `tests/SynCore.Infrastructure.Tests/Dlss5OrchestrationTests.cs`: regresiones aisladas; ningún mock llega a Release.
- Este documento y evidencias de auditoría/pruebas en artifacts.

No se generó instalador, se reemplazó la aplicación instalada ni se actualizó el helper protegido. La compilación independiente comparte los datos/preferencias habituales, como las Release anteriores.

## Pruebas y compilación entregada

79 pruebas correctas, 0 errores: resolver/RTX50 simulado, rechazo RTX40, hashes y caché, paquete Feeder real extraído sin ejecución, preparación OFF, ON/OFF por fixtures, archivos desconocidos conservados, recuperación de intención/transacción, Control Center, acordeón, gestos Guide y enlace de sesión. TRX: `artifacts/dlss5-orchestration-audit/tests/dlss5-orchestration-physical-gpu.trx`.

Consulta física explícita: RTX4070 Laptop / Ada / driver 617.14, «No disponible en esta GPU», Available=false y Active=false. `live-hardware.json` conserva esta lectura. No hubo NR, lanzamiento de juego ni prueba física de Guide en esta fase. Las pruebas WPF de Control Center incluyen escalas de 1080p y 4K; no equivalen a verificar el overlay sobre juego real.

Publish Release win-x64 autocontenido correcto mediante el procedimiento existente. Permanece una advertencia CS4014 preexistente en MainWindow.xaml.cs:92, ajena a esta tarea. Ejecutable:

`C:\Users\Vector GP77\Desktop\Proyectos IA\SynCore\Codigo\artifacts\test-release-20261004-dlss5-orchestration\SynCore.exe`

Hashes y resultado: `artifacts/dlss5-orchestration-audit/release-evidence.json`. La compilación es de arquitectura/preparación; **no es una Release con DLSS5 operativo**. No se abrió sobre la instancia actual ni se sustituyó la instalación.
