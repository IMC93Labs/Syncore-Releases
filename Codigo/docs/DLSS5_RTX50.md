# DLSS 5: arquitectura RTX 50 y validación pendiente

Fecha: 4 de octubre de 2026. Esta fase prepara capacidades y contratos; **no entrega Neural Rendering operativo**.

## Estado entregado

- En la máquina real: NVIDIA GeForce RTX 4070 Laptop GPU, Vendor 10DE, arquitectura NVML 8 / Ada Lovelace, driver 617.14. Resultado: «No disponible en esta GPU», toggle deshabilitado. Sin descarga, preparación ni modificación de juegos.
- La política admite la familia GeForce RTX 50 con arquitectura Blackwell confirmada y driver identificado. Incluye 5050, 5060/Ti, 5070/Ti, 5080, 5090 y variantes Laptop; no es una lista cerrada de tres modelos. La elegibilidad de hardware no implica que un juego tenga integración NR.
- El catálogo de backends de producción queda vacío deliberadamente. Incluso una RTX 50 muestra «No disponible» hasta incorporar una integración oficial revisada y compatible con ese juego. Ningún flag de usuario habilita la simulación.
- La Release sirve para comprobar capacidad/UI y regresiones de Control Center. Comparte datos y preferencias normales con la instalación existente. No incluye instalador ni runtimes NR.

## Detector y asociación al proceso

`WindowsDlss5HardwareProbe` enumera adaptadores físicos mediante DXGI, identifica arquitectura y driver con NVML del controlador instalado en System32 y correlaciona PCI vendor/device/subsystem únicamente cuando no existe ambigüedad. No descarga NVML.

Reutiliza el PID y hora de inicio del proceso final publicados por la sesión de SYNCORE. Verifica identidad y ruta del ejecutable; los contadores PDH GPU Engine de **ese PID** proporcionan el LUID del adaptador que ejecuta 3D/Graphics. No elige la GPU más potente ni la más ocupada del sistema y no interpreta el motor Copy de una iGPU como renderer. Si existen varios renderers o faltan datos, no habilita NR. Dos placas PCI idénticas sin correlación inequívoca tampoco se dan por compatibles.

La detección trabaja fuera del hilo UI; inventario cacheado un minuto, muestreo PDH de 300 ms solo cuando corresponde. Las RTX 40 no reciben consultas periódicas del proceso para NR. Las inyecciones de hardware/backend son internas; la instancia de producción siempre utiliza Windows y el catálogo oficial.

## Rutas preparadas y confirmación

`IDlss5BackendCatalog` seleccionará automáticamente una integración revisada:

| Ruta | Condición y comportamiento |
| --- | --- |
| Nativa | Capacidad consultada a una integración soportada del juego y mecanismo ON/OFF verificable. No instala proxies ni llama a preparación de archivos. |
| Adaptada | Adaptador por motor/juego que aporte color, profundidad variable y motion vectors fiables al runtime oficial. Preparación reversible con `ExperimentalGameFileTransaction`; no se presupone compatibilidad universal. |

La máquina de estados contempla Analizando, Disponible, Preparando, Activando, Activo, Desactivando y fallo. Solo muestra ON cuando una respuesta posterior al comando identifica PID + inicio + LUID + hash del runtime + API correctos, CreateFeature exitoso, feature ready y aumento de evaluaciones **y** frames procesados. OFF exige confirmación actual del mismo runtime. Evidencia ausente, obsoleta o de otra sesión mantiene OFF. Los fallos o cambios de sesión solicitan restauración; una restauración pendiente debe conservar su journal para recuperación.

El contrato de descarga exige origen HTTPS NVIDIA permitido, versión y hash SHA-256 fijados en un catálogo revisado, licencia revisada y firma Authenticode NVIDIA válida. No hay un paquete NR autorizado en el catálogo ni descargas de producción en esta fase. Las pruebas de descarga usan bytes y firmas ficticios explícitos en un entorno aislado.

## Investigación oficial y límite actual

NVIDIA describe soporte RTX 50 Desktop/Laptop y una integración que utiliza información del motor, incluidos motion vectors, mediante Streamline. Esto no proporciona por sí mismo un interruptor externo universal para cualquier juego. Fuente: [anuncio oficial](https://www.nvidia.com/en-us/geforce/news/dlss-5-3d-guided-neural-rendering/).

Se inspeccionaron los árboles públicos [NVIDIA/DLSS](https://github.com/NVIDIA/DLSS) y [NVIDIA-RTX/Streamline](https://github.com/NVIDIA-RTX/Streamline), además del directorio central del ZIP oficial Streamline v2.14.1 mediante lecturas HTTP Range. En esos materiales no se encontró un plugin/header/guía NR que permita implementar y verificar esta ruta. No se descargó el SDK completo ni se afirmó verificar el hash del ZIP completo. Las versiones y nombres inspeccionados están en `artifacts/dlss5-rtx50/official-sources.json` y `official-sdk-directory.json`. Arquitecturas y consulta NVML: [documentación oficial](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html).

**Pendiente de software, antes de la prueba física:** acceso al SDK/plugin/runtime NR oficial y sus requisitos de driver/licencia; puente ON/OFF y telemetría para juegos nativos; o consumer/adaptador revisado para juegos sin NR nativo. Feeder/RenoDX/OptiScaler no se incluyen ni se consideran automáticamente compatibles. No se reutiliza un runtime comunitario RTX 40 para resolver estas carencias.

## Investigación anterior conservada

- YAZS: el prototipo llegó a crear/evaluar frames en RTX 4070 con runtime comunitario; resultado histórico, excluido de producción.
- RDR2: DX12 experimental terminó en CreateFeature 0xC0000005; archivos originales y Vulkan fueron restaurados. Evidencia en `artifacts/dlss5-rdr2/RESULTADO.md` y `restoration.json`.
- `ExperimentalDlss5Prototype.cs` permanece en el repositorio, excluido de compilación de la aplicación y enlazado únicamente a las pruebas históricas. Se retiraron su preparación automática, su entorno de lanzamiento y su activación desde Control Center/OSD.
- Se conserva sin cambios `ExperimentalGameFileTransaction`. `LegacyDlss5Recovery` solo recupera transacciones anteriores comprobando identidad/hashes y preservando journals cuando existe juego activo o cambios desconocidos. No prepara ni descarga componentes.

## Procedimiento futuro con RTX 50

Requisito previo de desarrollo: registrar y validar un backend oficial real. Hasta entonces estos pasos **no** pueden ejecutar NR.

1. Copiar/ejecutar la Release de prueba, sin instalar ni configurar componentes manualmente.
2. Lanzar un juego compatible desde SYNCORE; resolver su proceso final y renderer.
3. Abrir el Control Center existente con Guide.
4. Pulsar DLSS 5 ON; el backend preparará automáticamente lo necesario y solo confirmará ON con evidencia real.

La auditoría automática escribe `%LOCALAPPDATA%\SynCore\Logs\dlss5-capability.jsonl`: GPU/driver, sesión/executable/PID, ruta/hash/API, CreateFeature/ready/evaluaciones/frames y estados. Reutiliza las muestras recientes del OSD de la misma sesión para FPS/frametime/GPU/temperatura/VRAM cuando estén disponibles; ausencia de métrica queda null, sin estimaciones. La integración futura debe mantener el journal persistente de transacciones, confirmar OFF→ON→OFF y registrar/restaurar al terminar, verificando hashes y retirando únicamente los archivos propios añadidos.

Requieren RTX 50 física y backend real: ejecución NR, procedencia/carga efectiva del runtime, guías de profundidad/movimiento, calidad/estabilidad temporal, coste de GPU/frame pacing, ON/OFF real y recuperación del adaptador oficial tras reinicio. Las fixtures RTX 5070/5080/5090 no acreditan ninguna de estas propiedades.

## Verificación realizada

- 51 pruebas focalizadas pasan: familias/arquitecturas, renderer por PID en equipo híbrido simulado, rechazo RTX 40 pese a flags antiguos, transiciones simuladas 5070/5080/5090 por los mismos comandos de Control Center, ruta nativa sin proxies, rechazo de evidencia incorrecta y de respuesta OFF anterior al comando, telemetría por sesión, descarga/hash/firma aislados, rollback y recuperación con archivos temporales reales.
- Regresiones existentes de Control Center/acordeón/navegación, sesión de overlay y gestos Guide incluidas. Vista WPF renderizada y navegada a escala 1080p y 4K: texto visible, toggle incompatible deshabilitado, estados OFF/ON simulados.
- Prueba opt-in adicional con hardware real: DXGI/NVML identifica la RTX 4070 Laptop/Ada/617.14 y el servicio la rechaza. `tests/live-rtx4070.trx` y `live-hardware.json`.
- Release self-contained win-x64 compilada mediante el procedimiento de publicación a carpeta. Advertencia CS4014 preexistente en MainWindow; sin errores de compilación.
- Helper protegido actualizado con copia recuperable: únicamente cambia `Client\SynCore.ControllerVirtualization.dll`, por la vista compartida de DLSS. Broker Running y hashes comprobados. Sin cambios de Guide, SDL/GameInput, HidHide, aislamiento ni drivers.
- La navegación con mando físico y el overlay sobre un juego de esta Release deben confirmarse por el usuario; no se lanzó ni modificó ningún juego en esta fase. No se afirma NR real ni persistencia/reinicio de un backend aún inexistente.

## Archivos de esta fase

| Archivo | Cambio |
| --- | --- |
| `src/SynCore.App/Services/Dlss5Capabilities.cs` | Política de familia, arquitectura, renderer e identidad. |
| `src/SynCore.App/Services/WindowsDlss5HardwareProbe.cs` | DXGI/NVML/PDH de solo lectura. |
| `src/SynCore.App/Services/Dlss5Service.cs` | Contratos nativo/adaptado, estados, evidencia, rollback y auditoría. |
| `src/SynCore.App/Services/OfficialDlss5PackageStore.cs` | Descarga futura con origen/hash/firma/licencia revisados. |
| `src/SynCore.App/Services/LegacyDlss5Recovery.cs` | Recuperación de preparaciones históricas sin activación. |
| `src/SynCore.App/App.xaml.cs` | Inicialización y recuperación; lanzamiento sin entorno experimental. |
| `src/SynCore.App/MainViewModel.cs` | Retirar preparación antigua; observar PID final de la sesión. |
| `src/SynCore.App/Services/ControlCenterQuickCoordinator.cs` | Comandos/estado del servicio nuevo y telemetría compartida. |
| `src/SynCore.App/ControlCenterView.xaml.cs` | Estado limpio y toggle deshabilitado sin mensajes técnicos. |
| `src/SynCore.App/OsdOverlayWindow.xaml.cs` | ON solo según confirmación del nuevo servicio. |
| `src/SynCore.App/SynCore.App.csproj` | Prototipo histórico excluido de producción. |
| `tests/SynCore.Infrastructure.Tests/SynCore.Infrastructure.Tests.csproj` | Enlace del prototipo únicamente para investigación/tests. |
| `tests/SynCore.Infrastructure.Tests/Dlss5OfficialCapabilityTests.cs` | Casos simulados y detección física opt-in. |
| `tests/SynCore.Infrastructure.Tests/LegacyDlss5RecoveryTests.cs` | Recuperación íntegra/cambios desconocidos. |
| `docs/DLSS5_RTX50.md` | Alcance, limitaciones, pruebas y validación futura. |

Artefactos de entrega/evidencia: `artifacts/dlss5-rtx50/`, Release `artifacts/test-release-20261004-dlss5-rtx50/`. No se revirtieron cambios anteriores ajenos a esta fase.
