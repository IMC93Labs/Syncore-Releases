# DLSS5: revisión de viabilidad y calidad — 31/10/2026

## Conclusión
No hay evidencia de una solución universal que garantice Neural Rendering correcto y una mejora notable en todos los juegos. No se modifica producción ni se instala otra herramienta. Se recomienda conservar la orquestación, backups, Restore y verificaciones existentes, y revisar los componentes gráficos por ruta antes de ampliar compatibilidad.

## Estado local comprobado
- Swapper integrado: 2.2.9, commit 9fb0b7c3563d350aa46eaa01d3e5ca4cbab4a7cb; Feeder 1.17.0; consumer RenoDX 6.5.3.
- El bridge nativo y live-control.js aceptan únicamente ese consumer/protocolo. Actualizar archivos sueltos no es una integración compatible.
- GPU consultada en Windows: RTX 4070 Laptop, controlador 32.0.16.1742. No se han leído perfiles ni cambiado drivers.
- YAZS: las evidencias del 04/10 documentan creación/evaluación NR pero profundidad plana en las muestras y validación visual insuficiente. Son evidencias históricas: existen correcciones posteriores unity-depth; no se atribuye automáticamente el mismo defecto al código actual.
- Metal Gear: VALIDACION.md del 12/10 acredita dos ciclos Native DX12, readback y evaluaciones; indica explícitamente que no demuestra composición visual final. Restore funcional verificado; los diagnósticos CrashReportClient se tratan aparte y no se reabren.

## Fuentes actuales revisadas
- NVIDIA describe integración dentro del renderer, entradas del motor y compatibilidad oficial RTX50; no ofrece un interruptor externo universal: https://www.nvidia.com/en-eu/geforce/news/dlss-5-3d-guided-neural-rendering/
- Streamline público: latest v2.14.16. Inventario REST de include/docs de ese tag: sl_dlss.h, sl_dlss_d.h, sl_dlss_g.h; no aparece header NR específico. La mención sl.dlss_nr del changelog no proporciona por sí sola el contrato NR: https://github.com/NVIDIA-RTX/Streamline/releases/tag/v2.14.16
- El repositorio original https://github.com/rakanki911/DLSS5-Swapper devuelve 404 en la consulta web. No se sustituyen fuentes automáticamente ni se deduce la causa del 404.
- Feeder 1.19.0, commit 3c09eab, publicado 11/10: mejoras de diagnóstico de profundidad/MSAA; el README describe selección de profundidad de escena y advierte que los runtimes citados en su release no proporcionan NR en RTX40. Esto no invalida retrospectivamente las evaluaciones medidas con el payload local diferente: https://github.com/jlrouzies-fr/DLSS5-Feeder/releases/tag/v1.19.0
- DLSS5 Enabler y DLSS5 Master son gestores comunitarios de rutas, no una garantía de procesamiento universal. El primero documenta una ruta OptiScaler NR específica de un fork V4 para juegos con DLSS nativo DX11/DX12; no debe confundirse con el repositorio general OptiScaler ni darse por validada aquí: https://github.com/al4xdev/dlss5-enabler y https://github.com/liongooder/DLSS-5-Master

## Decisión técnica y siguiente validación mínima
1. No sustituir el gestor entero: se perderían contratos propios ya validados sin demostrar una mejora gráfica.
2. Comprobar primero la ruta Native DX12 existente en una escena repetible: OFF/ON, entradas válidas, textura de salida NR, composición y presentación final, captura comparable y coste FPS/frametime. Una evaluación exitosa o un checkbox no bastan.
3. Revisar Feeder en DX11 por separado, usando las correcciones de profundidad ya presentes; solo ensayar 1.19.0 en staging si su contrato y consumer son compatibles. No desactivar verificaciones para aceptar otra versión.
4. La ruta Vulkan requiere su propia prueba; no se deduce compatibilidad de DX11/DX12. Juegos protegidos o con entradas inaccesibles no se fuerzan.
5. RTX40 permanece experimental. No descargar DLLs modificadas desde fuentes no revisadas ni inferir soporte oficial de las pruebas comunitarias.

Aceptación por juego: salida visual inequívoca OFF/ON en misma escena, estabilidad temporal/HUD, rendimiento medido y aceptable, dos ciclos, Restore y hashes. Si no mejora, conservar OFF y clasificar la limitación. La valoración visual requiere la participación del usuario; no hay pruebas físicas nuevas en esta revisión.

## Pruebas ejecutadas
109 C# DLSS correctas, 0 fallos; 27 Node correctas, 0 fallos. Logs: artifacts/dlss5-review-20261031-tests.log y artifacts/dlss5-review-20261031-node.log. Las pruebas usan fixtures/entornos temporales y no demuestran mejora visual en juegos reales. Sin cambios de producción ni Release nueva.


## Ampliación: comprobación del flujo incorporado

Solicitud posterior: verificar el flujo para todos los juegos/motores, incluyendo herramientas de un clic y recuperación de FPS.

Se añadieron nueve pruebas que pasan por el scanner real y la frontera real de capacidades de engine.js, usando PE ficticios no ejecutables y directorios temporales. No se simula compatibilidad habilitando rutas rechazadas.

| API / arquitectura | Ruta heredada disponible | Control automático incorporado en SYNCORE |
| --- | --- | --- |
| DX11 x64 | Feeder; OptiScaler con DLSS; RenoDX multipass | Feeder sí, no equivale a calidad validada |
| DX12 x64 | Native/Feeder; OptiScaler con DLSS; RenoDX multipass | Native/Feeder sí, no equivale a presentación validada |
| Vulkan x64 | Feeder; OptiScaler cuando corresponde | No: frontera de producción lo rechaza |
| OpenGL x64 | Feeder | No |
| DX9 x64 | Feeder/RenoDX | No |
| DX11/DX12 x86 | Feeder con host64 en upstream | No: bridge SYNCORE solo x64 |
| DX10 / desconocida | No ruta confirmada | No |

Los motores no constituyen una garantía de compatibilidad: Unity y Unreal pueden usar varias APIs, renderizadores, versiones de Streamline o recursos diferentes. El scanner tiene evidencia general para Unity y resolución de renderizadores; eso no convierte todos los juegos de un motor en compatibles. La profundidad preservada de Unity no debe aplicarse por conjetura a otros motores.

Bloqueo de ampliación: el instalador heredado conoce más rutas de las que el adaptador RuntimeAdapter puede controlar/verificar. OptiScaler y RenoDX multipass carecen aquí del canal vivo revisado. Actualizar el consumer 6.5.3 a un 8.x rompe la identidad/ABI aceptada por control.cpp/live-control.js; no se resuelve alterando los números o desactivando hashes. Requiere adaptar y validar el control de ese consumer concreto y su salida renderizada.

Herramientas actuales: DLSS5oneclick documenta selección automática Native/Feeder y fallback entre consumers. Describe 8.x con puente DX11 integrado y NR antes del escalado para reducir coste, pero también recoge rutas sin validación de juego, incompatibilidades y componentes cerrados. No se ejecutó ni se instaló. Fuente: https://github.com/faisalkindi/DLSS5oneclick . DLSS5 Master documenta múltiples rutas e informes works/partly/broken; su botón de un clic no constituye prueba universal: https://github.com/liongooder/DLSS-5-Master .

FPS: NVIDIA Smooth Motion soporta RTX40/50 en títulos compatibles DX11/DX12/Vulkan y genera un frame intermedio. No mejora las guías NR ni garantiza menor latencia; su combinación con el payload local no está medida: https://nvidia.custhelp.com/app/answers/detail/a_id/5621/~/enabling-smooth-motion-in-nvidia-app . Dynamic MFG es otra opción con requisitos propios de GPU/juego; su configuración oficial se realiza en NVIDIA App: https://nvidia.custhelp.com/app/answers/detail/a_id/5825/kw/displays/related/1 . No se modificaron perfiles NVIDIA, drivers ni juegos.

Pruebas: tests/route-coverage.test.js, 9/9. Batería Node completa de los archivos *.test.js: 55/55, cero fallos. Evidencia artifacts/dlss5-route-coverage-20261031.log y artifacts/dlss5-route-full-node-20261031.log. No hay nueva prueba física ni Release. Conclusión: NO APTO para afirmar «todos los juegos, integrado y funcional». El siguiente avance demostrable requiere primero validar salida NR de Native DX12 existente en escena repetible y después revisar la actualización del consumer en staging, con contrato de control compatible y rollback. No se da por completada esa implementación pendiente.


## Implementación incremental autorizada: OpenGL y DX9 x64

Cambios de producción acotados:
- engine.js incorpora OpenGL x64 y DirectX9 x64 a la misma preparación/bridge/lectura verificada de Feeder. DX9 usa la traducción dgVoodoo ya existente; OpenGL usa el proxy opengl32.dll de ReShade existente. No se añade un renderer ni proveedor NR propio.
- Dlss5SwapperRuntimeAdapter.cs reconoce las APIs y amplía su diagnóstico. Conserva hashes, protocolo, identidad de sesión, confirmación de procesamiento y rollback por activación no verificada.
- Native/Feeder DX11/DX12 permanecen con sus contratos anteriores. Anti-cheat, x86, DX10, APIs desconocidas y Vulkan permanecen bloqueados para preparación automática.

Pruebas nuevas: extended-feeder.test.js verifica ambas rutas, OFF inicial, ON/OFF con readback simulado (sin afirmar NR activo), reutilización, Restore preservando ficheros ajenos y rollback al fallar setup. fixture.js permite reproducir estas APIs con PE inertes; route-coverage.test.js refleja la ampliación.

Prueba con componentes reales: tests/extended-real-sandbox.js usa únicamente directorios nuevos bajo artifacts/dlss5-extended-20261031, verifica inventario del payload local contra su recibo y la identidad de archivo de distribución fijada, copia DLLs reales a un ejecutable PE ficticio nunca ejecutado, prepara/reutiliza/restaura. OpenGL y DX9 completados; hashes originales idénticos. Solo lectura sobre la caché de componentes; dependencias nuevas descargadas al staging. Sin lecturas/escrituras de partidas o Drive, sin registros Vulkan ni ejecución de juegos/DLLs. Resultados: opengl-01/result.json y dx9-01/result.json; logs artifacts/dlss5-opengl-real-sandbox-20261031.log y artifacts/dlss5-dx9-real-sandbox-20261031.log.

Validación final: 109 pruebas C# DLSS correctas y 59 Node correctas. No valida todavía fluidez, guías, salida visual ni coste NR en juegos OpenGL/DX9. No se ha generado ni publicado una Release ni actualizado el helper instalado.

Pendientes concretos, sin falsear cobertura:
- Vulkan: el código heredado registra una capa ReShade compartida en HKCU; debe garantizarse reversión conjunta de registro/propiedad compartida y transacción del juego antes de habilitarla automáticamente. No basta con añadir Vulkan al filtro de APIs.
- x86: consumer y bridge son x64 y se cargan en host64. La autenticación actual exige PID/executable del juego; necesita un enlace verificado entre ambas sesiones y cobertura ante cierre/reinicio del helper. No se relaja esa identidad.
- OptiScaler/multipass: canal ON/OFF/readback no revisado; no se implementa mediante teclas o cambios de INI sin confirmación.
- Fuentes: la distribución Swapper fijada depende de una URL que devuelve 404. Este equipo conserva su archivo/caché, pero una instalación nueva no queda resuelta con ello. Debe reemplazarse la adquisición por componentes con procedencia y hashes revisados antes de distribuir una ampliación general.
- REST de RHI consultado el 31/10 lista ahora consumer 10.8.0 y runtimes 310.9.16. No se confunde documentación de un gestor que menciona 8.x con compatibilidad de ese nuevo binario ni se actualiza el consumer fijado sin adaptar su contrato.

Estado: ampliación de software OpenGL/DX9 implementada y despliegue aislado validado; NR físico de esas rutas pendiente. Compatibilidad universal NO demostrada y conjunto aún no listo para declararse completo.
