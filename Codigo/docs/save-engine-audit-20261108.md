# Auditoría del motor de partidas — 8 de noviembre de 2026

Referencia binaria inicial: release publicada **2.2.5**. Se ejecutaron regresiones sintéticas contra sus DLL de `artifacts/publication-2.2.5-20261107/payload`, verificadas por SHA-256 contra `fresh-app`. Los hashes quedan en `artifacts/save-engine-audit-20261108/release-binaries.json`. No se ejecutaron el instalador ni la aplicación habitual, ni se modificaron partidas reales o Google Drive.

Candidata señalada posteriormente por el usuario: **`artifacts/test-release-20261108-cloud-issues/SynCore.exe`**. La referencia binaria inicial no era esta candidata. Se contrastó después directamente su motor, verificando sus binarios contra `INTEGRIDAD.json` y ejecutando las mismas 28 regresiones sintéticas: **25 fallos y 3 casos correctos**. Los 24 fallos de la publicada también se reproducen aquí; el adicional corresponde a la preparación offline con historial dañado, ya corregida en el árbol local. `SynCore.Core.dll` coincide con la publicada, mientras que `SynCore.dll` y `SynCore.Infrastructure.dll` difieren. Evidencia: `candidate-20261108-binaries.json` y `candidate-20261108-reproduction.trx` en el directorio de auditoría. La candidata original permanece intacta y todavía no incorpora las correcciones de esta auditoría.

El inventario de publicación coincidía inicialmente con 31 de los 32 archivos de saves/cloud contrastados. `ResilientCloudEngine.cs` ya contenía cambios locales posteriores a la publicación; se conservaron. Las correcciones se aplican al árbol actual, sin cambiar versión, instalador o publicación.

## Fallos corregidos

| Caso | Comportamiento corregido |
| --- | --- |
| Journal de promoción truncado o desaparecido | Recuperación desde `.previous`, con comprobación de identidad, rutas y bytes; un journal irrecuperable bloquea solo su partida y conserva sus variantes. |
| Journal de otra sesión, operación, juego o dispositivo | Rechazo de identidades cruzadas antes de reconciliar estados o aplicar una restauración. |
| Rutas del journal solapadas | Se impide que la limpieza alcance la partida activa, una copia previa o rutas ajenas a la promoción. |
| Cierre entre limpieza del download y retirada del journal | Se recupera desde el paquete durable o desde el historial exacto verificado. |
| Current remoto incoherente tras una descarga interrumpida | No se anuncia sincronización correcta ni se sustituye la partida local. |
| Manifiestos malformados, tamaños inválidos y entradas ZIP inconsistentes | Se clasifican como corrupción recuperable; se evita que excepciones inesperadas impidan la recuperación desde una copia exacta. |
| Caché local dañada | Se retira su marca de verificación y se descarga y valida el paquete remoto exacto antes de reemplazarla; se conservan los bytes rechazados. Un reemplazo remoto inválido no altera la evidencia local ni permite anunciar sincronización completa. |
| Versiones restauradas con `ContentCommitId` | Se conserva la identidad del contenido y el commit de restauración para permitir reconciliación y arranque local posteriores. |
| Copia histórica dañada al preparar una sesión offline | Se intenta recuperar desde fuentes exactas disponibles; sin ellas se conserva la partida y se devuelve un resultado controlado. |
| Snapshot de partida desconocida parcial, antiguo o bloqueado | Solo se reutiliza si coincide con la partida actual; se crea otra copia y se verifica antes de anunciar protección. |
| Journal de reintentos dañado o bloqueado | Copia durable del presupuesto de reintentos, recuperación desde ella y aislamiento de la clave si ambas copias son ilegibles. |
| Reparaciones concurrentes | Exclusión por reparación entre instancias para evitar escrituras simultáneas del mismo journal. |
| Error o cancelación al inicializar un lock | Cierre garantizado del handle y eliminación por su propietario; la retirada de locks obsoletos tampoco borra un lock adquirido posteriormente. |

## Validación

- Binarios publicados 2.2.5: **24 fallos y 4 casos correctos** en 28 escenarios dirigidos. Son variantes de los fallos de la tabla, no 24 defectos independientes.
- Candidata `test-release-20261108-cloud-issues`: **25 fallos y 3 casos correctos** en las mismas 28 regresiones; todos corresponden a casos ya corregidos y cubiertos por la validación del árbol local.
- Baseline del árbol local: **103 correctos y 1 fallo**; el fallo de preparación offline quedó corregido.
- Regresión dirigida final: **129 correctos, 0 fallos**; incluye el presupuesto conservador de journals antiguos.
- Se añadieron **67 casos de regresión**: 62 en seis clases nuevas y 5 en la clase del verificador Current.
- Regresión Core de saves/cloud: **12 correctos, 0 fallos**.
- Primera regresión amplia: **777 correctos y 1 fallo**; detectó una incompatibilidad de selección del presupuesto legacy, corregida y cubierta por cuatro casos nuevos.
- Regresión amplia final: **788 correctos, 0 fallos, 0 omitidos**, con compilación Release correcta. Evidencia: `artifacts/save-engine-audit-20261108/save-cloud-final.trx`.

Se prueban interrupciones de publicación y restauración, reintentos, corrupción, identidades cruzadas, acceso exclusivo a archivos, concurrencia y conservación de bytes. La suite utiliza directorios temporales y almacenamiento remoto simulado. Las pruebas de Drive real quedan fuera de esta auditoría.

## Límites de recuperación automática

Las fuentes ambiguas, la falta de una copia exacta verificable, la pérdida de ambas copias de un journal de intención o la revocación de permisos siguen deteniendo la acción correspondiente. No se elige una variante ni se reinicia un presupuesto desconocido silenciosamente. La recreación de un paquete remoto desaparecido sin objetivo físico verificable conserva el bloqueo existente; no se introduce una escritura remota sin garantías del proveedor.

## Candidata integrada

Se generó **`artifacts/test-release-20261108-cloud-issues-save-audit/SynCore.exe`** a partir de una copia íntegra de la candidata indicada por el usuario. Solo se sustituyó **`SynCore.Infrastructure.dll`** por el motor auditado: se conservaron por SHA-256 **2.497 archivos**, incluida la DLL original de la aplicación, su interfaz, ejecutable, runtime, dependencias, helper y broker. La candidata de origen permanece intacta.

Se probaron las DLL tomadas de este paquete combinado, con la aplicación original de `cloud-issues` y la infraestructura nueva: **149 pruebas correctas, 0 fallos, 0 omitidas** (129 de recuperación/motor y 20 de la interfaz). Evidencia: `artifacts/save-engine-audit-20261108/combined-candidate.trx`. La compilación del motor terminó con 0 errores y 0 advertencias. La procedencia y el manifiesto de integridad de la candidata se regeneraron.

Pendiente comprobar la candidata en dos equipos con Drive real. No se instaló sobre la aplicación habitual ni se publicó una release oficial.

## Archivos modificados

Motor:

- `src/SynCore.Infrastructure/CloudCurrentVerificationService.cs`
- `src/SynCore.Infrastructure/CloudRepairRetryJournal.cs`
- `src/SynCore.Infrastructure/DurableCloudJournalStore.cs`
- `src/SynCore.Infrastructure/RecoverableCorruptionAutoRepair.cs`
- `src/SynCore.Infrastructure/ResilientCloudEngine.cs`
- `src/SynCore.Infrastructure/SafeRemoteSaveRecoveryService.cs`
- `src/SynCore.Infrastructure/SavePackageCodec.cs`

Pruebas:

- `tests/SynCore.Infrastructure.Tests/CloudCurrentVerificationTests.cs`
- `tests/SynCore.Infrastructure.Tests/CloudLockRecoveryAuditTests.cs`
- `tests/SynCore.Infrastructure.Tests/CloudRepairJournalSafetyTests.cs`
- `tests/SynCore.Infrastructure.Tests/DurableLocalApplyRecoveryTests.cs`
- `tests/SynCore.Infrastructure.Tests/SaveEngineRecoveryAuditTests.cs`
- `tests/SynCore.Infrastructure.Tests/SavePackageCorruptionRecoveryTests.cs`
- `tests/SynCore.Infrastructure.Tests/UnknownLocalPreservationSafetyTests.cs`

Informe: `docs/save-engine-audit-20261108.md`. Evidencias de ejecución: `artifacts/save-engine-audit-20261108/`.
