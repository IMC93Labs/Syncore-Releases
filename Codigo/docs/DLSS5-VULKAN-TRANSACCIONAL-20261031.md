# NR: ruta Vulkan transaccional — 2026-10-31

## Implementación

- Preparación Feeder Vulkan x64 integrada en el backend existente, marcada experimental incluso en RTX50.
- Registro compartido de ReShade limitado a valores propios en HKCU. Se consultan HKCU/HKLM para detectar instalaciones ajenas, sin modificarlas.
- Journal de recursos externos con recuperación tras interrupción, propiedad compartida entre juegos y restauración idempotente. La caché verificada permanece; la última restauración retira solamente el registro propio.
- Exclusión entre procesos mediante mutex de Windows mantenido por un proceso temporal, sin elevación ni servicio nuevo.
- Journal con recursos externos usa esquema 2; se conserva lectura del esquema 1 de archivos. Backend adaptador 5: se rechazan backends opcionales antiguos para evitar recuperar este journal con código incompatible.
- Reintento acotado del reemplazo atómico del journal ante EPERM/EACCES/EBUSY en Windows (20/40/80 ms). Nunca se elimina el destino para forzar la escritura. Un error persistente conserva evidencia y rollback.

## Evidencia

- 112 pruebas C# DLSS5 correctas: `artifacts/dlss5-vulkan-20261031-core-final.log`.
- 90 pruebas Node correctas: `artifacts/dlss5-vulkan-20261031-node-final.log`.
- Componentes reales fijados por hash: preparación y Restore correctos, originales verificados: `artifacts/dlss5-vulkan-20261031-real-components-final.log`.
- Registro simulado en las pruebas de instalación/Restore; mutex real de Windows. La consulta real del Registro fue exclusivamente de lectura y no encontró capa activa. No se ejecutó NR ni un juego en esta prueba.
- Un primer ensayo encontró denegación temporal al renombrar el journal. Rollback conservó el estado; repetir Restore funcionó sin cambios de permisos. Se añadieron pruebas de error transitorio y persistente.
- Sin cambios en perfil, partidas, Drive, helper instalado ni permisos permanentes. Sin publicación ni instalador.

## GPU y límites pendientes

- RTX40: runtime comunitario experimental; RTX50: runtime separado firmado. No se habilita soporte para AMD, Intel, RTX20/30 o RTX PRO.
- Solo existe hardware RTX4070 Laptop para pruebas locales. La adquisición/verificación del runtime RTX50 no demuestra funcionamiento físico ni mejor calidad o rendimiento.
- Falta prueba física de composición NR Vulkan y comparación OFF/ON. Preparación y evaluaciones internas no demuestran composición final.
- No se declara compatibilidad universal: quedan Native DX11 con DLSS, x86, control verificado OptiScaler/multipass y casos Vulkan que necesitan extensión/interoperabilidad específica. El lanzador no incorpora automáticamente el entorno del BAT auxiliar de Feeder.
- La elevación del juego y las políticas del cargador Vulkan pueden imponer restricciones adicionales; no se fuerza registro global ni se eluden políticas.
- No se sustituye automáticamente el consumidor privado 6.5.3 por versiones nuevas: su contrato de control debe validarse antes.

## Archivos principales

`tools/Dlss5SwapperBackend/engine.js`, `Package-Backend.ps1`, `upstream/pin.json`, `upstream/src/core/{apply,backend-manager,file-journal,vulkan-layer,vulkan-mutex}.js`, pruebas Node asociadas; servicios App `Dlss5Service`, `Dlss5SwapperBackend`, `Dlss5SwapperBackendUpdater`, `Dlss5SwapperRuntimeAdapter`; pruebas C# de revisión, capacidades, lanzamiento y consolidación.

Conclusión: ruta de despliegue/recuperación Vulkan comprobada en aislamiento; compatibilidad y resultado visual universales NO demostrados. No habilitar declaraciones de compatibilidad física basándose solamente en estas pruebas.
