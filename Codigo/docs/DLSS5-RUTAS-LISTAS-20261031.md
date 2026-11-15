# NR: candidata de rutas automáticas — 31/10/2026

## Entrega y alcance

`artifacts/test-release-20261031-nr-routes-ready/SynCore.exe`: candidata local autocontenida, sin instalador ni publicación. Ejecución directa usa el perfil habitual; no se ha abierto ese perfil durante esta intervención. No se ha actualizado el helper instalado, broker, SDK de mandos, drivers ni permisos.

Se conservan los componentes auxiliares de la última candidata mediante su inventario aprobado. El ejecutable/DLL principal se compila en Release; el backend incorpora revisión de adaptador 6 y control nativo SHA256 `67342f936a492bf82e060e017417ce0b607e2124c23219dd87e7602b94ba4ee2`. Backends opcionales de revisión 4/5 o con otro hash de control no pueden sustituirlo.

## Rutas implementadas

| API | x64 | x86 |
|---|---|---|
| DX11 | Native mirror con DLSS original x64; Feeder en los demás casos | Feeder + host64 autenticado |
| DX12 | Native/Feeder existentes | No habilitado |
| Vulkan | Native mirror con DLSS original x64; Feeder en los demás casos | Feeder + host64 autenticado |
| OpenGL | Feeder | Feeder + host64 autenticado |
| DX9 | Feeder mediante dgVoodoo | Feeder mediante dgVoodoo + host64 |
| DX10, DX8/DirectDraw, API desconocida | Sin ruta automática habilitada en esta entrega | Sin ruta automática habilitada en esta entrega |

La selección depende de API, arquitectura, originales, integridad, GPU y protecciones, no de una excepción por nombre de juego/motor. Native DX11/Vulkan y las rutas nuevas siguen siendo experimentales. La presencia de una DLL añadida por SYNCORE no se considera prueba de DLSS nativo.

RTX40 continúa experimental y conserva el paquete histórico ya verificado cuando existe; una adquisición independiente usa la variante RTX40 fijada. RTX50 usa adquisición independiente y runtime firmado, incluso si hay un Swapper histórico en caché. Se rechaza seleccionar a ciegas entre RTX40 y RTX50 simultáneas. El soporte físico RTX50 no se ha probado.

OptiScaler y el consumidor multipass directo siguen sin ofrecerse como control automático: no hay aquí un canal ON/OFF/readback revisado para esos binarios. No hacen falta para elegir las otras rutas descritas. Antitrampas detectados, arquitecturas/APIs no implementadas, entradas gráficas insuficientes y conflictos con instalaciones ajenas no se fuerzan. No hay compatibilidad universal garantizada.

## Cambios de funcionamiento

- Native DX11/Vulkan: addon oficial 1.4.12 fijado por hash y licencia MIT, gestionado mediante el journal existente. ReShade Vulkan se registra con rollback compartido; no se instala un proxy DXGI para Vulkan.
- Mirror inicialmente `source=off`, síntesis desactivada, cargador NGX sin modificar (`ngx_loader=1`) y exports del ejecutable excluidos (`skip_exe=2`). ON habilita el transporte y el consumidor mediante su callback; OFF deshabilita el consumidor y solicita bypass. Un cambio de CFG por sí solo nunca confirma NR activo. El bridge externo puede demorar la lectura del CFG en sesiones Vulkan; no se afirma restauración instantánea o identidad visual de todo el pipeline sin probarlo en el juego.
- Vulkan Feeder: plan de lanzamiento con manifiesto/DLL verificados y arquitectura correcta. Se aplica solo al proceso, conservando variables/capas previas y respetando desactivaciones. No se ejecutan BAT ni se escriben variables globales. Si Windows exige UAC, la capa opcional no bloquea el lanzamiento normal; no se promete NR cuando el cargador ignora ese entorno.
- x86: consumidor y control x64 en `host64`; el addon verifica padre, PID, hora de creación, ejecutable, archivo host y addon32 realmente cargado. Solo consulta identidad/módulos; no usa VM_READ, escritura de memoria, privilegio de depuración o permisos nuevos. La sesión del juego y la del transporte permanecen distintas. El consumidor arranca OFF; modo 1 mantiene el transporte sin NR para que el host pueda recibir el control. Tiene coste de transporte incluso estando NR OFF, pendiente de medir en juegos reales. El host se oculta y su ciclo de vida sigue siendo el del Feeder existente.
- El monitor acepta logs del host autenticado y exige entregas `feed32` posteriores a creación/comando, además de evaluaciones NR. No inventa frames a partir de readback o tiempo.
- Copias, interrupción, reinicio, configuración ajena y restauración conservan las protecciones del journal. Variantes NR gestionadas de igual número de versión se actualizan por hash; un original ajeno de igual versión no se sobrescribe para forzar esa variante.

## Evidencia real en aislamiento

En `artifacts/dlss5-native-mirror-20261031`:

- Native DX11: sonda con dos ciclos ON/OFF, componente mirror autenticado y bypass inicial; `mirror-bypass-real.log`. Sin cambios de perfiles NVIDIA.
- x86: `companion-real-03/result.json`: proceso gráfico propio de 32 bits, host64 real, OFF inicial, ON/OFF confirmados, salida normal 0, Restore e integridad del ejecutable. No quedaron procesos de la sonda/host. El ensayo 02 terminó por el límite temporal controlado y también restauró íntegramente. El ensayo 01 conserva el fallo de plazo: callback ON llegó unos 3,26 s después del cambio, superando los 3 s; se usa confirmación acotada de 10 s para companion/mirror, sin añadir pausas al juego.
- Hay creación/evaluación NR en logs de la sonda x86; no se declara calidad visual, equivalencia OFF/ON ni compatibilidad de un juego por ello.
- Preparación/reutilización/Restore con componentes reales, PE inertes nunca ejecutados y Registro simulado: Native Vulkan x64, DX11/OpenGL/Vulkan/DX9 x86, bajo `artifacts/dlss5-independent-20261031/ready-*-02`. Hashes originales preservados. Sin escrituras reales del Registro durante estas pruebas.

Los lectores Vulkan revisan también HKLM de 32 bits en solo lectura; HKCU Software es compartido según [Microsoft](https://learn.microsoft.com/en-us/windows/win32/winprog64/shared-registry-keys). Se distingue la pareja ReShade32/64 de capas duplicadas ajenas y se prueba propiedad compartida entre juegos de ambas arquitecturas. Las restricciones del entorno elevado constan en [Khronos LoaderLayerInterface](https://github.com/KhronosGroup/Vulkan-Loader/blob/main/docs/LoaderLayerInterface.md).

La publicación inicial encontró duplicados LibVLC de la misma ruta normalizada al repetir su target de recopilación. Publicar la compilación Release ya obtenida con `--no-build` evita repetirlo; no se desactivó NETSDK1152 ni se modificó producción para ocultarlo.

## Archivos principales

- App: `App.xaml.cs`; servicios `Dlss5SwapperBackend`, `Dlss5SwapperRuntimeAdapter`, `Dlss5RuntimeMonitor`, nuevo `Dlss5VulkanLaunchEnvironment`.
- Infrastructure: `GameLauncherService.cs`, únicamente entorno opcional y fallback de elevación explícito; los entornos obligatorios conservan su bloqueo anterior.
- Backend: `engine.js`, `payload.js`, `native-mirror.js`, `launch-environment.js`, `live-control.js`, `live-session.js`, núcleo `apply.js`, `backend-manager.js`, `vulkan-layer.js`; control nativo, atestación companion, pin, compilación, paquete y licencias.
- Pruebas: selección de rutas, companion, entorno Vulkan, caché/familia/variantes NR, Native mirror, identidad, monitor, elevación y regresiones previas; sondas bajo `tools/NativeVisualTest` excluidas de la aplicación.

## Punto de prueba

Falta ejecutar juegos reales por API, tanto RTX40 como RTX50, con comparación visual OFF/ON, profundidad/MV/HUD, estabilidad, rendimiento, Control Center y Restore. La sonda y los tests no prueban todos los motores. Las rutas excluidas arriba necesitan trabajo técnico adicional antes de anunciar soporte; esta entrega no las simula ni las presenta operativas. No se han tocado Cloud, partidas, credenciales, bibliotecas ni el perfil habitual.

Validación automatizada final: 128 pruebas C# de DLSS5/elevación y 17 de evidencia/calidad correctas; 119 pruebas Node correctas (frozen-node.log). El backend empaquetado y el fuente tienen el mismo fingerprint y revisión 6; el assembly publicado coincide por SHA256 con la compilación Release y contiene el pin de control correcto.

Native mirror necesita llamadas DLSS reales del juego: si DLSS está desactivado o no emite esas entradas, no se activa síntesis ni se cambian ajustes del juego para aparentar funcionamiento. Esa situación debe verificarse durante las pruebas físicas.
