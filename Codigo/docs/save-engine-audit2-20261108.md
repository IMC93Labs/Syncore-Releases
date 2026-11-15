# Segunda auditoría del motor de partidas — 8 de noviembre de 2026

Base exacta: `artifacts/test-release-20261108-cloud-issues-save-audit`, cuyo motor tiene SHA-256 `161702A40D5516A80A397EFBD945D55A4654A49A7E8E5C80EB2E66A3093E8E9E`. La candidata de origen se conserva intacta. Alcance: motor de partidas, reanudación, autorreparación y seguridad entre PCs; sin cambios de interfaz, versión, instalador o publicación.

## Correcciones

- **Publicación ya consumida por otro PC:** una generación B pendiente se reconoce como completada si Current ya es C descendiente de B. No se retrocede Current ni se declara un conflicto falso. Una generación local D que realmente diverge de C sigue conservándose como conflicto.
- **Respuesta perdida o CAS tras avance de otro equipo:** el motor comprueba el linaje antes de bloquear una operación; si ya se publicó, se reconcilia sin sobreescribir la versión posterior.
- **Paquete durable local perdido o dañado:** se recupera desde una ubicación alternativa, historial o paquete remoto con identidad y hashes exactos. No se reconstruye una generación pendiente a partir de una partida mutable sin evidencia.
- **Metadatos SQLite obsoletos:** el registro del paquete se reconstruye desde sus bytes y manifiesto verificados antes de publicar.
- **Descarga o extracción interrumpidas:** se reconstruyen desde fuentes exactas; se conservan los temporales dañados y la copia anterior. Una copia anterior modificada no se anuncia como verificada ni se promueve silenciosamente.
- **Archivo bloqueado o red temporalmente caída:** la descarga queda reintentable y se reanuda desde el mantenimiento del agente, sin exigir reiniciar. Los bloqueos de compartición no se vuelven terminales por alcanzar seis intentos.
- **Comprobación previa interrumpida:** se recupera también el estado anterior a la descarga. No se sustituye la partida si existe una sesión abierta.
- **Decisiones de conflicto antiguas:** se detienen antes de aplicar archivos si otro PC publicó una versión no revisada. La misma protección se aplica a la reconciliación automática de ramas iguales y a la restauración de versiones anteriores.
- **Nueva corrupción o nueva fuente exacta:** una intención de reparación ya completada o pendiente puede actualizarse ante evidencia distinta de la misma identidad; no se reutiliza un presupuesto terminal de otra revisión ni se reinicia por repetir la misma petición.
- **Diarios de autorreparación:** escritura con vaciado durable y copia `.previous`, recuperación desde esta y validación de la revisión del trabajo. Los dos diarios inválidos se conservan y no inventan una intención.
- **Versiones restauradas que comparten paquete:** las reparaciones comparan la identidad física del contenido y `ContentCommitId`; no exigen que el registro único del paquete tenga el alias lógico de cada commit.
- **Reparación de metadatos de commits:** corregida una clave `gshSchema` duplicada que impedía esa recuperación.

La espera de reintentos también se respeta al invocar directamente una reparación histórica. Se actualizó su prueba con reloj controlado para comprobar tanto la espera como la recuperación posterior, sin esperas reales ni bucles de escritura.

## Validación

Evidencias en `artifacts/save-engine-audit2-20261108/`.

- Matriz de **27 cierres reales del proceso de prueba**: 14 puntos de subida, 9 de descarga/restauración y 4 de escritura de diarios. Cada proceso confirma el checkpoint antes de terminarse; otro proceso verifica la recuperación, los hashes, Current/Previous y la ausencia de operaciones pendientes. **27 correctos, 0 fallos**.
- La primera matriz exploratoria detectó el bloqueo al cortar durante la comprobación previa; la matriz final vuelve a comprobarlo y pasa. Se descartó un checkpoint que no existía en la ruta productiva, evitando contarlo como un cierre probado.
- Candidata base: 45 escenarios dirigidos, **36 con fallos y 9 correctos**. Son variantes de los problemas descritos, no 36 defectos independientes. No hubo errores de carga de ensamblados en esta reproducción.
- Regresión dirigida final: **105 correctos, 0 fallos**. Se añadieron **51 casos nuevos** y se ajustó una prueba existente para comprobar el tiempo de reintento mediante reloj controlado.
- Paquete combinado: **212 correctos, 0 fallos, 0 omitidos**, probando sus DLL exactas (192 de motor y 20 de interfaz).
- Regresión general final: **842 correctos, 0 fallos, 0 omitidos**; evidencia `full-final.trx`.
- Regresión Core: **12 correctos, 0 fallos, 0 omitidos**; evidencia `core-final.trx`.

Todos los datos y remotos son sintéticos. No se inició la aplicación habitual ni se modificaron partidas o Drive reales. Terminar procesos de prueba comprueba la reanudación tras una caída del proceso; no equivale a cortar físicamente la alimentación del equipo.

## Límites conservados

Un avance nuevo e inequívoco de otro equipo no se descarta para reducir avisos. Si existen ramas distintas sin una elección segura, faltan todas las copias verificables o se revocaron permisos, la acción correspondiente se detiene conservando las variantes. La recreación remota sin identidad física verificable mantiene las restricciones del proveedor.

Pendiente validar la candidata resultante en dos PCs con Drive real. No se publica una release oficial en esta tarea.

## Candidata integrada

`artifacts/test-release-20261108-cloud-issues-save-audit2/SynCore.exe`.

Se conserva por hash la aplicación original, su interfaz y sus dependencias. El único binario sustituido respecto de `test-release-20261108-cloud-issues-save-audit` es `SynCore.Infrastructure.dll`; 2.497 archivos de base quedan idénticos. Se regeneran únicamente los documentos de validación, procedencia e integridad del paquete. La candidata anterior y la instalación habitual permanecen intactas.

## Archivos

Motor: `CloudAgentHost.cs`, `CloudPackageAutoRepairBackend.cs`, `CloudRepairRetryJournal.cs`, `DeferredHistoryAuditService.cs`, `GoogleDriveImmutableCloudStore.cs`, `RecoverableCorruptionAutoRepair.cs` y `ResilientCloudEngine.cs`, en `src/SynCore.Infrastructure/`.

Pruebas: `AutoRepairEvidenceRefreshTests.cs`, `DurableQueueReplicaRecoveryTests.cs`, `MultiPcHistoryAliasRecoveryTests.cs`, `MultiPcStaleConflictDecisionTests.cs`, `SavePowerRecoveryAudit2Tests.cs` y `DeferredHistoryProductiveTests.cs`, en `tests/SynCore.Infrastructure.Tests/`; checkpoint verificable en `tools/SynCore.SaveChaosWorker/Program.cs`.

Informe: `docs/save-engine-audit2-20261108.md`. Preparación, integridad, inventarios y resultados de la candidata: directorio de evidencias de esta auditoría.
