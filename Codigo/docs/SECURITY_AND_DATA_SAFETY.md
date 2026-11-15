# Security and data safety / Seguridad y protección de datos

## SYNCORE 2.0.0

SYNCORE stores its internal profile under `%LOCALAPPDATA%\SynCore` and retains compatibility with older Game Sync Hub profiles. Save folders remain at their legitimate game locations; eligible local NTFS folders are connected to a verified protected cache through junctions. Google Drive versions include `Current`, `Previous`, history, and manual recovery. Restores and replacements use staging, identity and SHA-256 checks, explicit decisions where data may differ, and persistent journals. Redundant technical backups are removed only after full verification; uncertain or unique content is retained. Google OAuth credentials are protected locally with Windows DPAPI. The historical phase notes below describe earlier releases and are not a current feature list.

SYNCORE guarda su perfil interno en `%LOCALAPPDATA%\SynCore` y mantiene compatibilidad con perfiles anteriores de Game Sync Hub. Las carpetas de partidas conservan su ubicación legítima; las carpetas NTFS locales compatibles se conectan a una caché protegida y verificada mediante junctions. Las versiones en Google Drive incluyen `Current`, `Previous`, historial y recuperación manual. Las restauraciones y sustituciones utilizan staging, comprobaciones de identidad y SHA-256, decisiones explícitas cuando hay diferencias y journals persistentes. Los respaldos técnicos redundantes se retiran solo después de una verificación completa; los datos dudosos o únicos se conservan. Las credenciales OAuth se protegen localmente mediante DPAPI de Windows. Las notas de fases que siguen describen versiones anteriores y no son una lista de funciones actuales.

# Historial de garantías por fase

## Ciclo extremo a extremo en v0.3.10

- Primera copia explícita: inventario, snapshot, staging remoto, verificación y HEAD al final. SQLite solo refleja el estado confirmado.
- Todo pull usa staging local, SHA-256, snapshot, intercambio y verificación final; el backup previo se conserva para rollback.
- El launcher sincroniza antes y después de jugar. Offline solo permite lanzar con caché utilizable; un conflicto o integridad local fallida detiene el lanzamiento sin elegir una rama.
- Los estados `RecoveryPending` y `FailedSafe`, los journals y los staging permiten continuar más tarde. Cerrar durante una transferencia cancela solo en puntos seguros y nunca declara éxito ficticio.
- La vista normal usa mensajes sencillos; FileIds, manifests y detalles quedan en diagnóstico. No existe sobrescritura silenciosa ni fusión de binarios.
- Toda validación automática usa Fake Drive bajo `C:\GameSyncHub_Test`. Google Drive real permanece sin validar.

## Google Drive directo en v0.3.4

- OAuth usa navegador externo, Authorization Code, PKCE S256, `state` criptográfico y listener exclusivo en `127.0.0.1` con puerto/ruta efímeros, timeout y cancelación. Solo solicita `drive.file`; no enumera archivos personales ni admite endpoints no oficiales en producción.
- El JSON Desktop se valida por tamaño, estructura, campos y endpoints. ClientId/configuración y refresh token se guardan cifrados con DPAPI `CurrentUser`; el access token permanece en memoria. Tokens, códigos, verifier, secretos y URI reanudables no aparecen en SQLite, logs, auditoría, informes, ZIP o argumentos.
- La raíz se acepta por FileId y appProperties de aplicación/cuenta/instalación, nunca solo por nombre. Las consultas se limitan a padres y propiedades, excluyen papelera, solicitan campos mínimos y manejan paginación.
- Cada subida crea una generación inmutable, verifica tamaño/parent/propiedades/SHA-256, sube el manifest y actualiza HEAD al final con ETag. Descargas siempre usan staging local y el motor existente crea snapshots antes de sustituir.
- Desconectar elimina solo la credencial protegida local. Revocar es una acción separada. Ninguna de las dos borra caché, saves, snapshots, junctions o archivos Drive.
- Los endpoints falsos solo se habilitan con `GAMESYNCHUB_TEST_MODE=1`, loopback y raíz bajo `C:\GameSyncHub_Test`. La validación automática no utiliza una cuenta Google real.

## Sincronización local-first en v0.3.3

- El juego usa exclusivamente `SaveCache\<GameId>\<ProfileId>` mediante junction; la carpeta remota nunca es destino directo del juego.
- El proveedor de carpeta valida ruta absoluta, raíces críticas, solapamientos, reparse points, lectura, escritura, renombrado, borrado de su prueba y espacio disponible. Una carpeta no compatible no se adopta.
- Cada versión se identifica mediante manifest y SHA-256 de todos los archivos; fechas y tamaños son auxiliares. Las decisiones comparan base, local y remoto.
- Subidas y descargas copian primero a `.gsh-staging\<OperationId>`, verifican rutas, hashes, tamaños y recuentos, y solo después promueven. La versión anterior queda en almacenamiento recuperable.
- Offline conserva la caché y persiste `PushPending`. En divergencia se crean ramas separadas en `.gsh-conflicts\<ConflictId>`; nunca se fusionan binarios ni se elige automáticamente por fecha.
- Antes de pull, sustitución o resolución remota se crea snapshot local completo. Los manifests se escriben al final y un snapshot parcial nunca se marca válido.
- Locks en memoria y archivo, journal SQLite/JSON y compare-and-swap de generación bloquean operaciones simultáneas, dos instancias y promociones sobre una base cambiada.
- La auditoría guarda IDs, generaciones, hashes, recuentos y rutas redactadas; nunca contenido de partidas. OAuth, credenciales y API de Google Drive no forman parte de esta versión.

## Junctions locales en v0.3.2

- Solo Windows, unidades locales fijas NTFS y rutas absolutas no críticas; UNC, raíces, árboles anidados y reparse points inesperados se bloquean.
- En test, origen y destino deben permanecer bajo `C:\GameSyncHub_Test\Junctions`; Demo usa `DryRunJunctionService` y no toca junctions reales.
- Antes de enlazar: inventario y SHA-256, snapshot local verificable, copia a staging, comparación de rutas/tamaños/hashes/directorios vacíos y backup renombrado del origen.
- El journal persiste en SQLite y JSON por OperationId. Locks en memoria y archivo impiden concurrencia; un lock antiguo solo se aparta tras comprobar antigüedad y PID ausente.
- La retirada exige tag `0xA0000003` y destino exacto. Se borra el reparse point con `FSCTL_DELETE_REPARSE_POINT` y después el directorio vacío del enlace; nunca se usa borrado recursivo sobre el junction y el destino se vuelve a comprobar.
- Estados ambiguos o manipulación quedan `FailedBlocked` conservando origen, destino, backup y snapshots. No hay reparación destructiva automática.

## Invariantes históricas de Fase 1

- En Fase 1 ningún servicio creaba junctions ni modificaba saves; v0.3.2 sustituye esa restricción únicamente por el flujo local transaccional descrito arriba.
- Legacy se abre con `FileAccess.Read` y `FileShare.ReadWrite`; jamás se ejecuta o escribe.
- No se escanean discos completos ni se llama a servicios de Internet desde la aplicación.
- No hay credenciales, OAuth, telemetría o actualización automática.
- Tests escriben únicamente bajo carpetas temporales propias.

## Clasificación de rutas

`Blocked`: raíces, perfil, AppData/Roaming/Local, documentos, escritorio, descargas, Saved Games, Windows, Program Files, ProgramData, temp general, padres de ubicaciones críticas y UNC sin autorización. `Suspicious`: contenedores compartidos, comodines, catálogo comunitario, reparse points y volumen excesivo. `Allowed`: ruta específica normalizada sin indicadores.

La evaluación expande variables, resuelve `.`/`..`, normaliza separadores y casing, comprueba contención por segmentos y revisa reparse points cuando existen. Una ruta inexistente se puede clasificar sin crearla.

## Asociación de perfiles en v0.2.5

Una ruta `Blocked` devuelve un resultado controlado y nunca llega al repositorio. `Documents\My Games` es `Suspicious`: requiere confirmación explícita y cancelar no registra un perfil. La asociación guarda únicamente una referencia portable, está protegida contra doble ejecución y se completa con un índice único SQLite por juego, dispositivo y ruta normalizada. Un duplicado se audita como omitido; no se crea junction, snapshot, copia, movimiento o modificación externa.

La infraestructura de validación admite `GAMESYNCHUB_DATA_ROOT` únicamente cuando `GAMESYNCHUB_TEST_MODE=1`; exige una ruta absoluta dentro de `C:\GameSyncHub_Test` y separa `Normal` de `Demo`. Sin ambas variables el comportamiento de producción no cambia y no existe opción visible para activarlo.

## Launcher local en v0.3.1

- Solo se inicia un `.exe` existente y no bloqueado, directamente con `ProcessStartInfo`, `UseShellExecute=false`, directorio de trabajo validado y argumentos separados; no se usa `cmd.exe`, elevación, inyección ni memoria de otros procesos.
- Un `.lnk` se lee mediante Windows Shell COM y se ejecuta únicamente su destino EXE resuelto. Si el destino es relativo se resuelve sin UI, búsqueda, tracking ni actualización del archivo; el `.lnk` nunca se ejecuta o modifica. BAT, CMD, scripts, URI, instaladores, actualizadores, helpers, desinstaladores y rutas de Windows se rechazan.
- La primera ejecución requiere confirmación tematizada. La confianza pertenece a `GameInstallation` y dispositivo y se revoca si cambian destino, origen, argumentos, directorio, proceso esperado o tipo.
- La observación usa PID, hora de inicio, nombres configurados, carpeta autorizada y una ventana limitada. Nunca mata el juego. Al cerrar el Hub solo persiste un estado recuperable sin inventar una hora final.
- El heartbeat no escribe cada segundo; la duración activa usa reloj monotónico. El total se actualiza transaccionalmente una sola vez al cerrar una sesión con evidencia de estado `Running`.
- Demo usa un servicio simulado sin `Process.Start` y conserva base, auditoría y rutas independientes. La validación real solo acepta una raíz bajo `C:\GameSyncHub_Test` con `GAMESYNCHUB_TEST_MODE=1`.

## Evolución obligatoria antes de operaciones reales

Threat model, permisos mínimos, allowlist de raíces, detección robusta de ciclos/reparse tags, manifest/hash previo, snapshot preventivo en volumen independiente cuando sea posible, transacción con journal, rollback probado por inyección de fallos, verificación posterior, bloqueo entre procesos y consentimiento granular.
