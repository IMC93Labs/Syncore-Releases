# Validación de Drive real — 9 de noviembre de 2026

Base: `test-release-20261108-final-application-audit`. Candidata corregida: `test-release-20261109-drive-mime-fix`, versión 2.2.5. No se ha instalado ni publicado.

## Corrección

Drive devuelve los paquetes `.gshpack` como `application/x-zip` incluso al declarar `application/octet-stream`. La candidata anterior rechazaba una copia válida durante el read-back. Los bytes, SHA-256, identidad y ubicación de la sonda eran correctos; la protección local se conservó.

Se reconocen únicamente los tipos binarios y ZIP admitidos para este paquete. Se mantienen identidad, padre, tamaño, SHA-256, codec/manifiesto, revisiones fuertes y retención. Un ZIP válido existente no se reescribe ni se duplica. JSON heredado conserva su reparación CAS verificada. Subida y CAS declaran MIME también en los metadatos; esto no elimina la clasificación de contenido que realiza Drive.

Tres archivos de producción: `GoogleDriveServices.cs`, `GoogleDriveCas.cs` y `GoogleDriveImmutableCloudStore.cs`. Cinco archivos de pruebas: se añaden 17 casos, se modela la respuesta ZIP observada y dos fixtures reintentan durante un máximo de un segundo únicamente los bloqueos de compartición al limpiar su base temporal. No se retiran aserciones. La comparación anterior reproduce 11 fallos y 6 controles correctos en los 17 casos nuevos.

## Resultados

| Comprobación | Resultado |
|---|---:|
| Preflight real y barrera de aislamiento | 2/2 |
| Regresión ampliada sobre las DLL corregidas | 1.499/1.499 |
| Casos dirigidos finales | 287/287 |
| Paquete corregido, fixtures finales | 899/899 |
| Core / Legacy | 30/30 y 6/6 |
| Ciclo con Drive real | 15/15 fases |
| Cierre de proceso tras subida real y recuperación en otro proceso | Correcto; salida 87 |

Las selecciones se solapan. La suite ampliada se ejecutó antes del ajuste final de los dobles y la limpieza de fixtures; las pruebas finales dirigidas y del paquete cubren esos cambios, con las mismas DLL de producción. Las revisiones de ensamblados de prueba quedan en `test-runtime-revisions.json`. Los intentos fallidos se conservan y no se presentan como éxitos.

El ciclo real cubre primera subida/read-back, sesión sin cambios, alternancia A/B, cambios externos, offline y reinicio, interrupción después de subir, fallos consecutivos, publicaciones simultáneas, elección explícita de un conflicto ficticio, restauración original y verificación de todos los paquetes. Se conservan ambas ramas concurrentes y el historial original.

El proceso independiente protegió localmente 8 MB en 0.693 s; después de su salida abrupta, otro proceso recuperó la operación en 156.364 s, sin pendientes ni duplicados y con los hashes local/remoto comprobados. Algunos escenarios esperan los plazos del motor: recuperación remota no significa sincronización instantánea.

Se confirma la ausencia de las 7 raíces Cloud y las 3 raíces de metadatos exclusivas de las sondas, incluidos intentos fallidos. Los 831 archivos de credenciales/ajustes y las 30 tablas de datos del perfil habitual permanecen iguales. La tabla de auditoría conserva exactamente sus entradas anteriores y registra 1 nueva entrada operativa `GoogleTokenRefreshed`, coherente con su renovación periódica; no se ha borrado ni alterado. Las credenciales se usan en memoria; no se registran sus valores.

## Procedencia y límites

Solo cambian `SynCore.Infrastructure.dll` y su PDB. App, Core, Legacy y los otros 2.496 archivos de la base se conservan. CIL normaliza identificadores generados y limita los cambios a los dos tipos Drive previstos; no hay nuevas dependencias ni cambios de recursos gestionados. El PDB corresponde a su DLL. Rutas y hashes: `SOURCE-FILES.json`, `candidate-prepared.json` e `INTEGRIDAD.json`.

**Drive fue real; los dos perfiles se ejecutaron en un único PC físico.** El usuario indicó que no había segundo equipo disponible. Los fallos de red se inyectaron en el adaptador, sin desconectar el equipo. El cierre fue de un proceso de prueba; no se apagó Windows ni el hardware. Quedan pendientes dos PC físicos y fallos físicos de red/suspensión/alimentación. No se declara ausencia absoluta de errores ni se publica como estable con esa validación física pendiente.

Documentación de la petición: [subidas a Drive](https://developers.google.com/workspace/drive/api/guides/manage-uploads). La clasificación ZIP descrita procede de las sondas reales guardadas, no de una suposición sobre el servidor.

Evidencia: `artifacts/real-drive-stable-validation-20261109/`.
