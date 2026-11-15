# Diseño de base de datos

Ruta normal: `%LOCALAPPDATA%\GameSyncHub\Data\gamesynchub.db`. Demo: `%LOCALAPPDATA%\GameSyncHub\Demo\Data\gamesynchub.db`.

En v0.3.10 `SyncProfiles.State` formaliza `NotConfigured`, `LocalOnly`, `FirstPushPending`, `Checking`, `NoChanges`, `LocalChanges`, `RemoteChanges`, `PushPending`, `PullPending`, `Uploading`, `Downloading`, `Verifying`, `Synced`, `Offline`, `Conflict`, `RecoveryPending` y `FailedSafe`. La tarjeta se actualiza después de persistir la configuración en SQLite. Al reiniciar, SQLite se contrasta con operaciones incompletas, journal JSON, manifest local, HEAD/manifest remoto y snapshots; el texto de UI nunca es la fuente de verdad.

Migración 1 crea `Games`, `SaveProfiles`, `Devices`, `GameSessions`, `Snapshots`, `Settings`, `FirstRunState`, `SavePathDefinitions`, `AuditEntries` y `SchemaMigrations`. La migración 2 añade `GameInstallations` y `Categories`. La migración 3 amplía `SaveProfiles`; la 4 amplía `GameSessions`. La migración 5 crea `JunctionOperations` con OperationId, juego, perfil, dispositivo, origen, destino, backup, snapshot, estado, fechas, hash de manifiesto, destino del junction, reparse tag, última verificación, fallo y JSON completo; añade índices por perfil/estado y origen/estado.

La migración 5 usa el mismo backup preventivo verificado y transacción que las anteriores. Es idempotente, no elimina operaciones ni perfiles y se ejecuta por separado en Normal y Demo.

La migración 6 crea `SyncProfiles`, `SyncOperations` y `SyncConflicts`. `SyncProfiles` conserva proveedor, ruta remota, estado, hashes base, generaciones y último sync; `SyncOperations` mantiene el journal durable por `OperationId`; `SyncConflicts` conserva los manifests base/local/remoto y su resolución. Los snapshots de sincronización reutilizan `Snapshots` y su JSON amplía perfil, sesión, dispositivo, motivo, esquema y hash base.

La migración 6 es transaccional e idempotente. Antes de aplicarla a una base v0.3.2 se crea y verifica un backup en `Backups/PreMigration`; un fallo impide toda escritura. Normal y Demo migran bases separadas y no se eliminan perfiles, sesiones, manifests, junctions ni snapshots anteriores.

La migración 7 amplía `SyncProfiles` con `AccountId`, `RootFolderId`, `ProfileFolderId`, generación remota, `HeadFileId`, versión/ETag lógico y última verificación. Crea `GoogleDriveTransfers` para estado reanudable no secreto y `GoogleDriveFileMappings` para FileId, hashes y metadata administrada. Refresh token, client secret, access token y URI de sesión no se guardan en SQLite. Conserva la copia preventiva verificada, transacción, idempotencia y separación Normal/Demo.

La entidad JSON de `GameInstallation` conserva la firma de confianza del launcher por instalación/dispositivo. `GameSession` conserva la duración exacta, marca `PlayTimeApplied` y los campos de snapshot aún vacíos. El cierre de sesión y el incremento de `Game.TrackedPlayTime` se realizan en una única transacción; repetir la recuperación no vuelve a sumar tiempo.

Los IDs son GUID en texto; las fechas son UTC ISO-8601; las entidades evolutivas conservan un JSON completo además de columnas de búsqueda. `FirstRunState` es singleton (`Id=1`). `AuditEntries` indexa secuencia, fecha, tipo y hash del JSONL.

Las conexiones habilitan claves foráneas y usan transacción para migrar. Antes de migrar una base existente se crea una copia con tamaño y SHA-256 verificados bajo `Backups/PreMigration`; un fallo de backup impide abrir la migración en escritura. El pooling se desactiva para cierres deterministas y seguridad en pruebas/archivos aislados. Futuras migraciones deben ser incrementales, idempotentes, respaldadas y nunca alterar datos sin preflight.
