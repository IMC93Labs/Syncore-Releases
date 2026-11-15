# Ruta oficial DLSS 5: conclusión B

Revisión: 4 de octubre de 2026. Base: `artifacts/test-release-20261004-dlss5-rtx50/SynCore.exe`.

## Bloqueo concreto

No se dispone de un paquete NR oficial autorizado con interfaz de integración documentada. Una RTX 50 física no resolvería por sí sola esta ausencia. Conforme al criterio B solicitado, se detiene la implementación; no se añaden backends ficticios, adaptadores vacíos ni simulaciones para sustituir ese componente.

### Evidencia comprobada de nuevo

- [Streamline 2.14.1](https://github.com/NVIDIA-RTX/Streamline) sigue siendo la última release pública consultada. Commit `2122257e0fce486f91b385aa63b9a09b0a34b363`.
- El [changelog](https://github.com/NVIDIA-RTX/Streamline/blob/main/changelog.txt) menciona `sl.dlss_nr`; `include/sl_core_types.h` declara `kFeatureDLSS_NR = 1004`. Es una declaración de feature, no la implementación ni su contrato.
- El árbol completo, sin truncamiento, ofrece `sl_dlss.h`, `sl_dlss_d.h` y `sl_dlss_g.h`; no contiene header, código o guía específicos NR. El árbol público [NVIDIA/DLSS](https://github.com/NVIDIA/DLSS), commit `374959484e79a640feaba44c93ac8cfb0a03f5b5`, tampoco aporta esa integración.
- Se volvió a inspeccionar el directorio central del ZIP oficial x64 mediante HTTP Range: no contiene `sl.dlss_nr.dll`, `nvngx_dlssnr.dll`, header o guía NR. No se descargaron binarios, ni se afirma verificar el SHA-256 completo del ZIP.
- El [portal oficial](https://developer.nvidia.com/rtx/dlss) ofrece plugins SR/RR/FG y DLSS 4.5 para Unreal; no proporciona allí el paquete específico solicitado. Las preguntas del foro sobre acceso no constituyen autorización ni documentación de NVIDIA.

Evidencias guardadas en `artifacts/dlss5-official-backend-review/public-sdk-evidence.json` y `official-sdk-directory.json`.

## Qué está definido y qué falta

| Elemento | Resultado |
| --- | --- |
| Backend principal | Candidato: integración oficial Streamline `sl.dlss_nr`. No registrado en producción porque falta el paquete autorizado y su contrato. |
| Carga general | Streamline documenta inicialización, dispositivo, requisitos por adaptador y evaluación dentro del renderer. Esto no proporciona los parámetros NR específicos. |
| CreateFeature / Evaluate / Dispatch NR | ABI, opciones, tipos de recursos, formatos, sincronización y semántica de resultado no disponibles en los materiales oficiales revisados. No se adopta el identificador NGX 18 ni parámetros reconstruidos del prototipo comunitario. |
| Entradas | NVIDIA describe frame del motor y motion vectors. Los requisitos NR precisos para depth, matrices/cámara, exposición, escalas y máscaras deben obtenerse de su contrato oficial; no se infieren de SR/RR. |
| Juego nativo | Requiere una vía soportada por ese juego para consultar capacidad, activar/desactivar y confirmar frames. No existe un control externo universal verificado. No debe reemplazar DLLs. |
| Juego no nativo | Requiere adaptación dentro del renderer con acceso a sus recursos y command queue. Capturar la ventana desde SYNCORE no demuestra entradas válidas. No se selecciona Feeder/RenoDX/OptiScaler como backend de producción sin contrato oficial y validación. |
| Componentes / licencia | SR/RR/FG descargables no sustituyen NR. Firma NVIDIA y hash no acreditan por sí solos permiso de redistribución NR. Falta identificar el paquete, versión, driver y licencia aplicables, incluidos modelos y registro de aplicación si se requieren. |

La arquitectura existente mantiene capacidad real por proceso, contratos nativo/adaptado, catálogo cerrado, estados/evidencia estrictos, almacén de paquetes con hash/firma y transacciones de recuperación. Aún no contiene una implementación real de `Dlss5OfficialBackend` ni de adaptadores de juego NR. No se fabrica esa capa mientras su API imprescindible siga ausente.

## Regresión y alcance de esta fase

La instancia real de la Release actual sigue ejecutándose y publica RTX 4070 Laptop / Ada / driver 617.14 como «No disponible en esta GPU», sin backend ni procesamiento. Se pidió al usuario la regresión física de Guide, apertura/cierre, navegación, audio, OSD y rendimiento; a fecha de redacción esa confirmación sigue pendiente. No se presenta la prueba previa de 51 casos como una nueva validación física.

No se modificaron código de aplicación, helper protegido, juegos, datos o preferencias en esta fase. No se generó otra Release: no hay una integración nueva que probar. Las simulaciones anteriores prueban contratos y rollback; no prueban NR real.

## Acción mínima para continuar

Obtener de NVIDIA el paquete oficial NR y la documentación de integración y distribución aplicables a SYNCORE: plugin/runtime/modelos, headers, ejemplo Create/Evaluate, requisitos de recursos/driver/API y mecanismo de estado. Después elegir un juego con integración soportada o un adaptador concreto, implementar contra ese contrato y validar con una RTX 50 real.

Hasta entonces no puede prometerse que el primer test con RTX 5070 consista únicamente en pulsar ON. Una vez disponible el software, siguen pendientes en hardware físico CreateFeature, feature válida, depth/motion reales, evaluaciones/frames, transiciones OFF→ON→OFF, calidad, rendimiento y liberación/restauración.
