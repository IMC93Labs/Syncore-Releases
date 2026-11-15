# Tercera auditoría del motor de partidas — 8 de noviembre de 2026

Base: `artifacts/test-release-20261108-cloud-issues-save-audit2`, motor SHA-256 `DDBA5C9F701F70DF81DDBF209280AAF3A430A980247D7D60E8BBF535DB9FA5CC`. Se conserva la candidata original y su interfaz. Los cambios se limitan al motor, sus pruebas y las evidencias de esta auditoría.

## Correcciones

- **Reanudación de Windows con un juego abierto:** la recuperación comprueba PID, inicio y ejecutable, también en el diario durable. No sella ni publica una sesión cuyo proceso sigue vivo. Si no puede descartar ese proceso con seguridad, conserva la sesión.
- **Lectura antigua de sesiones:** una sesión S1 no puede sustituir `ActiveSessionId` de una sesión S2 iniciada después de la lectura. Las operaciones antiguas verificables pueden continuar por su cola independiente.
- **Sellado local frente a cola remota:** una operación con paquete todavía sin sellar no se marca como durable ni se publica en paralelo. La normalización de operaciones antiguas se hace bajo el bloqueo local, con espera corta para no bloquear otros juegos.
- **Inicio local tras esperar un bloqueo:** se vuelven a comprobar restauraciones, conflictos, rutas y protección antes de crear la sesión.
- **Reintentos simultáneos:** se comprueba otra vez el presupuesto después de adquirir el bloqueo remoto. Un segundo trabajador o un reinicio no puede saltarse la espera persistida. Se conserva la recuperación de operaciones antiguas sustituidas, consultando su estado durable actualizado.
- **Sesión ausente en SQLite:** se reconstruye desde su diario con checksum e identidad verificados. Una sesión ilegible, ausente o de otro juego no bloquea la subida de las demás partidas ni se asocia a una operación ajena.
- **Diario residual de una restauración confirmada:** con metadatos y paquete independiente verificados, se retira solo el diario. No se reaplica una versión anterior sobre el progreso de una sesión posterior. Las promociones sin confirmar esperan mientras el juego está vivo.
- **Autorización recuperada:** una reparación bloqueada por autenticación puede continuar al comprobar un contexto nuevo de autorización. No se reabren por ese motivo los bloqueos por corrupción, permisos locales, fuentes ambiguas o límites de frecuencia. Los diarios antiguos sin evidencia conservan su bloqueo.
- **GC con revisión renovada:** una revisión fuerte nueva del mismo objeto, paquete, carpeta y fecha de archivo reinicia la autorización de retirada y repite las comprobaciones antes de borrar. Un objeto reaparecido tras un borrado registrado no reutiliza esa autorización.
- **Diarios GC malformados:** candidatos nulos, estados inválidos o identidades de archivo incoherentes bloquean DELETE de forma controlada, sin abortar el mantenimiento con una excepción inesperada.

## Límite de seguridad comprobado

Se añadió una prueba del caso de un PC que vuelve después de que un paquete subido sin commit haya pasado por archivo y retirada —32 días y otros 32 en el escenario—. El PC conserva su partida y paquete local exactos, pero la identidad remota ya está retirada.

**Ese caso requiere recuperación revisada.** No se borran las marcas de retirada ni se reintroduce silenciosamente la identidad. El motor ahora detecta la retirada antes de volver a subir bytes o crear un commit remoto. Cambiar automáticamente la identidad exigiría migrar también las generaciones posteriores que la referencian; esa migración no se introduce en este cambio. La prueba comprueba que las copias locales y Current permanecen intactos.

## Validación

Evidencias en `artifacts/save-engine-audit3-20261108/`.

- 38 casos de regresión nuevos. La reproducción contra el motor de la candidata de base registra 21 fallos entre 54 casos; son fallos de pruebas, no 21 defectos independientes.
- Validación final: 81 pruebas dirigidas, 888 de regresión general, 12 de Core y 268 del paquete combinado correctas; cero fallos, abortadas u omitidas. Estas baterías se solapan y sus cifras no se suman.
- Matriz final: 27 terminaciones reales de procesos de prueba correctas, con checkpoint confirmado y recuperación desde otro proceso: 14 de subida, 9 de descarga y 4 de diarios.
- No se modifican partidas reales, Google Drive real ni la instalación habitual. La terminación de procesos no equivale a un corte físico de alimentación.

La candidata `artifacts/test-release-20261108-cloud-issues-save-audit3/SynCore.exe` conserva por hash los 2497 archivos restantes de la base y sustituye únicamente `SynCore.Infrastructure.dll`, además de actualizar los tres documentos de validación e integridad. SHA-256 del motor: `D2DD39631246593D988D36C80E9238227ABB67399F815208334EE15B77369E74`. Los dos casos antiguos opcionales de Drive real incluidos en la selección general no ejecutan su cuerpo remoto sin autorización explícita; no cuentan como validación contra Drive real.

La primera regresión general señaló tres casos de recuperación antigua: se ajustó la comprobación del estado sustituido para mantener su recuperación automática sin saltarse los presupuestos de reintento.

## Archivos

Motor: `src/SynCore.Infrastructure/ResilientCloudEngine.cs`, `RecoverableCorruptionAutoRepair.cs`, `CloudPackageAutoRepairBackend.cs` y `RetentionGcService.cs`.

Pruebas nuevas: `tests/SynCore.Infrastructure.Tests/LiveSessionRecoveryAudit3Tests.cs`, `QueueAndLaunchAudit3Tests.cs`, `ApplySessionRecoveryAudit3Tests.cs`, `AutoRepairAuthorizationAudit3Tests.cs` y `RetiredPendingGenerationAudit3Tests.cs`. Ampliada `RetentionGcProductiveTests.cs`.

Informe: `docs/save-engine-audit3-20261108.md`. Scripts, inventarios y resultados de empaquetado quedan en el directorio de evidencias.

Pendiente: validación de la candidata final en dos PCs con Drive real. No se publica una release oficial.
