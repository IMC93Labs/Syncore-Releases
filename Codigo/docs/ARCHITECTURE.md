# Arquitectura

## Capas

- `SynCore.App`: WPF, recursos, ventanas, MVVM, navegación y composición DI.
- `SynCore.Core`: entidades, contratos, enumeraciones de seguridad y resultados.
- `SynCore.Infrastructure`: SQLite, repositorios, rutas de aplicación, audit trail, logging y servicios seguros.
- `SynCore.LegacyImport`: lectura tolerante de JSON Legacy, conversión portable y preview.

Las dependencias apuntan hacia Core. App compone implementaciones; LegacyImport no conoce WPF ni ejecuta Legacy.

## Flujo de datos

La UI solicita una operación a un contrato. El servicio valida y devuelve `OperationResult` con estado explícito. Las operaciones persistentes usan repositorios SQLite. Las operaciones relevantes generan `AuditEntry`; diagnóstico va al log técnico. Normal y Demo reciben instancias diferentes de `AppPaths`.

## Contratos

Repositorios: `IGameRepository`, `ISaveProfileRepository`, `IDeviceRepository`, `IGameSessionRepository`, `ISnapshotRepository`, `ISettingsRepository`. Servicios: `IAuditTrailService`, `IPathSafetyService`, `ILegacyImportService`, `IFirstRunService`, descubrimiento, catálogo, junctions, snapshots, nube, launcher, mando, metadatos y ajustes del sistema.

## Decisiones

- Modelos completos en Core; campos complejos se serializan como JSON en el esquema inicial para permitir evolución controlada.
- Migraciones registradas en `SchemaMigrations`; versión 1 crea el esquema completo.
- `Microsoft.AspNetCore.App` proporciona DI/logging sin paquetes adicionales; `Microsoft.Data.Sqlite` es la única dependencia de producción NuGet.
- No se reutiliza código operativo de Legacy; solo conceptos de portabilidad y preview.
